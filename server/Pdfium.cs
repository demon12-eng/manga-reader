using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MangaReader;

/// PDFium allows one call at a time per loaded library. Loading several copies of the DLL gives several
/// independent engines, so pages render in parallel. The last engine is kept for background indexing.
sealed class PdfPool
{
    readonly List<PdfEngine> _free = [];
    readonly SemaphoreSlim _slots;
    readonly PdfEngine _background;
    readonly Lock _gate = new();

    public PdfPool(string nativeDir, int size)
    {
        Directory.CreateDirectory(nativeDir);
        var src = new[] { Path.Combine(AppContext.BaseDirectory, "pdfium.dll"), Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native", "pdfium.dll") }.First(File.Exists);
        PdfEngine Load(int i)
        {
            var dst = Path.Combine(nativeDir, $"pdfium-{i}.dll");
            if (!File.Exists(dst) || new FileInfo(dst).Length != new FileInfo(src).Length) File.Copy(src, dst, true);
            return new PdfEngine(dst);
        }
        for (var i = 0; i < size; i++) _free.Add(Load(i));
        _background = Load(size);
        _slots = new SemaphoreSlim(size);
        _ = new Timer(_ => CloseIdle(), null, 15000, 15000);
    }

    public async Task<T> Run<T>(Book book, bool background, Func<PdfEngine, IntPtr, T> work)
    {
        if (background)
            return await Task.Run(() => { lock (_background) return work(_background, _background.Open(book)); });
        await _slots.WaitAsync();
        PdfEngine e;
        lock (_gate)
        {
            e = _free.Find(x => x.Has(book)) ?? _free[0];
            _free.Remove(e);
        }
        try { return await Task.Run(() => { lock (e) return work(e, e.Open(book)); }); }
        finally
        {
            lock (_gate) _free.Add(e);
            _slots.Release();
        }
    }

    void CloseIdle()
    {
        PdfEngine[] all;
        lock (_gate) all = [.. _free, _background];
        foreach (var e in all)
            if (Monitor.TryEnter(e)) try { e.CloseIdle(); } finally { Monitor.Exit(e); }
    }
}

record PdfImage(byte[] Jpeg);

unsafe sealed class PdfEngine
{
    [StructLayout(LayoutKind.Sequential)]
    struct FileAccessStruct { public uint Len; public IntPtr GetBlock; public IntPtr Param; }
    [StructLayout(LayoutKind.Sequential)]
    struct ImageMeta { public uint W, H; public float DpiX, DpiY; public uint Bpp; public int ColorSpace; public int Mcid; }
    [StructLayout(LayoutKind.Sequential)]
    struct Matrix { public float A, B, C, D, E, F; }

    sealed class Doc { public IntPtr Handle; public SafeFileHandle File = null!; public GCHandle Self; public FileAccessStruct* Access; public long Used; public string Key = ""; }

    readonly Dictionary<string, Doc> _docs = [];
    readonly delegate* unmanaged<FileAccessStruct*, byte*, IntPtr> _load;
    readonly delegate* unmanaged<uint> _lastError;
    readonly delegate* unmanaged<IntPtr, void> _close, _closePage, _bmpDestroy;
    readonly delegate* unmanaged<IntPtr, int> _pageCount, _objCount, _objType, _filterCount, _rotation, _transparent;
    readonly delegate* unmanaged<IntPtr, int, float*, int> _pageSize;
    readonly delegate* unmanaged<IntPtr, int, IntPtr> _loadPage, _getObj;
    readonly delegate* unmanaged<int, int, int, void*, int, IntPtr> _bmpCreate;
    readonly delegate* unmanaged<IntPtr, int, int, int, int, uint, int> _fill;
    readonly delegate* unmanaged<IntPtr, IntPtr, int, int, int, int, int, int, void> _render;
    readonly delegate* unmanaged<IntPtr, IntPtr, IntPtr> _firstChild, _nextSibling;
    readonly delegate* unmanaged<IntPtr, void*, uint, uint> _bmTitle;
    readonly delegate* unmanaged<IntPtr, IntPtr, IntPtr> _bmDest;
    readonly delegate* unmanaged<IntPtr, IntPtr, int> _destPage;
    readonly delegate* unmanaged<IntPtr, byte*, void*, uint, uint> _metaText, _viewerPref;
    readonly delegate* unmanaged<IntPtr, int, void*, uint, uint> _filter;
    readonly delegate* unmanaged<IntPtr, void*, uint, uint> _rawData;
    readonly delegate* unmanaged<IntPtr, IntPtr, ImageMeta*, int> _imageMeta;
    readonly delegate* unmanaged<IntPtr, Matrix*, int> _matrix;
    readonly delegate* unmanaged<IntPtr, float> _pageW, _pageH;

