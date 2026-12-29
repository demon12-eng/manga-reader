using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MangaReader;

string? Arg(string name) { var i = Array.IndexOf(args, "--" + name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

// The app lives in "<root>/app"; when run from source, walk up to the folder that holds Library.
var root = Arg("root");
for (var d = new DirectoryInfo(AppContext.BaseDirectory); root == null && d != null; d = d.Parent)
    if (Directory.Exists(Path.Combine(d.FullName, "Library"))) root = d.FullName;
root = Path.GetFullPath(root ?? Directory.GetCurrentDirectory());
var port = int.TryParse(Arg("port"), out var pp) ? pp : 8200;
var libraryDir = Path.GetFullPath(Arg("library") ?? Path.Combine(root, "Library"));
var cache = Path.Combine(root, "cache");

if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(l => l.Port == port))
{
    Console.WriteLine($"Manga Reader is already running (or port {port} is in use): http://localhost:{port}");
    return 2;
}

var pdf = new PdfPool(Path.Combine(cache, "native"), 4);
var images = new Images(cache, pdf);
var state = new State(Path.Combine(root, "data"));
var lib = new Library(libraryDir, cache, pdf, images, state);
var web = new WebFiles(Arg("web") ?? Path.Combine(AppContext.BaseDirectory, "wwwroot"), Arg("web") != null);
_ = Task.Run(async () => { while (true) { try { images.Prune(8L << 30); } catch (IOException) { } await Task.Delay(TimeSpan.FromHours(2)); } });

var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(k => { k.ListenAnyIP(port); k.AddServerHeader = false; k.Limits.MaxRequestBodySize = 1 << 20; });
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.DefaultIgnoreCondition = Json.Web.DefaultIgnoreCondition;
    o.SerializerOptions.Encoder = Json.Web.Encoder;
});
var app = builder.Build();
app.Lifetime.ApplicationStopping.Register(state.Flush);
AppDomain.CurrentDomain.ProcessExit += (_, _) => state.Flush();

// Home network only: refuse other addresses, and refuse web pages that point their own name at this PC.
app.Use(async (c, next) =>
{
    if (!IsLocal(c.Connection.RemoteIpAddress) || !IsLocalName(c.Request.Host.Host)) { c.Response.StatusCode = 403; return; }
    c.Response.Headers.XContentTypeOptions = "nosniff";
    try { await next(); }
    catch (Exception) when (c.RequestAborted.IsCancellationRequested) { }
    catch (Exception e) when (!c.Response.HasStarted)
    {
        Console.WriteLine($"{c.Request.Path}: {e.Message}");
        c.Response.Clear(); c.Response.StatusCode = 500;
        await c.Response.WriteAsJsonAsync(new { error = e is InvalidDataException ? e.Message : "The PC couldn't read this file." });
    }
});

const string Forever = "public, max-age=31536000, immutable";
IResult Send(HttpContext c, Img img, string type = "")
{
    c.Response.Headers.CacheControl = Forever;
    return Results.Bytes(img.Data, type.Length > 0 ? type : img.Type);
}

object Card(Series s)
{
    int done = 0; long last = 0; double f = 0; string? cur = null, curTitle = null;
    foreach (var b in s.Books)
    {
        var p = state.Get(b.Id);
        if (p?.Done == true) done++;
        if (p != null && p.T > last) { last = p.T; cur = b.Id; curTitle = b.Title; f = p.F; }
    }
    if (cur != null && f >= 0.999)                                 // finished that one: offer the next
    {
        var i = s.Books.FindIndex(b => b.Id == cur);
        if (i + 1 < s.Books.Count) { cur = s.Books[i + 1].Id; curTitle = s.Books[i + 1].Title; f = state.Get(cur)?.F ?? 0; } else { cur = null; curTitle = null; }
    }
    var first = s.Books[0]; var m = lib.Known(first);
    var cover = s.CoverFile != null ? s.CoverVersion : m == null ? null : m.Error != null || m.Kind == "text" && m.Cover == null ? "" : first.Version;
    return new { id = s.Id, c = s.Category.Id, t = s.Title, a = Creator(s), n = s.Books.Count, cv = cover, add = s.Added, done, last, cur, ct = curTitle, f = Math.Round(f, 3) };
}

