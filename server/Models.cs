namespace MangaReader;

enum Format { Pdf, Epub, Zip, Folder }

record Category(string Id, string Name, string Kind);

class Book
{
    public required string Id;
    public required string Path;
    public required Format Format;
    public required string Title;
    public string Group = "";
    public string? Creator;
    public long Size;
    public long Modified;           // UTC ticks
    public long Added;              // unix ms
    public string SeriesId = "";
    /// Changes whenever the file does, so it can be baked into URLs that are cached forever.
    public string Version => Naming.Hash($"{Meta.Schema}|{Size}|{Modified}")[..8];
}

class Series
{
    public required string Id;
    public required Category Category;
    public required string Title;
    public string? Creator;
    public string? CoverFile;
    public string CoverVersion = "";                               // changes when the picture does, even under the same name
    public List<Book> Books = [];
    public long Added => Books.Count == 0 ? 0 : Books.Max(b => b.Added);
}

record TocItem(string T, int P, string? F = null, int D = 0);
record Section(string Entry, int Chars);

/// Everything learned by opening a book once. Saved in cache/meta.
class Meta
{
    public const int Schema = 3;
    public string Version { get; set; } = "";
    public string Kind { get; set; } = "pages";          // pages | text
    public string? Error { get; set; }
    public string? Title { get; set; }
    public string? Author { get; set; }
    public string? About { get; set; }
    public bool? Rtl { get; set; }
    public bool Vertical { get; set; }                   // vertical Japanese text
    public int[] Sizes { get; set; } = [];               // w,h,w,h,...
    public string[] Entries { get; set; } = [];          // page image per page (zip entry index, or file name)
    public List<TocItem> Toc { get; set; } = [];
    public List<Section> Sections { get; set; } = [];
    public string? Cover { get; set; }
    public string? Css { get; set; }
    public int Count => Kind == "text" ? Sections.Count : Sizes.Length / 2;
}

class Progress
{
    public int P { get; set; }                           // page, or section of a novel
    public double O { get; set; }                        // scroll offset in the page, or character offset
    public double F { get; set; }                        // 0..1 through the book
    public bool Done { get; set; }
    public long T { get; set; }                          // unix ms, last read
}

class SeriesPrefs
{
    public string? Dir { get; set; }                     // rtl | ltr | strip
    public string? Layout { get; set; }                  // auto | single | double
    public bool? Shift { get; set; }                     // first page of a spread moved by one
}
