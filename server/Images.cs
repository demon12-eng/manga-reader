using System.Collections.Concurrent;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace MangaReader;

record Img(byte[] Data, string Type);

/// Produces page images at the size the device asked for, and keeps the results on disk.
sealed class Images(string cacheDir, PdfPool pdf)
{
    public const int Full = 0;
    readonly ConcurrentDictionary<string, Lazy<Task<Img>>> _inFlight = new();
    readonly SemaphoreSlim _cpu = new(Math.Max(2, Environment.ProcessorCount / 2));

    static string TypeOf(ReadOnlySpan<byte> d) => d switch
    {
        [0xFF, 0xD8, ..] => "image/jpeg",
        [0x89, 0x50, 0x4E, 0x47, ..] => "image/png",
        [0x47, 0x49, 0x46, ..] => "image/gif",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
        [_, _, _, _, 0x66, 0x74, 0x79, 0x70, ..] => "image/avif",
        _ => "application/octet-stream"
    };

    public Task<Img> Page(Book b, Meta m, int i, int w, bool background = false) =>
        Cached($"pages/{b.Id}/{b.Version}-{i}-{w}", () => MakePage(b, m, i, w, background));

    public Task<Img> Thumb(Book b, Meta m, int i, bool background = false) =>
        Cached($"thumbs/{b.Id}/{b.Version}-{i}", async () =>
        {
            // A scan's own JPEG decodes straight to thumbnail size, many times faster than making the page first.
            var data = b.Format != Format.Pdf ? await Raw(b, m.Entries[i])
                : await pdf.Run(b, background, (e, doc) => e.EmbeddedJpeg(doc, i)) ?? (await MakePage(b, m, i, 300, background)).Data;
            return await Limited(() => Small(data, 200, 70));
        });

    public Task<Img> Cover(Book b, Meta m, string? file, string stamp = "", bool background = false) =>
        Cached($"covers/{b.Id}-{b.Version}{(file == null ? "" : "-" + stamp)}", async () =>
        {
            if (file != null) return Small(await File.ReadAllBytesAsync(file), 440, 82);
            if (b.Format == Format.Pdf) return Small((await MakePage(b, m, 0, 800, background)).Data, 440, 82);
            return Small(await Raw(b, m.Cover ?? m.Entries[0]), 440, 82);
        });

    public Task<Img> Resource(Book b, string entry, int w) =>
        Cached($"pages/{b.Id}/{b.Version}-r{entry}-{w}", async () => Fit(await Raw(b, entry), w));

