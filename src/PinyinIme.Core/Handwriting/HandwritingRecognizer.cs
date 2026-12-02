using System.Text;
using PinyinIme.Core.Models;
using PinyinIme.Core.Storage;
using PinyinIme.Core.Text;

namespace PinyinIme.Core.Handwriting;

public readonly record struct StrokePoint(double X, double Y);

public sealed record HandwritingMatch(
    string SimplifiedChar,
    string DisplayChar,
    string PinyinTone,
    string HanViet,
    string MeaningVi,
    double Distance);

public sealed class HandwritingRecognizer
{
    private const int DefaultPointsPerStroke = 8;
    private readonly int _pointsPerStroke;
    private readonly Dictionary<int, List<CharTemplate>> _templatesByStrokeCount = new();

    private sealed record CharTemplate(string Character, int StrokeCount, byte[] Coords);

    public int CharacterCount { get; }

    public HandwritingRecognizer(string binaryFilePath)
    {
        if (!File.Exists(binaryFilePath))
        {
            throw new FileNotFoundException("Handwriting stroke database not found.", binaryFilePath);
        }

        using var fs = new FileStream(binaryFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var br = new BinaryReader(fs, Encoding.UTF8);

        var magic = br.ReadBytes(4);
        if (magic.Length != 4 || magic[0] != (byte)'P' || magic[1] != (byte)'Y' || magic[2] != (byte)'H' || magic[3] != (byte)'W')
        {
            throw new InvalidDataException("Invalid handwriting database header.");
        }

        var version = br.ReadByte();
        if (version != 1)
        {
            throw new InvalidDataException($"Unsupported handwriting database version: {version}");
        }

        _pointsPerStroke = br.ReadByte();
        if (_pointsPerStroke <= 1)
        {
            throw new InvalidDataException("Invalid points per stroke.");
        }

        var count = br.ReadUInt32();
        var loaded = 0;

        for (uint i = 0; i < count; i++)
        {
            var byteLen = br.ReadByte();
            var strokeCount = br.ReadByte();
            var chBytes = br.ReadBytes(byteLen);
            var coordsLen = strokeCount * _pointsPerStroke * 2;
            var coords = br.ReadBytes(coordsLen);
            if (chBytes.Length != byteLen || coords.Length != coordsLen)
            {
                break;
            }

            var ch = Encoding.UTF8.GetString(chBytes);
            if (!_templatesByStrokeCount.TryGetValue(strokeCount, out var bucket))
            {
                bucket = new List<CharTemplate>();
                _templatesByStrokeCount[strokeCount] = bucket;
            }

            bucket.Add(new CharTemplate(ch, strokeCount, coords));
            loaded++;
        }

        CharacterCount = loaded;
    }

    public IReadOnlyList<HandwritingMatch> Recognize(
        IReadOnlyList<IReadOnlyList<StrokePoint>> strokes,
        IDictionaryRepository? dictionary = null,
        IScriptConverter? scriptConverter = null,
        ChineseScriptMode scriptMode = ChineseScriptMode.Simplified,
        int maxResults = 12)
    {
        if (strokes is null || strokes.Count == 0 || maxResults <= 0)
        {
            return Array.Empty<HandwritingMatch>();
        }

        var normalized = NormalizeUserStrokes(strokes, _pointsPerStroke);
        var userStrokeCount = normalized.Length / (_pointsPerStroke * 2);
        if (userStrokeCount == 0)
        {
            return Array.Empty<HandwritingMatch>();
        }

        var scored = new List<(string Char, double Distance)>(64);

        // Search exact stroke count first, plus ±1 stroke tolerance for merged/split strokes
        int[] deltaOrder = userStrokeCount == 1 ? [0, 1] : [0, -1, 1];
        foreach (var delta in deltaOrder)
        {
            var targetCount = userStrokeCount + delta;
            if (targetCount <= 0 || !_templatesByStrokeCount.TryGetValue(targetCount, out var bucket))
            {
                continue;
            }

            var strokePenalty = delta == 0 ? 0.0 : 28.0;
            foreach (var tmpl in bucket)
            {
                var dist = ComputeDistance(normalized, userStrokeCount, tmpl.Coords, tmpl.StrokeCount, _pointsPerStroke) + strokePenalty;

                // Slight frequency tie-breaker boost for common characters in dictionary
                if (dictionary is not null)
                {
                    var reading = dictionary.GetBestReadingForChar(tmpl.Character);
                    if (reading is not null && reading.Freq > 0)
                    {
                        dist -= Math.Min(12.0, Math.Log10(reading.Freq + 10.0) * 1.4);
                    }
                    else
                    {
                        dist += 10.0;
                    }
                }

                scored.Add((tmpl.Character, dist));
            }
        }

        scored.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));