string? Creator(Series s) => s.Creator ?? s.Books[0].Creator ?? (lib.Known(s.Books[0])?.Author is { Length: > 0 } a ? a : null);

object Row(Book b)
{
    var m = lib.Known(b); var p = state.Get(b.Id);
    return new { id = b.Id, v = b.Version, t = b.Title, g = b.Group, k = m?.Kind, n = m?.Count, err = m?.Error, add = b.Added, done = p?.Done, f = p?.F, last = p?.T, s = b.Size, fmt = b.Format.ToString().ToLowerInvariant() };
}

app.MapGet("/api/library", (HttpContext c) =>
{
    var tag = $"\"{lib.Version}-{state.Version}-{Environment.ProcessId}\"";
    c.Response.Headers.ETag = tag; c.Response.Headers.CacheControl = "no-cache";
    if (c.Request.Headers.IfNoneMatch == tag) return Results.StatusCode(304);
    var json = JsonSerializer.SerializeToUtf8Bytes(new { indexing = lib.Remaining, folder = lib.Root, categories = lib.Categories, series = lib.Series.Values.Select(Card) }, Json.Web);
    return Gz(c, json, "application/json");
});

app.MapGet("/api/series/{id}", (string id) =>
{
    if (!lib.Series.TryGetValue(id, out var s)) return Results.NotFound();
    var prefs = state.Prefs(id);
    return Results.Json(new
    {
        card = Card(s), cat = s.Category, dir = lib.DirOf(s), prefs,
        about = s.Books.Take(3).Select(b => lib.Known(b)?.About).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a)),
        books = s.Books.Select(Row)
    }, Json.Web);
});

app.MapGet("/api/book/{id}", async (string id) =>
{
    if (!lib.Books.TryGetValue(id, out var b) || !lib.Series.TryGetValue(b.SeriesId, out var s)) return Results.NotFound();
    var m = await lib.MetaOf(b);
    var i = s.Books.IndexOf(b);
    object? Near(int k) => k >= 0 && k < s.Books.Count ? new { id = s.Books[k].Id, t = s.Books[k].Title, v = s.Books[k].Version, k = lib.Known(s.Books[k])?.Kind } : null;
    return Results.Json(new
    {
        id, v = b.Version, t = b.Title, series = new { id = s.Id, t = s.Title, n = s.Books.Count, i }, k = m.Kind, err = m.Error,
        dir = lib.DirOf(s), prefs = state.Prefs(s.Id), sizes = m.Sizes, toc = m.Toc, css = m.Css, vertical = m.Vertical,
        sections = m.Kind == "text" ? m.Sections.Select(x => x.Chars) : null,
        prev = Near(i - 1), next = Near(i + 1), at = state.Get(id)
    }, Json.Web);
});

app.MapGet("/p/{id}/{v}/{i:int}/{w:int}", async (HttpContext c, string id, int i, int w) =>
{
    if (!lib.Books.TryGetValue(id, out var b)) return Results.NotFound();
    var m = await lib.MetaOf(b);
    if (i < 0 || i >= m.Count || m.Kind != "pages") return Results.NotFound();
    return Send(c, await images.Page(b, m, i, Bucket(w)));
});

app.MapGet("/t/{id}/{v}/{i:int}", async (HttpContext c, string id, int i) =>
{
    if (!lib.Books.TryGetValue(id, out var b)) return Results.NotFound();
    var m = await lib.MetaOf(b);
    if (i < 0 || i >= m.Count || m.Kind != "pages") return Results.NotFound();
    return Send(c, await images.Thumb(b, m, i));
});