    async Task<Img> Cached(string key, Func<Task<Img>> make)
    {
        var path = Path.Combine(cacheDir, key);
        if (File.Exists(path))
            try { var d = await File.ReadAllBytesAsync(path); if (d.Length > 0) return new Img(d, TypeOf(d)); } catch (IOException) { }
        var task = _inFlight.GetOrAdd(key, _ => new Lazy<Task<Img>>(async () =>
        {
            var img = await make();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
                await File.WriteAllBytesAsync(tmp, img.Data);
                File.Move(tmp, path, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // the cache is optional
            return img;
        }));
        try { return await task.Value; }
        finally { _inFlight.TryRemove(key, out _); }
    }

    public static async Task<byte[]> Raw(Book b, string entry)
    {
        if (b.Format == Format.Folder) return await File.ReadAllBytesAsync(Path.Combine(b.Path, entry));
        return await Task.Run(() =>
        {
            using var zip = Zips.Open(b.Path);
            var e = zip.Entries[int.Parse(entry)];
            var data = new byte[e.Length];
            using var s = e.Open();
            s.ReadExactly(data);
            return data;
        });
    }

    async Task<Img> MakePage(Book b, Meta m, int i, int w, bool background)
    {
        if (b.Format != Format.Pdf)
        {
            var raw = await Raw(b, m.Entries[i]);
            return await Limited(() => Fit(raw, w));
        }
        var jpeg = await pdf.Run(b, background, (e, doc) => e.EmbeddedJpeg(doc, i));
        if (jpeg != null) return await Limited(() => Fit(jpeg, w));

        double pw = m.Sizes[i * 2], ph = m.Sizes[i * 2 + 1];
        double rw = w == Full ? 3000 : w;
        if (pw > ph) rw *= 1.5;                                   // a spread is shown across the wide side of the screen
        rw = Math.Min(rw, Math.Sqrt(24e6 * pw / ph));             // very tall strips stay within what a tablet can decode
        int W = Math.Max(1, (int)rw), H = Math.Max(1, (int)Math.Round(rw * ph / pw));
        var stride = W * 4;
        var bmp = new SKBitmap(new SKImageInfo(W, H, SKColorType.Bgra8888, SKAlphaType.Opaque));
        try
        {
            await pdf.Run(b, background, (e, doc) => { e.Render(doc, i, bmp.GetPixels(), W, H, stride); return 0; });
            return await Limited(() => Encode(bmp));
        }
        finally { bmp.Dispose(); }
    }

    async Task<Img> Limited(Func<Img> f)
    {
        await _cpu.WaitAsync();
        try { return await Task.Run(f); } finally { _cpu.Release(); }
    }

    /// Passes the original through when it already suits the screen; otherwise shrinks it.
    static Img Fit(byte[] data, int w)
    {
        var type = TypeOf(data);
        if (type is "image/avif" or "image/gif") return new Img(data, type);
        using var codec = SKCodec.Create(new SKMemoryStream(data));
        if (codec == null) return new Img(data, type);
        var info = codec.Info;
        var web = type is "image/jpeg" or "image/png" or "image/webp";
        if (web && (w == Full || codec.EncodedOrigin != SKEncodedOrigin.TopLeft)) return new Img(data, type);
        double target = w == Full ? info.Width : info.Width > info.Height ? w * 1.5 : w;
        var shrink = info.Width > target * 1.2;
        if (web && !shrink && data.Length <= Math.Max(700_000, info.Width * (long)info.Height / 5)) return new Img(data, type);
        var small = Shrink(codec, shrink ? (int)target : info.Width);
        if (small == null) return new Img(data, type);
        using (small)
        {
            var outp = Encode(small);
            return web && outp.Data.Length >= data.Length ? new Img(data, type) : outp;
        }
    }

    static Img Small(byte[] data, int w, int quality)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(data));
        if (codec == null) return new Img(data, TypeOf(data));
        using var bmp = Shrink(codec, Math.Min(w, codec.Info.Width));
        if (bmp == null) return new Img(data, TypeOf(data));
        using var px = bmp.PeekPixels();
        using var d = px.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, quality));
        return new Img(d.ToArray(), "image/webp");
    }

    static SKBitmap? Shrink(SKCodec codec, int w)
    {
        var info = codec.Info;
        // JPEG can be decoded straight to a smaller size. Stay at least 1.5x over the target so detail survives.
        var size = info.Size;
        if (info.Width > w * 1.5)
        {
            var s = codec.GetScaledDimensions(Math.Min(1f, w * 1.5f / info.Width));
            if (s.Width >= w * 1.4) size = s;
        }
        var bmp = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul));
        var r = codec.GetPixels(bmp.Info, bmp.GetPixels());
        if (r is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) { bmp.Dispose(); return null; }
        if (bmp.AlphaType != SKAlphaType.Opaque) OnWhite(bmp);
        if (size.Width <= w) return bmp;
        var h = Math.Max(1, (int)Math.Round((double)info.Height * w / info.Width));
        using (bmp) return Lanczos(bmp, w, h);
    }

    static unsafe void OnWhite(SKBitmap b)
    {
        var p = (byte*)b.GetPixels();
        var n = (long)b.RowBytes * b.Height;
        for (long i = 0; i < n; i += 4)
        {
            var add = (byte)(255 - p[i + 3]);
            p[i] += add; p[i + 1] += add; p[i + 2] += add; p[i + 3] = 255;
        }
    }

    /// Screentone dots turn into moire with ordinary resizing, so pages use a proper Lanczos filter.
    static unsafe SKBitmap Lanczos(SKBitmap src, int dw, int dh)
    {
        int sw = src.Width, sh = src.Height;
        var (xs, xw, xn) = Weights(sw, dw);
        var (ys, yw, yn) = Weights(sh, dh);
        var mid = (Vector4*)NativeMemory.Alloc((nuint)((long)dw * sh * sizeof(Vector4)));
        var dst = new SKBitmap(new SKImageInfo(dw, dh, SKColorType.Bgra8888, SKAlphaType.Opaque));
        try
        {
            var sp = (byte*)src.GetPixels(); int ss = src.RowBytes;
            var dp = (byte*)dst.GetPixels(); int ds = dst.RowBytes;
            var par = new ParallelOptions { MaxDegreeOfParallelism = 8 };
            Parallel.For(0, (sh + 31) / 32, par, block =>
            {
                var row = new Vector4[sw];
                for (var y = block * 32; y < Math.Min(sh, block * 32 + 32); y++)
                {
                    var s = sp + (long)y * ss;
                    for (var x = 0; x < sw; x++, s += 4) row[x] = new Vector4(s[0], s[1], s[2], 255);
                    var o = mid + (long)y * dw;
                    for (var x = 0; x < dw; x++)
                    {
                        var acc = Vector4.Zero;
                        int from = xs[x], k = x * xn;
                        for (var t = 0; t < xn; t++) acc += row[Math.Clamp(from + t, 0, sw - 1)] * xw[k + t];
                        o[x] = acc;
                    }
                }
            });
            Parallel.For(0, (dh + 31) / 32, par, block =>
            {
                var acc = new Vector4[dw];
                for (var y = block * 32; y < Math.Min(dh, block * 32 + 32); y++)
                {
                    Array.Clear(acc);
                    for (var t = 0; t < yn; t++)
                    {
                        var wt = yw[y * yn + t];
                        if (wt == 0) continue;
                        var r = mid + (long)Math.Clamp(ys[y] + t, 0, sh - 1) * dw;
                        for (var x = 0; x < dw; x++) acc[x] += r[x] * wt;
                    }
                    var d = dp + (long)y * ds;
                    var half = new Vector4(.5f);
                    for (var x = 0; x < dw; x++, d += 4)
                    {
                        var v = Vector4.Clamp(acc[x] + half, Vector4.Zero, new Vector4(255));
                        d[0] = (byte)v.X; d[1] = (byte)v.Y; d[2] = (byte)v.Z; d[3] = 255;
                    }
                }
            });
            return dst;
        }
        finally { NativeMemory.Free(mid); }
    }

    static (int[] Start, float[] Weight, int Taps) Weights(int s, int d)
    {
        double scale = (double)s / d, radius = 2 * Math.Max(1, scale);
        var taps = (int)Math.Ceiling(radius * 2) + 1;
        var start = new int[d]; var weight = new float[d * taps];
        for (var i = 0; i < d; i++)
        {
            var c = (i + .5) * scale - .5;
            start[i] = (int)Math.Ceiling(c - radius);
            double sum = 0;
            for (var t = 0; t < taps; t++)
            {
                var x = Math.Abs(start[i] + t - c) / Math.Max(1, scale);
                var v = x < 1e-6 ? 1 : x >= 2 ? 0 : 2 * Math.Sin(Math.PI * x) * Math.Sin(Math.PI * x / 2) / (Math.PI * Math.PI * x * x);
                weight[i * taps + t] = (float)v; sum += v;
            }
            for (var t = 0; t < taps; t++) weight[i * taps + t] /= (float)sum;
        }
        return (start, weight, taps);
    }

    static unsafe Img Encode(SKBitmap b)
    {
        // Most manga pages are gray. Saying so makes them smaller to send and quicker to decode.
        // Sizes and pointers are read once: each is a call into native code, far too slow to repeat per pixel.
        int W = b.Width, H = b.Height, rb = b.RowBytes; var src = (byte*)b.GetPixels();
        var gray = true;
        for (var y = 0; y < H && gray; y += 2)
        {
            var p = src + (long)y * rb;
            for (var x = 0; x < W; x += 2, p += 8)
                if (Math.Abs(p[0] - p[1]) > 10 || Math.Abs(p[1] - p[2]) > 10) { gray = false; break; }
        }
        var opt = new SKJpegEncoderOptions(86, SKJpegEncoderDownsample.Downsample420, SKJpegEncoderAlphaOption.Ignore);
        if (!gray)
        {
            using var px = b.PeekPixels();
            using var d = px.Encode(opt);
            return new Img(d.ToArray(), "image/jpeg");
        }
        using var g = new SKBitmap(new SKImageInfo(W, H, SKColorType.Gray8, SKAlphaType.Opaque));
        var dst = (byte*)g.GetPixels(); var gb = g.RowBytes;
        for (var y = 0; y < H; y++)
        {
            var s = src + (long)y * rb;
            var o = dst + (long)y * gb;
            for (var x = 0; x < W; x++, s += 4) o[x] = (byte)((s[0] * 29 + s[1] * 150 + s[2] * 77) >> 8);
        }
        using var gp = g.PeekPixels();
        using var gd = gp.Encode(opt);
        return new Img(gd.ToArray(), "image/jpeg");
    }

    /// Reads only an image's header.
    public static (int W, int H) SizeOf(Stream s)
    {
        var head = new byte[65536];
        var n = s.ReadAtLeast(head, head.Length, false);
        var span = head.AsSpan(0, n);
        if (TypeOf(span) == "image/avif")
        {
            var at = span.IndexOf("ispe"u8);
            if (at > 0 && at + 16 <= n)
                return ((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(span[(at + 8)..]), (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(span[(at + 12)..]));
        }
        var r = Header(head[..n]);
        if (r.W > 0 || n < head.Length) return r.W > 0 ? r : (1000, 1414);
        using var all = new MemoryStream();                       // big embedded profiles can push the size past 64 KB
        all.Write(span); s.CopyTo(all);
        r = Header(all.ToArray());
        return r.W > 0 ? r : (1000, 1414);

        static (int W, int H) Header(byte[] d)
        {
            using var c = SKCodec.Create(new SKMemoryStream(d));
            if (c == null) return (0, 0);
            return (int)c.EncodedOrigin >= 5 ? (c.Info.Height, c.Info.Width) : (c.Info.Width, c.Info.Height);
        }
    }

    public void Prune(long maxBytes)
    {
        var dir = new DirectoryInfo(Path.Combine(cacheDir, "pages"));
        if (!dir.Exists) return;
        var files = dir.EnumerateFiles("*", SearchOption.AllDirectories).OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        long total = 0;
        foreach (var f in files)
            if ((total += f.Length) > maxBytes || f.Extension == ".tmp" && f.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1))
                try { f.Delete(); } catch (IOException) { }
    }
}

static class Zips
{
    public static ZipArchive Open(string path) =>
        new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.RandomAccess), ZipArchiveMode.Read);
}