        var results = new List<HandwritingMatch>(Math.Min(maxResults, scored.Count));
        var seenDisplay = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (ch, dist) in scored)
        {
            if (results.Count >= maxResults) break;

            var display = scriptConverter is not null
                ? scriptConverter.Convert(ch, scriptMode)
                : ch;

            if (!seenDisplay.Add(display)) continue;

            var reading = dictionary?.GetBestReadingForChar(ch);
            results.Add(new HandwritingMatch(
                SimplifiedChar: ch,
                DisplayChar: display,
                PinyinTone: reading?.PinyinTone ?? string.Empty,
                HanViet: reading?.HanViet ?? string.Empty,
                MeaningVi: reading?.MeaningVi ?? string.Empty,
                Distance: dist));
        }

        return results;
    }

    private static byte[] NormalizeUserStrokes(IReadOnlyList<IReadOnlyList<StrokePoint>> strokes, int pointsPerStroke)
    {
        var nonEmpty = new List<IReadOnlyList<StrokePoint>>(strokes.Count);
        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;

        foreach (var s in strokes)
        {
            if (s is null || s.Count == 0) continue;
            nonEmpty.Add(s);
            foreach (var p in s)
            {
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }
        }

        if (nonEmpty.Count == 0) return Array.Empty<byte>();

        var width = maxX - minX;
        var height = maxY - minY;
        var scale = Math.Max(Math.Max(width, height), 1.0);
        var offsetX = (scale - width) * 0.5;
        var offsetY = (scale - height) * 0.5;

        var result = new byte[nonEmpty.Count * pointsPerStroke * 2];
        var outIdx = 0;

        foreach (var stroke in nonEmpty)
        {
            var resampled = ResampleStroke(stroke, pointsPerStroke);
            for (var i = 0; i < pointsPerStroke; i++)
            {
                var nx = (int)Math.Round(((resampled[i].X - minX + offsetX) / scale) * 255.0);
                var ny = (int)Math.Round(((resampled[i].Y - minY + offsetY) / scale) * 255.0);
                result[outIdx++] = (byte)Math.Clamp(nx, 0, 255);
                result[outIdx++] = (byte)Math.Clamp(ny, 0, 255);
            }
        }

        return result;
    }

    private static StrokePoint[] ResampleStroke(IReadOnlyList<StrokePoint> pts, int targetN)
    {
        var output = new StrokePoint[targetN];
        if (pts.Count == 1)
        {
            Array.Fill(output, pts[0]);
            return output;
        }

        var dists = new double[pts.Count];
        var total = 0.0;
        for (var i = 1; i < pts.Count; i++)
        {
            var dx = pts[i].X - pts[i - 1].X;
            var dy = pts[i].Y - pts[i - 1].Y;
            total += Math.Sqrt(dx * dx + dy * dy);
            dists[i] = total;
        }

        if (total < 1e-6)
        {
            Array.Fill(output, pts[0]);
            return output;
        }

        var seg = 0;
        for (var k = 0; k < targetN; k++)
        {
            var targetD = (k / (double)(targetN - 1)) * total;
            while (seg < dists.Length - 2 && dists[seg + 1] < targetD)
            {
                seg++;
            }

            var d0 = dists[seg];
            var d1 = dists[seg + 1];
            var span = d1 - d0;
            var t = span < 1e-9 ? 0.0 : (targetD - d0) / span;
            output[k] = new StrokePoint(
                pts[seg].X + t * (pts[seg + 1].X - pts[seg].X),
                pts[seg].Y + t * (pts[seg + 1].Y - pts[seg].Y));
        }

        return output;
    }

    private static double ComputeDistance(byte[] user, int userCount, byte[] tmpl, int tmplCount, int pts)
    {
        var stride = pts * 2;
        if (userCount == tmplCount)
        {
            var total = 0.0;
            for (var s = 0; s < userCount; s++)
            {
                total += StrokeDistance(user, s * stride, tmpl, s * stride, pts);
            }

            return total / userCount;
        }

        // Different stroke count (±1): greedy best-match alignment preserving approximate order
        var totalDist = 0.0;
        var minCount = Math.Min(userCount, tmplCount);
        for (var i = 0; i < minCount; i++)
        {
            var best = double.PositiveInfinity;
            var jStart = Math.Max(0, i - 1);
            var jEnd = Math.Min(tmplCount - 1, i + 1);
            for (var j = jStart; j <= jEnd; j++)
            {
                var d = StrokeDistance(user, i * stride, tmpl, j * stride, pts);
                if (d < best) best = d;
            }

            totalDist += best;
        }

        return totalDist / minCount;
    }

    private static double StrokeDistance(byte[] a, int aOff, byte[] b, int bOff, int pts)
    {
        var posDist = 0.0;
        for (var i = 0; i < pts; i++)
        {
            var dx = a[aOff + i * 2] - b[bOff + i * 2];
            var dy = a[aOff + i * 2 + 1] - b[bOff + i * 2 + 1];
            posDist += Math.Sqrt(dx * dx + dy * dy);
        }

        // Also compare overall stroke direction vector (start -> end)
        var aDx = a[aOff + (pts - 1) * 2] - a[aOff];
        var aDy = a[aOff + (pts - 1) * 2 + 1] - a[aOff + 1];
        var bDx = b[bOff + (pts - 1) * 2] - b[bOff];
        var bDy = b[bOff + (pts - 1) * 2 + 1] - b[bOff + 1];
        var dirDist = Math.Sqrt((aDx - bDx) * (aDx - bDx) + (aDy - bDy) * (aDy - bDy));

        return (posDist / pts) + dirDist * 0.35;
    }
}