async Task<IResult> CoverOf(HttpContext c, Book b, string? file, string stamp = "")
{
    var m = await lib.MetaOf(b);
    if (file == null && (m.Error != null || m.Kind == "text" && m.Cover == null)) return Results.NotFound();
    return Send(c, await images.Cover(b, m, file, stamp));
}
app.MapGet("/c/{id}/{v}", async (HttpContext c, string id) => lib.Series.TryGetValue(id, out var s) ? await CoverOf(c, s.Books[0], s.CoverFile, s.CoverVersion) : Results.NotFound());
app.MapGet("/cb/{id}/{v}", async (HttpContext c, string id) => lib.Books.TryGetValue(id, out var b) ? await CoverOf(c, b, null) : Results.NotFound());

app.MapGet("/x/{id}/{v}/{s:int}", async (HttpContext c, string id, int s) =>
{
    if (!lib.Books.TryGetValue(id, out var b)) return Results.NotFound();
    var m = await lib.MetaOf(b);
    if (m.Kind != "text" || s < 0 || s >= m.Sections.Count) return Results.NotFound();
    var html = await Task.Run(() => { using var e = new Epub(b.Path); return e.SectionHtml(b, m, s); });
    c.Response.Headers.CacheControl = Forever;
    return Gz(c, Encoding.UTF8.GetBytes(html), "text/html; charset=utf-8");
});

app.MapGet("/r/{id}/{v}/{entry:int}", async (HttpContext c, string id, int entry) =>
{
    if (!lib.Books.TryGetValue(id, out var b) || b.Format != Format.Epub) return Results.NotFound();
    string name;
    using (var z = Zips.Open(b.Path)) { if (entry < 0 || entry >= z.Entries.Count) return Results.NotFound(); name = z.Entries[entry].Name; }
    c.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
    if (name.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return Send(c, new Img(await Images.Raw(b, entry.ToString()), ""), "image/svg+xml");
    if (!Naming.IsImage(name)) return Results.NotFound();
    return Send(c, await images.Resource(b, entry.ToString(), 1640));
});

app.MapPost("/api/progress/{id}", (string id, Progress p) =>
{
    if (!lib.Books.ContainsKey(id)) return Results.NotFound();
    p.F = Math.Clamp(p.F, 0, 1); p.P = Math.Max(0, p.P);
    p.T = Math.Min(p.T, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60000);
    state.Set(id, p);
    return Results.NoContent();
});
app.MapPost("/api/mark", (MarkRequest r) => { foreach (var id in r.Books) if (lib.Books.ContainsKey(id)) state.Mark(id, r.Done); return Results.NoContent(); });
app.MapPost("/api/prefs/{id}", (string id, SeriesPrefs p) =>
{
    if (!lib.Series.ContainsKey(id) || p.Dir is not (null or "rtl" or "ltr" or "strip") || p.Layout is not (null or "auto" or "single" or "double")) return Results.BadRequest();
    state.SetPrefs(id, p); return Results.NoContent();
});
app.MapPost("/api/rescan", (JsonElement _) => { lib.Rescan(); return Results.NoContent(); });

app.MapFallback("{*path}", (HttpContext c) => web.Serve(c));

try { await app.StartAsync(); }
catch (Exception e) { Console.WriteLine("Couldn't start: " + e.Message); return 1; }
var here = NetworkInterface.GetAllNetworkInterfaces()
    .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet && n.GetIPProperties().GatewayAddresses.Count > 0)
    .SelectMany(n => n.GetIPProperties().UnicastAddresses).Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && IsLocal(a.Address)).Select(a => a.Address.ToString()).ToList();
Console.WriteLine($"""

  Manga Reader is running. Keep this window open while you read.

  On your tablet, phone or another computer, open a browser and go to:
{string.Join('\n', here.Select(a => $"      http://{a}:{port}"))}
      http://{Environment.MachineName.ToLowerInvariant()}.local:{port}

  On this PC:  http://localhost:{port}
  Your files go in: {libraryDir}

""");
await app.WaitForShutdownAsync();
return 0;

static int Bucket(int w) => w <= 0 ? 0 : w <= 828 ? 828 : w <= 1200 ? 1200 : w <= 1640 ? 1640 : 2064;