    public PdfEngine(string dll)
    {
        var lib = NativeLibrary.Load(dll);
        IntPtr X(string n) => NativeLibrary.GetExport(lib, n);
        ((delegate* unmanaged<void>)X("FPDF_InitLibrary"))();
        _load = (delegate* unmanaged<FileAccessStruct*, byte*, IntPtr>)X("FPDF_LoadCustomDocument");
        _lastError = (delegate* unmanaged<uint>)X("FPDF_GetLastError");
        _close = (delegate* unmanaged<IntPtr, void>)X("FPDF_CloseDocument");
        _closePage = (delegate* unmanaged<IntPtr, void>)X("FPDF_ClosePage");
        _bmpDestroy = (delegate* unmanaged<IntPtr, void>)X("FPDFBitmap_Destroy");
        _pageCount = (delegate* unmanaged<IntPtr, int>)X("FPDF_GetPageCount");
        _objCount = (delegate* unmanaged<IntPtr, int>)X("FPDFPage_CountObjects");
        _objType = (delegate* unmanaged<IntPtr, int>)X("FPDFPageObj_GetType");
        _filterCount = (delegate* unmanaged<IntPtr, int>)X("FPDFImageObj_GetImageFilterCount");
        _rotation = (delegate* unmanaged<IntPtr, int>)X("FPDFPage_GetRotation");
        _transparent = (delegate* unmanaged<IntPtr, int>)X("FPDFPageObj_HasTransparency");
        _pageSize = (delegate* unmanaged<IntPtr, int, float*, int>)X("FPDF_GetPageSizeByIndexF");
        _loadPage = (delegate* unmanaged<IntPtr, int, IntPtr>)X("FPDF_LoadPage");
        _getObj = (delegate* unmanaged<IntPtr, int, IntPtr>)X("FPDFPage_GetObject");
        _bmpCreate = (delegate* unmanaged<int, int, int, void*, int, IntPtr>)X("FPDFBitmap_CreateEx");
        _fill = (delegate* unmanaged<IntPtr, int, int, int, int, uint, int>)X("FPDFBitmap_FillRect");
        _render = (delegate* unmanaged<IntPtr, IntPtr, int, int, int, int, int, int, void>)X("FPDF_RenderPageBitmap");
        _firstChild = (delegate* unmanaged<IntPtr, IntPtr, IntPtr>)X("FPDFBookmark_GetFirstChild");
        _nextSibling = (delegate* unmanaged<IntPtr, IntPtr, IntPtr>)X("FPDFBookmark_GetNextSibling");
        _bmTitle = (delegate* unmanaged<IntPtr, void*, uint, uint>)X("FPDFBookmark_GetTitle");
        _bmDest = (delegate* unmanaged<IntPtr, IntPtr, IntPtr>)X("FPDFBookmark_GetDest");
        _destPage = (delegate* unmanaged<IntPtr, IntPtr, int>)X("FPDFDest_GetDestPageIndex");
        _metaText = (delegate* unmanaged<IntPtr, byte*, void*, uint, uint>)X("FPDF_GetMetaText");
        _viewerPref = (delegate* unmanaged<IntPtr, byte*, void*, uint, uint>)X("FPDF_VIEWERREF_GetName");
        _filter = (delegate* unmanaged<IntPtr, int, void*, uint, uint>)X("FPDFImageObj_GetImageFilter");
        _rawData = (delegate* unmanaged<IntPtr, void*, uint, uint>)X("FPDFImageObj_GetImageDataRaw");
        _imageMeta = (delegate* unmanaged<IntPtr, IntPtr, ImageMeta*, int>)X("FPDFImageObj_GetImageMetadata");
        _matrix = (delegate* unmanaged<IntPtr, Matrix*, int>)X("FPDFPageObj_GetMatrix");
        _pageW = (delegate* unmanaged<IntPtr, float>)X("FPDF_GetPageWidthF");
        _pageH = (delegate* unmanaged<IntPtr, float>)X("FPDF_GetPageHeightF");
    }

