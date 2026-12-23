using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace SignalDesk.Infrastructure.Media;

/// <summary>
/// Day 9: text widths from a TrueType font's own advance widths (cmap + hmtx), so the thumbnail's pills and headline fit
/// their text. No shaping or kerning: close enough for sizing boxes. When the font file is missing (tests on Windows),
/// an average-width estimate is used instead.
/// </summary>
public sealed class FontMetrics
{
    private static readonly ConcurrentDictionary<string, FontMetrics?> Cache = new();
    private readonly Dictionary<int, int> glyphOf = [];
    private readonly ushort[] advances = [];
    private readonly int unitsPerEm = 1000;

    private FontMetrics(byte[] f)
    {
        var tables = new Dictionary<string, int>();
        var count = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(4));
        for (var i = 0; i < count; i++)
        {
            var at = 12 + i * 16;
            tables[System.Text.Encoding.ASCII.GetString(f, at, 4)] = (int)BinaryPrimitives.ReadUInt32BigEndian(f.AsSpan(at + 8));
        }
        unitsPerEm = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(tables["head"] + 18));
        var metrics = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(tables["hhea"] + 34));
        var hmtx = tables["hmtx"];
        advances = new ushort[metrics];
        for (var i = 0; i < metrics; i++) advances[i] = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(hmtx + i * 4));
        ReadCmap(f, tables["cmap"]);
    }

    private void ReadCmap(byte[] f, int cmap)
    {
        var n = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(cmap + 2));
        int best = -1, bestFormat = 0;
        for (var i = 0; i < n; i++)
        {
            var rec = cmap + 4 + i * 8;
            var platform = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(rec));
            var offset = cmap + (int)BinaryPrimitives.ReadUInt32BigEndian(f.AsSpan(rec + 4));
            var format = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(offset));
            if ((platform is 0 or 3) && (format == 12 || (format == 4 && bestFormat != 12))) { best = offset; bestFormat = format; }
        }
        if (best < 0) return;
        if (bestFormat == 12)
        {
            var groups = BinaryPrimitives.ReadUInt32BigEndian(f.AsSpan(best + 12));
            for (var g = 0; g < groups; g++)
            {
                var at = best + 16 + g * 12;
                var start = (int)BinaryPrimitives.ReadUInt32BigEndian(f.AsSpan(at));
                var end = (int)BinaryPrimitives.ReadUInt32BigEndian(f.AsSpan(at + 4));
                var glyph = (int)BinaryPrimitives.ReadUInt32BigEndian(f.AsSpan(at + 8));
                for (var c = start; c <= end && c < 0x30000; c++) glyphOf[c] = glyph + (c - start);
            }
            return;
        }
        var segX2 = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(best + 6));
        var ends = best + 14;
        var starts = ends + segX2 + 2;
        var deltas = starts + segX2;
        var ranges = deltas + segX2;
        for (var s = 0; s < segX2 / 2; s++)
        {
            int end = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(ends + s * 2));
            int start = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(starts + s * 2));
            var delta = BinaryPrimitives.ReadInt16BigEndian(f.AsSpan(deltas + s * 2));
            int range = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(ranges + s * 2));
            for (var c = start; c <= end && c != 0xFFFF; c++)
            {
                int glyph;
                if (range == 0) glyph = (c + delta) & 0xFFFF;
                else
                {
                    var at = ranges + s * 2 + range + (c - start) * 2;
                    if (at + 2 > f.Length) continue;
                    glyph = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(at));
                    if (glyph != 0) glyph = (glyph + delta) & 0xFFFF;
                }
                if (glyph != 0) glyphOf[c] = glyph;
            }
        }
    }

    /// <summary>The font at this path, or null when it can't be read.</summary>
    public static FontMetrics? Load(string path) => Cache.GetOrAdd(path, p =>
    {
        try { return File.Exists(p) ? new FontMetrics(File.ReadAllBytes(p)) : null; }
        catch (Exception ex) when (ex is IOException or ArgumentException or KeyNotFoundException or IndexOutOfRangeException) { return null; }
    });

    /// <summary>Width in pixels of the text at this font size.</summary>
    public double Width(string text, double size)
    {
        double units = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var glyph = glyphOf.GetValueOrDefault(rune.Value);
            units += advances.Length == 0 ? unitsPerEm * 0.55 : advances[Math.Min(glyph, advances.Length - 1)];
        }
        return units * size / unitsPerEm;
    }

    /// <summary>Width with this font if it loads, else an estimate (about 0.6 em per character, 0.68 for capitals).</summary>
    public static double Measure(string fontPath, string text, double size) =>
        Load(fontPath)?.Width(text, size) ?? text.Sum(c => char.IsUpper(c) ? 0.68 : char.IsWhiteSpace(c) ? 0.27 : 0.56) * size;
}
