using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;

namespace MangaReader;

/// Watches the Library folder and keeps an in-memory picture of it.
sealed class Library
{
    static readonly HashSet<string> CoverNames = new(StringComparer.OrdinalIgnoreCase) { "cover", "folder", "poster", "thumb" };
    static readonly string[] Order = ["manga", "webcomics", "light novels", "doujinshi"];   // any other folder follows, by name
    readonly string _root, _cache;
    readonly PdfPool _pdf;
    readonly Images _images;
    readonly Channel<bool> _rescan = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    readonly ConcurrentDictionary<string, Meta> _meta = new();
    readonly ConcurrentDictionary<string, SemaphoreSlim> _metaGate = new();
    readonly List<FileSystemWatcher> _watchers = [];
    readonly Dictionary<string, long> _firstSeen;
    int _remaining;

    public State State { get; }
    public IReadOnlyList<Category> Categories { get; private set; } = [];
    public IReadOnlyDictionary<string, Series> Series { get; private set; } = new Dictionary<string, Series>();
    public IReadOnlyDictionary<string, Book> Books { get; private set; } = new Dictionary<string, Book>();
    public int Remaining => _remaining;
    public int Version;                                            // bumped on any visible change
    public string Root => _root;

    public Library(string root, string cache, PdfPool pdf, Images images, State state)
    {
        (_root, _cache, _pdf, _images, State) = (root, cache, pdf, images, state);
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(cache, "meta"));
        _firstSeen = Json.Load<Dictionary<string, long>>(Path.Combine(cache, "added.json")) ?? [];
        Scan();
        var w = new FileSystemWatcher(root) { IncludeSubdirectories = true, InternalBufferSize = 65536, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
        w.Created += (_, _) => Rescan(); w.Deleted += (_, _) => Rescan(); w.Renamed += (_, _) => Rescan(); w.Changed += (_, _) => Rescan(); w.Error += (_, _) => Rescan();
        w.EnableRaisingEvents = true;
        _watchers.Add(w);
        _ = Task.Run(Worker);
        Rescan();
    }

    public void Rescan() => _rescan.Writer.TryWrite(true);

    async Task Worker()
    {
        var first = true;
        await foreach (var _ in _rescan.Reader.ReadAllAsync())
        {
            try
            {
                if (!first) await Task.Delay(1200);                 // let a copy of many files settle
                first = false;
                while (_rescan.Reader.TryRead(out var _)) { }
                Scan();
                await Index();
            }
            catch (Exception e) { Console.WriteLine("Scan problem: " + e.Message); }
        }
    }

    static string KindOf(string name)
    {
        var n = name.ToLowerInvariant();
        if (new[] { "webcomic", "webtoon", "manhwa", "manhua" }.Any(n.Contains)) return "strip";
        return n.Contains("novel") || n.Contains("book") && !n.Contains("comic") ? "text" : "manga";
    }

