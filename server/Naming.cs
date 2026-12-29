using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MangaReader;

/// Turns messy file names into readable titles, and sorts "Ch 2" before "Ch 10".
static partial class Naming
{
    public static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".avif", ".bmp" };

    public static string Hash(string s) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant()[..12];

    public static bool IsImage(string path)
    {
        var n = Path.GetFileName(path);
        return !n.StartsWith('.') && !path.Contains("__MACOSX", StringComparison.Ordinal) && ImageExt.Contains(Path.GetExtension(n));
    }

    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)|\{[^}]*\}|【[^】]*】")] private static partial Regex Tags();
    [GeneratedRegex(@"\s{2,}")] private static partial Regex Spaces();
    [GeneratedRegex(@"^\s*[\[【]([^\]】]+)[\]】]")] private static partial Regex LeadTag();
    [GeneratedRegex(@"(?:^|[\s\-,.])(?:volume|vol|v)[\s.]*(\d+(?:\.\d+)?)(?![\w])|第\s*(\d+)\s*巻|(\d+)\s*巻", RegexOptions.IgnoreCase)] private static partial Regex Vol();
    [GeneratedRegex(@"(?:^|[\s\-,.])(?:chapter|chap|ch|c|episode|ep)[\s.]*(\d+(?:\.\d+)?)(?![\w])|#\s*(\d+(?:\.\d+)?)|第\s*(\d+)\s*話", RegexOptions.IgnoreCase)] private static partial Regex Ch();
    [GeneratedRegex(@"[\s\-]+(\d{1,4}(?:\.\d+)?)$")] private static partial Regex TrailingNumber();

    public static string Clean(string name)
    {
        var s = name.Replace('_', ' ');
        var c = Spaces().Replace(Tags().Replace(s, " "), " ").Trim(' ', '-', ',');
        return c.Length > 0 ? c : name.Trim();
    }

    /// "[Circle (Artist)] Title" is the usual doujin file name: the leading tag is the creator.
    public static string? Creator(string name)
    {
        var m = LeadTag().Match(name);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    static string? Num(Match m)
    {
        if (!m.Success) return null;
        for (var i = 1; i < m.Groups.Count; i++)
            if (m.Groups[i].Success)
            {
                var v = m.Groups[i].Value.TrimStart('0');
                return v.Length == 0 || v[0] == '.' ? "0" + v : v;
            }
        return null;
    }

    /// The part of a loose file's name that names its series, and whether a number followed it.
    public static (string Series, bool Marked, bool Trailing) SplitSeries(string fileName)
    {
        var c = Clean(fileName);
        var cut = c.Length;
        foreach (var m in new[] { Vol().Match(c), Ch().Match(c) })
            if (m.Success) cut = Math.Min(cut, m.Index);
        if (cut < c.Length)
        {
            var s = c[..cut].Trim(' ', '-', ',');
            return s.Length > 0 ? (s, true, false) : (c, false, false);
        }
        var t = TrailingNumber().Match(c);
        return t.Success && t.Index > 0 ? (c[..t.Index].Trim(' ', '-', ','), false, true) : (c, false, false);
    }

    public static string BookTitle(string fileName, string series)
    {
        var c = Clean(fileName);
        var vol = Vol().Match(c);
        var ch = Ch().Match(c);
        string? v = Num(vol), h = Num(ch);
        if (v == null && h == null)
        {
            if (c.Length > series.Length && c.StartsWith(series, StringComparison.OrdinalIgnoreCase))
            {
                var rest = c[series.Length..].Trim(' ', '-', ',', ':');
                if (rest.Length > 0 && !rest.All(x => char.IsDigit(x) || x == '.')) return rest;
            }
            return c;
        }
        var end = Math.Max(vol.Success ? vol.Index + vol.Length : 0, ch.Success ? ch.Index + ch.Length : 0);
        var tail = c[end..].Trim(' ', '-', ',', ':', '.');
        var label = v != null && h != null ? $"Vol. {v} Ch. {h}" : v != null ? $"Volume {v}" : $"Chapter {h}";
        return tail.Length > 0 ? $"{label}: {tail}" : label;
    }

    public static readonly IComparer<string> Natural = Comparer<string>.Create(CompareNatural);

    static int CompareNatural(string? a, string? b)
    {
        a ??= ""; b ??= "";
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
                while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
                var x = a.AsSpan(si, i - si).TrimStart('0');
                var y = b.AsSpan(sj, j - sj).TrimStart('0');
                var d = x.Length != y.Length ? x.Length - y.Length : x.SequenceCompareTo(y);
                if (d != 0) return d;
            }
            else
            {
                // A path separator sorts first, so a folder's files stay together.
                int x = a[i] == '/' ? 0 : char.ToLowerInvariant(a[i]), y = b[j] == '/' ? 0 : char.ToLowerInvariant(b[j]);
                if (x != y) return x - y;
                i++; j++;
            }
        }
        var left = (a.Length - i) - (b.Length - j);
        return left != 0 ? left : string.CompareOrdinal(a, b);
    }
}