static bool IsLocal(IPAddress? a)
{
    if (a == null) return false;
    if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
    if (IPAddress.IsLoopback(a) || a.IsIPv6LinkLocal || a.IsIPv6UniqueLocal) return true;
    var b = a.GetAddressBytes();
    if (b.Length == 16)                                             // a home IPv6 address: same network prefix as this PC
        return NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up).SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Any(u => u.Address.AddressFamily == AddressFamily.InterNetworkV6 && u.Address.GetAddressBytes().AsSpan(0, 8).SequenceEqual(b.AsSpan(0, 8)));
    return b.Length == 4 && (b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 169 && b[1] == 254);
}

static bool IsLocalName(string host) => IPAddress.TryParse(host.Trim('[', ']'), out _) || !host.Contains('.') || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase);

static IResult Gz(HttpContext c, byte[] data, string type)
{
    c.Response.Headers.Vary = "Accept-Encoding";
    if (data.Length < 1000 || !c.Request.Headers.AcceptEncoding.ToString().Contains("gzip")) return Results.Bytes(data, type);
    c.Response.Headers.ContentEncoding = "gzip";
    return Results.Bytes(WebFiles.Zip(data, CompressionLevel.Fastest), type);
}

record MarkRequest(string[] Books, bool Done);

/// The site's own files, held in memory. Their address contains a hash, so devices never ask for them twice.
sealed class WebFiles
{
    readonly string _dir; readonly bool _live;
    Dictionary<string, (byte[] Raw, byte[] Gz, string Type)> _files = [];
    byte[] _index = []; string _tag = "";

    public WebFiles(string dir, bool live) { _dir = dir; _live = live; Load(); }

    void Load()
    {
        var files = Directory.EnumerateFiles(_dir).ToDictionary(f => Path.GetFileName(f), File.ReadAllBytes);
        var hash = Convert.ToHexString(SHA256.HashData(files.OrderBy(f => f.Key, StringComparer.Ordinal).SelectMany(f => f.Value).ToArray())).ToLowerInvariant()[..10];
        if (_tag == $"\"{hash}\"") return;
        _index = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(files["index.html"]).Replace("{v}", hash));
        _files = files.ToDictionary(f => f.Key, f => (f.Value, Zip(f.Value, CompressionLevel.SmallestSize), Path.GetExtension(f.Key) switch
        {
            ".js" => "text/javascript; charset=utf-8", ".css" => "text/css; charset=utf-8", ".png" => "image/png", ".svg" => "image/svg+xml", ".webmanifest" => "application/manifest+json", _ => "text/html; charset=utf-8"
        }));
        _tag = $"\"{hash}\"";
    }

    public IResult Serve(HttpContext c)
    {
        if (_live) Load();
        var path = c.Request.Path.Value ?? "/";
        if (path is "/apple-touch-icon.png" or "/apple-touch-icon-precomposed.png" or "/favicon.ico") path = "/a/x/icon-180.png";
        if (path.StartsWith("/a/"))
        {
            if (!_files.TryGetValue(path[(path.LastIndexOf('/') + 1)..], out var f)) return Results.NotFound();
            c.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            if (f.Type.StartsWith("image/png") || !c.Request.Headers.AcceptEncoding.ToString().Contains("gzip")) return Results.Bytes(f.Raw, f.Type);
            c.Response.Headers.ContentEncoding = "gzip";
            return Results.Bytes(f.Gz, f.Type);
        }
        if (path.Contains('.') || path.StartsWith("/api/")) return Results.NotFound();
        c.Response.Headers.CacheControl = "no-cache"; c.Response.Headers.ETag = _tag;
        c.Response.Headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data: blob:; style-src 'self' 'unsafe-inline'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'";
        return c.Request.Headers.IfNoneMatch == _tag ? Results.StatusCode(304) : Results.Bytes(_index, "text/html; charset=utf-8");
    }

    public static byte[] Zip(byte[] d, CompressionLevel l)
    {
        using var ms = new MemoryStream();
        using (var g = new GZipStream(ms, l)) g.Write(d);
        return ms.ToArray();
    }
}