    static string Key(Book b) => b.Id + b.Version;
    public bool Has(Book b) => _docs.ContainsKey(Key(b));

    [UnmanagedCallersOnly]
    static int GetBlock(IntPtr param, uint pos, byte* buf, uint size)
    {
        try
        {
            var doc = (Doc)GCHandle.FromIntPtr(param).Target!;
            var span = new Span<byte>(buf, (int)size);
            long at = pos;
            while (span.Length > 0)
            {
                var n = RandomAccess.Read(doc.File, span, at);
                if (n == 0) return 0;
                span = span[n..]; at += n;
            }
            return 1;
        }
        catch { return 0; }
    }

    public IntPtr Open(Book b)
    {
        var key = Key(b);
        if (_docs.TryGetValue(key, out var d)) { d.Used = Environment.TickCount64; return d.Handle; }
        while (_docs.Count >= 3) Close(_docs.Values.MinBy(x => x.Used)!);
        d = new Doc { Key = key, Used = Environment.TickCount64, File = File.OpenHandle(b.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess) };
        d.Self = GCHandle.Alloc(d);
        d.Access = (FileAccessStruct*)NativeMemory.AllocZeroed((nuint)sizeof(FileAccessStruct));
        d.Access->Len = (uint)Math.Min(uint.MaxValue, RandomAccess.GetLength(d.File));
        d.Access->GetBlock = (IntPtr)(delegate* unmanaged<IntPtr, uint, byte*, uint, int>)&GetBlock;
        d.Access->Param = GCHandle.ToIntPtr(d.Self);
        d.Handle = _load(d.Access, null);
        if (d.Handle == 0)
        {
            var err = _lastError();
            Release(d);
            throw new InvalidDataException(err == 4 ? "This PDF needs a password." : "This PDF can't be opened. It may be damaged.");
        }
        _docs[key] = d;
        return d.Handle;
    }

    void Close(Doc d) { _docs.Remove(d.Key); _close(d.Handle); Release(d); }
    static void Release(Doc d) { d.File.Dispose(); d.Self.Free(); NativeMemory.Free(d.Access); }
    public void CloseIdle()
    {
        foreach (var d in _docs.Values.Where(x => Environment.TickCount64 - x.Used > 60000).ToList()) Close(d);
    }

    static string Utf16(Func<IntPtr, uint, uint> get)
    {
        var n = get(0, 0);
        if (n <= 2 || n > 1 << 20) return "";
        var buf = new byte[n];
        fixed (byte* p = buf) get((IntPtr)p, n);
        return Encoding.Unicode.GetString(buf, 0, (int)n - 2).Trim('\0', ' ');
    }

    string MetaText(IntPtr doc, string tag) => Utf16((p, n) =>
    {
        fixed (byte* t = Encoding.ASCII.GetBytes(tag + "\0")) return _metaText(doc, t, (void*)p, n);
    });