    static Format? FormatOf(string path) => Path.GetFileName(path).StartsWith('.') ? null : Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".pdf" => Format.Pdf, ".epub" => Format.Epub, ".cbz" or ".zip" => Format.Zip, _ => null
    };

    static bool Visible(FileSystemInfo f) => !f.Name.StartsWith('.') && !f.Name.StartsWith('_') && (f.Attributes & FileAttributes.Hidden) == 0;

    void Scan()
    {
        var cats = new List<Category>();
        var all = new Dictionary<string, Series>();
        var books = new Dictionary<string, Book>();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var seenNew = false;

        string Id(string path) => Naming.Hash(Path.GetRelativePath(_root, path).Replace('\\', '/').ToLowerInvariant());

        Book Make(FileSystemInfo f, Format format, string group, string series, long size, long modified)
        {
            var id = Id(f.FullName);
            if (!_firstSeen.TryGetValue(id, out var added)) { _firstSeen[id] = added = now; seenNew = true; }
            var raw = format == Format.Folder ? f.Name : Path.GetFileNameWithoutExtension(f.Name);
            return new Book { Id = id, Path = f.FullName, Format = format, Group = group, Title = Naming.BookTitle(raw, series), Creator = Naming.Creator(raw), Size = size, Modified = modified, Added = added };
        }

        void Collect(DirectoryInfo dir, string group, bool root, Series s)
        {
            var files = dir.EnumerateFiles().Where(Visible).ToList();
            var subs = dir.EnumerateDirectories().Where(Visible).OrderBy(d => d.Name, Naming.Natural).ToList();
            var found = files.Where(f => FormatOf(f.Name) != null).OrderBy(f => Path.GetFileNameWithoutExtension(f.Name), Naming.Natural).ToList();
            var images = files.Where(f => Naming.IsImage(f.Name)).ToList();
            var covers = images.Where(f => CoverNames.Contains(Path.GetFileNameWithoutExtension(f.Name))).ToList();
            var leaf = found.Count == 0 && subs.Count == 0;
            if (root && covers.Count > 0 && !(leaf && images.Count > covers.Count)) { s.CoverFile = covers[0].FullName; s.CoverVersion = "c" + Naming.Hash($"{covers[0].FullName}|{covers[0].Length}|{covers[0].LastWriteTimeUtc.Ticks}")[..8]; images.RemoveAll(covers.Contains); }
            foreach (var f in found) s.Books.Add(Make(f, FormatOf(f.Name)!.Value, group, s.Title, f.Length, f.LastWriteTimeUtc.Ticks));
            if (images.Count >= (leaf ? 1 : 3) && found.Count == 0)
            {
                var parent = root || !group.Contains('/') ? "" : group[..group.LastIndexOf('/')];
                s.Books.Add(Make(dir, Format.Folder, parent, s.Title, images.Sum(i => i.Length), images.Max(i => i.LastWriteTimeUtc.Ticks)));
            }
            foreach (var d in subs) Collect(d, root ? d.Name : $"{group}/{d.Name}", false, s);
        }

        foreach (var cd in new DirectoryInfo(_root).EnumerateDirectories().Where(Visible).OrderBy(d => (uint)Array.IndexOf(Order, d.Name.ToLowerInvariant())).ThenBy(d => d.Name, Naming.Natural))
        {
            var cat = new Category(Id(cd.FullName), cd.Name, KindOf(cd.Name));
            cats.Add(cat);
            foreach (var d in cd.EnumerateDirectories().Where(Visible))
            {
                var s = new Series { Id = Id(d.FullName), Category = cat, Title = Naming.Clean(d.Name), Creator = Naming.Creator(d.Name) };
                try { Collect(d, "", true, s); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                if (s.Books.Count > 0) all[s.Id] = s;
            }
            // Loose files: "Title v01.pdf" and "Title v02.pdf" belong together.
            var loose = cd.EnumerateFiles().Where(f => Visible(f) && FormatOf(f.Name) != null)
                .Select(f => (File: f, Split: Naming.SplitSeries(Path.GetFileNameWithoutExtension(f.Name)))).ToList();
            var shared = loose.Where(x => x.Split.Trailing).GroupBy(x => x.Split.Series, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var g in loose.GroupBy(x => x.Split.Marked || shared.Contains(x.Split.Series) ? x.Split.Series : Naming.Clean(Path.GetFileNameWithoutExtension(x.File.Name)), StringComparer.OrdinalIgnoreCase))
            {
                var s = new Series { Id = Naming.Hash($"{cat.Id}/{g.Key.ToLowerInvariant()}"), Category = cat, Title = g.Key, Creator = Naming.Creator(g.First().File.Name) };
                foreach (var (f, _) in g.OrderBy(x => Path.GetFileNameWithoutExtension(x.File.Name), Naming.Natural))
                    s.Books.Add(Make(f, FormatOf(f.Name)!.Value, "", g.Key, f.Length, f.LastWriteTimeUtc.Ticks));
                all.TryAdd(s.Id, s);
            }
        }
        foreach (var s in all.Values)
            foreach (var b in s.Books) { b.SeriesId = s.Id; books[b.Id] = b; }

        static string Print(IReadOnlyDictionary<string, Series> all) => string.Join(',', all.Values.Select(s => s.Id + s.CoverVersion + string.Concat(s.Books.Select(b => b.Id + b.Version))));
        var before = Print(Series);
        (Categories, Series, Books) = (cats, all, books);
        foreach (var id in _meta.Keys) if (!books.TryGetValue(id, out var b) || _meta[id].Version != b.Version) _meta.TryRemove(id, out _);
        if (before != Print(all) || seenNew) Interlocked.Increment(ref Version);
        if (seenNew) Json.Save(Path.Combine(_cache, "added.json"), _firstSeen);
    }

    /// Opens every new book in the background, so lists show page counts and covers appear at once.
    async Task Index()
    {
        var todo = Books.Values.Where(b => !_meta.ContainsKey(b.Id)).ToList();
        var firstBooks = Series.Values.Select(s => s.Books[0].Id).ToHashSet();
        _remaining = todo.Count;
        if (todo.Count > 0) Interlocked.Increment(ref Version);
        var retry = false;
        await Parallel.ForEachAsync(todo.OrderBy(b => firstBooks.Contains(b.Id) ? 0 : 1), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (b, _) =>
        {
            try
            {
                var m = await MetaOf(b, true);
                if (m.Error == null && (m.Kind == "pages" || m.Cover != null)) await _images.Cover(b, m, null, background: true);
            }
            catch (IOException) { retry = true; }                   // still being copied
            catch (Exception e) { Console.WriteLine($"{Path.GetFileName(b.Path)}: {e.Message}"); }
            if (Interlocked.Decrement(ref _remaining) % 10 == 0) Interlocked.Increment(ref Version);
        });
        if (todo.Count > 0) Interlocked.Increment(ref Version);
        if (retry) _ = Task.Delay(5000).ContinueWith(_ => Rescan());
    }

    public Meta? Known(Book b) => _meta.TryGetValue(b.Id, out var m) ? m : null;

    public async Task<Meta> MetaOf(Book b, bool background = false)
    {
        if (_meta.TryGetValue(b.Id, out var m)) return m;
        var gate = _metaGate.GetOrAdd(b.Id, _ => new SemaphoreSlim(1));
        await gate.WaitAsync();
        try
        {
            if (_meta.TryGetValue(b.Id, out m)) return m;
            var file = Path.Combine(_cache, "meta", b.Id + ".json");
            m = Json.Load<Meta>(file);
            if (m == null || m.Version != b.Version)
            {
                try
                {
                    m = b.Format switch
                    {
                        Format.Pdf => await _pdf.Run(b, background, (e, d) => e.ReadMeta(d)),
                        Format.Epub => await Task.Run(() => { using var e = new Epub(b.Path); return e.ReadMeta(); }),
                        Format.Zip => await Task.Run(() => ReadZip(b)),
                        _ => await Task.Run(() => ReadFolder(b))
                    };
                    if (m.Count == 0) m.Error = "No pages were found in this file.";
                }
                catch (InvalidDataException e) { m = new Meta { Error = e.Message }; }
                catch (Exception e) when (e is not (IOException or UnauthorizedAccessException)) { m = new Meta { Error = "This file can't be read. It may be damaged." }; Console.WriteLine($"{b.Path}: {e}"); }
                m.Version = b.Version;
                Json.Save(file, m);
            }
            return _meta[b.Id] = m;
        }
        finally { gate.Release(); }
    }

    static Meta ReadZip(Book b)
    {
        using var zip = Zips.Open(b.Path);
        var pages = zip.Entries.Select((e, i) => (Name: e.FullName.Replace('\\', '/'), Entry: e, i)).Where(x => x.Entry.Length > 0 && Naming.IsImage(x.Name)).OrderBy(x => x.Name, Naming.Natural).ToList();
        var m = new Meta { Entries = pages.Select(p => p.i.ToString()).ToArray(), Sizes = new int[pages.Count * 2] };
        string? last = null;
        for (var n = 0; n < pages.Count; n++)
        {
            using (var s = pages[n].Entry.Open()) (m.Sizes[n * 2], m.Sizes[n * 2 + 1]) = Images.SizeOf(s);
            var dir = Path.GetDirectoryName(pages[n].Name)?.Replace('\\', '/') ?? "";
            if (dir != last) m.Toc.Add(new TocItem(dir.Length == 0 ? "Start" : Path.GetFileName(dir), n));
            last = dir;
        }
        if (m.Toc.Count < 2) m.Toc.Clear();
        if (zip.Entries.FirstOrDefault(e => e.Name.Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase)) is { } info)
            try
            {
                using var s = info.Open();
                var x = System.Xml.Linq.XDocument.Load(s).Root!;
                m.Author = x.Element("Writer")?.Value; m.About = x.Element("Summary")?.Value;
                if (x.Element("Manga")?.Value == "YesAndRightToLeft") m.Rtl = true;
            }
            catch (System.Xml.XmlException) { }
        return m;
    }

    static Meta ReadFolder(Book b)
    {
        var files = new DirectoryInfo(b.Path).EnumerateFiles().Where(f => Naming.IsImage(f.Name)).Select(f => f.Name).OrderBy(n => n, Naming.Natural).ToArray();
        var m = new Meta { Entries = files, Sizes = new int[files.Length * 2] };
        Parallel.For(0, files.Length, i =>
        {
            using var s = File.OpenRead(Path.Combine(b.Path, files[i]));
            (m.Sizes[i * 2], m.Sizes[i * 2 + 1]) = Images.SizeOf(s);
        });
        return m;
    }

    public string DirOf(Series s) => State.Prefs(s.Id).Dir ?? s.Category.Kind switch
    {
        "strip" => "strip",
        _ => s.Books.Select(b => Known(b)?.Rtl).FirstOrDefault(r => r != null) is { } r ? (r ? "rtl" : "ltr") : s.Category.Kind == "text" ? "ltr" : "rtl"
    };
}

