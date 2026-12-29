using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MangaReader;

/// Reads an EPUB: comic EPUBs become a list of page images, novels become clean sections of HTML.
sealed partial class Epub : IDisposable
{
    readonly ZipArchive _zip;
    readonly Dictionary<string, int> _index = new(StringComparer.OrdinalIgnoreCase);
    public Epub(string path)
    {
        _zip = Zips.Open(path);
        for (var i = 0; i < _zip.Entries.Count; i++) _index.TryAdd(_zip.Entries[i].FullName.Replace('\\', '/'), i);
    }
    public void Dispose() => _zip.Dispose();

    string? Text(string name)
    {
        if (!_index.TryGetValue(name, out var i)) return null;
        using var r = new StreamReader(_zip.Entries[i].Open(), Encoding.UTF8, true);
        return r.ReadToEnd();
    }

    [GeneratedRegex(@"&([A-Za-z][A-Za-z0-9]*);")] private static partial Regex Entity();
    [GeneratedRegex(@"<!DOCTYPE[^>\[]*(\[[^\]]*\])?[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex Doctype();

    static XDocument? Xml(string? s)
    {
        if (s == null) return null;
        s = Doctype().Replace(s, "", 1);
        s = Entity().Replace(s, m => m.Groups[1].Value is "amp" or "lt" or "gt" or "quot" or "apos" ? m.Value : WebUtility.HtmlEncode(WebUtility.HtmlDecode(m.Value)));
        var set = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, CheckCharacters = false, XmlResolver = null };
        try { using var r = XmlReader.Create(new StringReader(s.TrimStart('\uFEFF', ' ', '\r', '\n', '\t')), set); return XDocument.Load(r, LoadOptions.PreserveWhitespace); }
        catch (XmlException) { }
        try
        {
            // Not valid XHTML: let a forgiving HTML parser repair it.
            var h = new HtmlAgilityPack.HtmlDocument { OptionOutputAsXml = true, OptionFixNestedTags = true };
            h.LoadHtml(s);
            using var w = new StringWriter(); h.Save(w);
            using var r = XmlReader.Create(new StringReader(w.ToString()), set);
            return XDocument.Load(r, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException) { return null; }
    }

    static IEnumerable<XElement> All(XContainer? x, string local) => x?.Descendants().Where(e => e.Name.LocalName.Equals(local, StringComparison.OrdinalIgnoreCase)) ?? [];
    static string? Attr(XElement? e, string local) => e?.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(local, StringComparison.OrdinalIgnoreCase))?.Value;

    static string Resolve(string baseFile, string href)
    {
        href = Uri.UnescapeDataString(href.Split('#')[0]).Replace('\\', '/');
        var parts = href.StartsWith('/') ? [] : baseFile.Split('/')[..^1].ToList();
        foreach (var p in href.Split('/', StringSplitOptions.RemoveEmptyEntries))
            if (p == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else if (p != ".") parts.Add(p);
        return string.Join('/', parts);
    }

    static string? ImageRef(XElement e) => e.Name.LocalName.ToLowerInvariant() switch
    {
        "img" => Attr(e, "src"),
        "image" => Attr(e, "href"),
        _ => null
    };

    [GeneratedRegex(@"\s+")] private static partial Regex Ws();
    static int Letters(XElement? body) => body == null ? 0 : Ws().Replace(body.Value, " ").Trim().Length;

    public Meta ReadMeta()
    {
        var m = new Meta();
        if (Text("META-INF/encryption.xml") is { } enc && All(Xml(enc), "EncryptionMethod").Any(e => Attr(e, "Algorithm") is { } a && !a.Contains("obfuscation", StringComparison.OrdinalIgnoreCase) && !a.Contains("RC", StringComparison.Ordinal)))
            throw new InvalidDataException("This EPUB is locked with DRM, so only the store's own app can open it.");
        var opfPath = All(Xml(Text("META-INF/container.xml")), "rootfile").Select(e => Attr(e, "full-path")).FirstOrDefault(p => p != null)
            ?? _index.Keys.FirstOrDefault(k => k.EndsWith(".opf", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("This EPUB has no table of contents file, so it can't be opened.");
        opfPath = Uri.UnescapeDataString(opfPath);
        var opf = Xml(Text(opfPath)) ?? throw new InvalidDataException("This EPUB can't be read. It may be damaged.");

        m.Title = All(opf, "title").FirstOrDefault()?.Value.Trim();
        m.Author = string.Join(", ", All(opf, "creator").Select(e => e.Value.Trim()).Where(s => s.Length > 0).Distinct().Take(4));
        if (All(opf, "description").FirstOrDefault()?.Value is { Length: > 0 } about)
            m.About = Ws().Replace(WebUtility.HtmlDecode(Regex.Replace(about, "<[^>]+>", " ")), " ").Trim();

        var items = All(opf, "item").Where(e => Attr(e, "id") != null && Attr(e, "href") != null)
            .GroupBy(e => Attr(e, "id")!).ToDictionary(g => g.Key, g => (Path: Resolve(opfPath, Attr(g.First(), "href")!), Props: Attr(g.First(), "properties") ?? "", Type: Attr(g.First(), "media-type") ?? ""));
        var spineEl = All(opf, "spine").FirstOrDefault();
        var spine = All(spineEl, "itemref").Select(e => Attr(e, "idref")).Where(i => i != null && items.ContainsKey(i)).Select(i => items[i!].Path).Where(_index.ContainsKey).Distinct().ToList();
        if (spine.Count == 0) throw new InvalidDataException("This EPUB has no readable pages.");
        m.Rtl = Attr(spineEl, "page-progression-direction") switch { "rtl" => true, "ltr" => false, _ => null };

        // Cover
        var coverId = All(opf, "meta").FirstOrDefault(e => Attr(e, "name") == "cover") is { } cm ? Attr(cm, "content") : null;
        var cover = items.Values.FirstOrDefault(i => i.Props.Split(' ').Contains("cover-image")).Path
            ?? (coverId != null && items.TryGetValue(coverId, out var ci) && ci.Type.StartsWith("image/") ? ci.Path : null)
            ?? items.Values.FirstOrDefault(i => i.Type.StartsWith("image/") && Path.GetFileName(i.Path).Contains("cover", StringComparison.OrdinalIgnoreCase)).Path;

        // What kind of book is this? Comic EPUBs have one picture per file and hardly any words.
        var docs = new List<(string Path, List<string> Images, int Chars)>();
        foreach (var path in spine)
        {
            if (Naming.IsImage(path)) { docs.Add((path, [path], 0)); continue; }
            var x = Xml(Text(path));
            var imgs = x?.Descendants().Select(ImageRef).Where(r => r != null).Select(r => Resolve(path, r!)).Where(_index.ContainsKey).ToList() ?? [];
            docs.Add((path, imgs, Letters(All(x, "body").FirstOrDefault())));
        }
        var withImage = docs.Count(d => d.Images.Count > 0);
        var chars = docs.Sum(d => (long)d.Chars);
        var fixedLayout = All(opf, "meta").Any(e => Attr(e, "property") == "rendition:layout" && e.Value.Trim() == "pre-paginated" || Attr(e, "name") == "fixed-layout" && Attr(e, "content") == "true");
        var comic = withImage > 0 && (withImage >= docs.Count * 0.7 && chars < docs.Count * 60L || fixedLayout && withImage >= docs.Count * 0.7);

        var sectionOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (comic)
        {
            var pages = new List<string>();
            foreach (var d in docs)
            {
                sectionOf[d.Path] = pages.Count;
                foreach (var i in d.Images) if (pages.Count == 0 || pages[^1] != i) pages.Add(i);
            }
            m.Entries = pages.Select(p => _index[p].ToString()).ToArray();
            m.Sizes = new int[pages.Count * 2];
            for (var i = 0; i < pages.Count; i++)
            {
                using var s = _zip.Entries[_index[pages[i]]].Open();
                (m.Sizes[i * 2], m.Sizes[i * 2 + 1]) = Images.SizeOf(s);
            }
        }
        else
        {
            m.Kind = "text";
            for (var i = 0; i < docs.Count; i++)
            {
                sectionOf[docs[i].Path] = i;
                m.Sections.Add(new Section(docs[i].Path, Math.Max(docs[i].Chars, docs[i].Images.Count > 0 ? 300 : 1)));
            }
            var css = new StringBuilder();
            foreach (var c in items.Values.Where(i => i.Type == "text/css").Select(i => i.Path).Distinct()) css.Append(Text(c)).Append('\n');
            var raw = css.ToString();
            m.Vertical = Regex.IsMatch(raw, @"writing-mode\s*:\s*(vertical-rl|tb-rl)") && m.Rtl == true;
            m.Css = ScopeCss(raw);
            cover ??= docs[0].Images.FirstOrDefault();
        }
        if (cover != null && _index.TryGetValue(cover, out var coverIndex)) m.Cover = coverIndex.ToString();

        // Contents: EPUB 3 nav first, then the older NCX.
        if (items.Values.FirstOrDefault(i => i.Props.Split(' ').Contains("nav")).Path is { } navPath && Xml(Text(navPath)) is { } nav)
        {
            var toc = All(nav, "nav").FirstOrDefault(e => (Attr(e, "type") ?? "toc").Contains("toc"));
            if (toc != null) foreach (var ol in toc.Elements().Where(e => e.Name.LocalName == "ol")) Walk(ol, 0);
            void Walk(XElement ol, int depth)
            {
                foreach (var li in ol.Elements().Where(e => e.Name.LocalName == "li"))
                {
                    var a = li.Elements().FirstOrDefault(e => e.Name.LocalName == "a");
                    if (a != null) Add(a.Value, navPath, Attr(a, "href"), depth);
                    foreach (var sub in li.Elements().Where(e => e.Name.LocalName == "ol")) Walk(sub, depth + 1);
                }
            }
        }
        if (m.Toc.Count == 0 && items.Values.FirstOrDefault(i => i.Type == "application/x-dtbncx+xml").Path is { } ncxPath && Xml(Text(ncxPath)) is { } ncx)
            foreach (var p in All(ncx, "navPoint"))
                Add(All(p, "text").FirstOrDefault()?.Value ?? "", ncxPath, Attr(All(p, "content").FirstOrDefault(), "src"), p.Ancestors().Count(a => a.Name.LocalName == "navPoint"));
        return m;

        void Add(string title, string from, string? href, int depth)
        {
            title = Ws().Replace(title, " ").Trim();
            if (href == null || title.Length == 0 || !sectionOf.TryGetValue(Resolve(from, href), out var at)) return;
            m.Toc.Add(new TocItem(title, at, href.Contains('#') ? href[(href.IndexOf('#') + 1)..] : null, depth));
        }
    }

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)] private static partial Regex Comments();
    [GeneratedRegex(@"@(import|charset|namespace)[^;{]*;", RegexOptions.IgnoreCase)] private static partial Regex AtLine();
    [GeneratedRegex(@"@(font-face|page|media|supports|-ms-viewport)[^{]*\{(?:[^{}]|\{[^{}]*\})*\}", RegexOptions.IgnoreCase)] private static partial Regex AtBlock();
    [GeneratedRegex(@"([^{}]+)\{([^{}]*)\}")] private static partial Regex Rule();
    [GeneratedRegex(@"(?<![\w.#-])(html|body|:root)(?![\w-])", RegexOptions.IgnoreCase)] private static partial Regex RootSelector();
    [GeneratedRegex(@"(font-size\s*:\s*)([\d.]+)(px|pt)", RegexOptions.IgnoreCase)] private static partial Regex AbsoluteFont();
    static readonly string[] Dropped = ["font-family", "line-height", "color", "background", "position", "writing-mode", "column", "width", "height", "min-", "max-", "overflow", "z-index", "float-offset", "text-orientation", "cursor", "transform", "animation", "filter", "-webkit-", "-epub-", "-moz-", "adobe-"];

    static string Declarations(string body)
    {
        var keep = new StringBuilder();
        foreach (var d in body.Split(';'))
        {
            var at = d.IndexOf(':');
            if (at < 0 || d.Contains("url(", StringComparison.OrdinalIgnoreCase) || d.Contains('<') || d.Contains("expression", StringComparison.OrdinalIgnoreCase)) continue;
            var prop = d[..at].Trim().ToLowerInvariant();
            if (Dropped.Any(x => prop.StartsWith(x))) continue;
            keep.Append(AbsoluteFont().Replace(d.Trim(), x => $"{x.Groups[1].Value}{double.Parse(x.Groups[2].Value) / (x.Groups[3].Value.ToLowerInvariant() == "pt" ? 12 : 16):0.###}em")).Append(';');
        }
        return keep.ToString();
    }

    /// Keeps the book's emphasis and spacing, and drops what fights the reader's own font, colour and page size.
    static string ScopeCss(string css)
    {
        css = AtBlock().Replace(AtLine().Replace(Comments().Replace(css, ""), ""), "");
        var outp = new StringBuilder();
        foreach (Match r in Rule().Matches(css))
        {
            var sel = r.Groups[1].Value.Trim();
            if (sel.StartsWith('@') || sel.Contains('<')) continue;
            var body = Declarations(r.Groups[2].Value);
            if (body.Length > 0) outp.Append(RootSelector().Replace(sel, ".book")).Append('{').Append(body).Append("}\n");
        }
        return outp.ToString();
    }

    static readonly HashSet<string> Allowed = [.. "a abbr aside article b bdi bdo blockquote br caption center cite code col colgroup dd del dfn div dl dt em figcaption figure footer h1 h2 h3 h4 h5 h6 header hr i img ins kbd li main mark nav ol p pre q rb rp rt rtc ruby s samp section small span strike strong sub sup table tbody td tfoot th thead time tr tt u ul var big font".Split(' ')];
    static readonly HashSet<string> Skipped = [.. "script style head title iframe object embed form input button textarea select video audio canvas link meta noscript template math".Split(' ')];

    /// One section as safe HTML: only known tags, no scripts, pictures and links rewritten.
    public string SectionHtml(Book b, Meta m, int section)
    {
        var path = m.Sections[section].Entry;
        if (Naming.IsImage(path)) return Picture(path, null);
        var body = All(Xml(Text(path)), "body").FirstOrDefault();
        if (body == null) return "";
        var sb = new StringBuilder();
        var sections = m.Sections.Select((s, i) => (s.Entry, i)).ToDictionary(x => x.Entry, x => x.i, StringComparer.OrdinalIgnoreCase);
        var cls = Attr(body, "class");
        sb.Append("<div class=\"").Append(WebUtility.HtmlEncode(cls)).Append('"').Append(Attr(body, "id") is { } id ? $" id=\"{WebUtility.HtmlEncode(id)}\"" : "").Append('>');
        foreach (var n in body.Nodes()) Write(n);
        return sb.Append("</div>").ToString();

        string Picture(string entry, XElement? e)
        {
            if (!_index.TryGetValue(entry, out var i)) return "";
            int w = 0, h = 0;
            if (!entry.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                using (var s = _zip.Entries[i].Open()) (w, h) = Images.SizeOf(s);
            var size = w > 0 ? $" width=\"{w}\" height=\"{h}\"" : "";
            var big = w >= 300 && h >= 300 ? "pic" : "";
            return $"<img src=\"/r/{b.Id}/{b.Version}/{i}\"{size} class=\"{big} {WebUtility.HtmlEncode(Attr(e, "class"))}\" alt=\"{WebUtility.HtmlEncode(Attr(e, "alt"))}\">";
        }

        void Write(XNode n)
        {
            if (n is XText t) { sb.Append(WebUtility.HtmlEncode(t.Value)); return; }
            if (n is not XElement e) return;
            var tag = e.Name.LocalName.ToLowerInvariant();
            if (Skipped.Contains(tag)) return;
            if (ImageRef(e) is { } src) { sb.Append(Picture(Resolve(path, src), e)); return; }
            if (!Allowed.Contains(tag)) { foreach (var c in e.Nodes()) Write(c); return; }
            sb.Append('<').Append(tag);
            foreach (var a in e.Attributes())
            {
                var k = a.Name.LocalName.ToLowerInvariant();
                if (k is "class" or "id" or "lang" or "dir" or "title" or "colspan" or "rowspan" or "start" or "value")
                    sb.Append(' ').Append(k).Append("=\"").Append(WebUtility.HtmlEncode(a.Value)).Append('"');
                else if (k == "style" && Declarations(a.Value) is { Length: > 0 } st)
                    sb.Append(" style=\"").Append(WebUtility.HtmlEncode(st)).Append('"');
                else if (k == "href" && tag == "a")
                {
                    var hash = a.Value.IndexOf('#');
                    if (Regex.IsMatch(a.Value, "^https?://", RegexOptions.IgnoreCase))
                        sb.Append(" target=\"_blank\" rel=\"noreferrer\" href=\"").Append(WebUtility.HtmlEncode(a.Value)).Append('"');
                    else if (sections.TryGetValue(hash == 0 ? path : Resolve(path, a.Value), out var to))
                        sb.Append(" class=\"link\" data-s=\"").Append(to).Append("\" data-f=\"").Append(WebUtility.HtmlEncode(hash >= 0 ? a.Value[(hash + 1)..] : "")).Append('"');
                }
            }
            sb.Append('>');
            if (tag is "br" or "hr" or "col") return;
            foreach (var c in e.Nodes()) Write(c);
            sb.Append("</").Append(tag).Append('>');
        }
    }
}