    public Meta ReadMeta(IntPtr doc)
    {
        var m = new Meta();
        var n = _pageCount(doc);
        m.Sizes = new int[n * 2];
        var wh = stackalloc float[2];
        for (var i = 0; i < n; i++)
        {
            wh[0] = 595; wh[1] = 842;
            _pageSize(doc, i, wh);
            m.Sizes[i * 2] = Math.Max(1, (int)MathF.Round(wh[0] * 2));
            m.Sizes[i * 2 + 1] = Math.Max(1, (int)MathF.Round(wh[1] * 2));
        }
        m.Title = MetaText(doc, "Title");
        m.Author = MetaText(doc, "Author");
        var dir = new byte[32];
        fixed (byte* k = "Direction\0"u8) fixed (byte* p = dir)
            if (_viewerPref(doc, k, p, 32) > 1 && Encoding.ASCII.GetString(dir).StartsWith("R2L")) m.Rtl = true;
        AddBookmarks(doc, 0, 0, m.Toc);
        return m;
    }

    void AddBookmarks(IntPtr doc, IntPtr parent, int depth, List<TocItem> to)
    {
        if (depth > 4) return;
        for (var b = _firstChild(doc, parent); b != 0 && to.Count < 2000; b = _nextSibling(doc, b))
        {
            var bm = b;
            var title = Utf16((p, n) => _bmTitle(bm, (void*)p, n));
            var dest = _bmDest(doc, b);
            var page = dest == 0 ? -1 : _destPage(doc, dest);
            if (page >= 0 && title.Length > 0) to.Add(new TocItem(title, page, null, depth));
            AddBookmarks(doc, b, depth + 1, to);
        }
    }

    /// Scanned books store each page as one JPEG. Handing that over untouched is faster and sharper than drawing it.
    public byte[]? EmbeddedJpeg(IntPtr doc, int index)
    {
        var page = _loadPage(doc, index);
        if (page == 0) return null;
        try
        {
            if (_objCount(page) != 1 || _rotation(page) != 0) return null;
            var o = _getObj(page, 0);
            if (_objType(o) != 3 || _filterCount(o) != 1 || _transparent(o) != 0) return null;
            var name = stackalloc byte[32];
            var len = _filter(o, 0, name, 32);
            if (len < 2 || len > 32 || Encoding.ASCII.GetString(name, (int)len - 1) != "DCTDecode") return null;
            ImageMeta im;
            if (_imageMeta(o, page, &im) == 0 || im.Bpp is not (8 or 24)) return null;
            if (im.ColorSpace is not (1 or 2 or 7)) return null;       // gray, RGB, ICC
            Matrix m;
            if (_matrix(o, &m) == 0) return null;
            float w = _pageW(page), h = _pageH(page), tol = Math.Max(w, h) * 0.01f;
            if (MathF.Abs(m.B) > .01f || MathF.Abs(m.C) > .01f || MathF.Abs(m.A - w) > tol || MathF.Abs(m.D - h) > tol) return null;
            if (MathF.Abs(m.E) > tol || MathF.Abs(m.F) > tol) return null;
            var n = _rawData(o, null, 0);
            if (n < 100) return null;
            var data = new byte[n];
            fixed (byte* p = data) _rawData(o, p, n);
            return data[0] == 0xFF && data[1] == 0xD8 ? data : null;
        }
        finally { _closePage(page); }
    }

    /// Draws a page as BGRx into the buffer.
    public void Render(IntPtr doc, int index, IntPtr pixels, int w, int h, int stride)
    {
        var page = _loadPage(doc, index);
        if (page == 0) throw new InvalidDataException("This page can't be read.");
        try
        {
            var bmp = _bmpCreate(w, h, 3, (void*)pixels, stride);
            _fill(bmp, 0, 0, w, h, 0xFFFFFFFF);
            _render(bmp, page, 0, 0, w, h, 0, 0x01);
            _bmpDestroy(bmp);
        }
        finally { _closePage(page); }
    }
}