static class Json
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static T? Load<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Web) : null; }
        catch (JsonException) { return null; }
    }

    public static void Save<T>(string path, T value)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(value, Web));
        File.Move(tmp, path, true);
    }
}

/// Reading progress and per-series choices. Kept apart from the cache, which is safe to delete.
sealed class State
{
    class Data { public Dictionary<string, Progress> Progress { get; set; } = []; public Dictionary<string, SeriesPrefs> Prefs { get; set; } = []; }
    readonly string _file;
    readonly Data _data;
    readonly Lock _gate = new();
    bool _dirty;
    readonly Timer _timer;
    public int Version;

    public State(string dir)
    {
        Directory.CreateDirectory(dir);
        _file = Path.Combine(dir, "progress.json");
        _data = Json.Load<Data>(_file) ?? Json.Load<Data>(_file + ".bak") ?? new Data();
        if (File.Exists(_file) && _data.Progress.Count > 0) File.Copy(_file, _file + ".bak", true);
        _timer = new Timer(_ => Flush(), null, 2000, 2000);
    }

    public void Flush()
    {
        lock (_gate)
        {
            if (!_dirty) return;
            try { Json.Save(_file, _data); _dirty = false; } catch (IOException) { }
        }
    }

    public Progress? Get(string book) { lock (_gate) return _data.Progress.GetValueOrDefault(book); }
    public SeriesPrefs Prefs(string series) { lock (_gate) return _data.Prefs.GetValueOrDefault(series) ?? new SeriesPrefs(); }
    public void SetPrefs(string series, SeriesPrefs p) { lock (_gate) { _data.Prefs[series] = p; _dirty = true; Version++; } }

    public void Set(string book, Progress p)
    {
        lock (_gate)
        {
            var old = _data.Progress.GetValueOrDefault(book);
            if (old != null && old.T > p.T) return;                 // a slower device must not undo a newer page
            p.Done |= old?.Done == true;                            // re-reading keeps the "read" mark
            _data.Progress[book] = p; _dirty = true; Version++;
        }
    }

    public void Mark(string book, bool done)
    {
        lock (_gate)
        {
            if (done)
            {
                var old = _data.Progress.GetValueOrDefault(book);
                _data.Progress[book] = new Progress { Done = true, F = 1, T = old?.T ?? 0 };
            }
            else _data.Progress.Remove(book);
            _dirty = true; Version++;
        }
    }
}
