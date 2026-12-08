using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;

namespace ProKeyboardMod;

public enum CaseMode
{
    Lower = 0,
    CapitalizeFirst = 1,
    AllCaps = 2,
}

public readonly record struct Vec2(float X, float Y)
{
    public float Dist(Vec2 other)
    {
        float dx = X - other.X;
        float dy = Y - other.Y;
        return MathF.Sqrt(dx * dx + dy * dy);
    }
}

public readonly record struct SwipeCandidate(string Word, float Cost, int Rank);

public readonly record struct CaretContext(
    string ActiveWord,
    string PrevWord,
    int ActiveWordStart,
    int Caret,
    bool AtWordEnd);

/// <summary>
/// Continuous 2D polyline swipe decoder & prefix autocomplete engine over 19k+ frequency-ranked words.
/// </summary>
public sealed class GeometricSwipeEngine
{
    public const int ResampleCount = 28;
    public const float KeyPitchPx = 73.5f;

    // Normalized key centers (Canvas centered [-880..+880, -370..+370] divided by KeyPitchPx).
    private static readonly Dictionary<char, Vec2> KeyCenters = new()
    {
        ['a'] = new(-700.21f / KeyPitchPx, -72.0f / KeyPitchPx),
        ['b'] = new(-372.10f / KeyPitchPx, -176.0f / KeyPitchPx),
        ['c'] = new(-520.37f / KeyPitchPx, -176.0f / KeyPitchPx),
        ['d'] = new(-552.75f / KeyPitchPx, -72.0f / KeyPitchPx),
        ['e'] = new(-574.67f / KeyPitchPx, 32.0f / KeyPitchPx),
        ['f'] = new(-479.01f / KeyPitchPx, -72.0f / KeyPitchPx),
        ['g'] = new(-405.28f / KeyPitchPx, -72.0f / KeyPitchPx),
        ['h'] = new(-331.55f / KeyPitchPx, -72.0f / KeyPitchPx),
        ['i'] = new(-208.00f / KeyPitchPx, 32.0f / KeyPitchPx),
        ['j'] = new(-257.81f / KeyPitchPx, -72.0f / KeyPitchPx),
        ['k'] = new(-184.08f / KeyPitchPx, -72.0f / KeyPitchPx),
        ['l'] = new(-110.35f / KeyPitchPx, -72.0f / KeyPitchPx),
        ['m'] = new(-223.83f / KeyPitchPx, -176.0f / KeyPitchPx),
        ['n'] = new(-297.97f / KeyPitchPx, -176.0f / KeyPitchPx),
        ['o'] = new(-134.67f / KeyPitchPx, 32.0f / KeyPitchPx),
        ['p'] = new(-61.33f / KeyPitchPx, 32.0f / KeyPitchPx),
        ['q'] = new(-721.33f / KeyPitchPx, 32.0f / KeyPitchPx),
        ['r'] = new(-501.33f / KeyPitchPx, 32.0f / KeyPitchPx),
        ['s'] = new(-626.48f / KeyPitchPx, -72.0f / KeyPitchPx),
        ['t'] = new(-428.00f / KeyPitchPx, 32.0f / KeyPitchPx),
        ['u'] = new(-281.33f / KeyPitchPx, 32.0f / KeyPitchPx),
        ['v'] = new(-446.23f / KeyPitchPx, -176.0f / KeyPitchPx),
        ['w'] = new(-648.00f / KeyPitchPx, 32.0f / KeyPitchPx),
        ['x'] = new(-594.50f / KeyPitchPx, -176.0f / KeyPitchPx),
        ['y'] = new(-354.67f / KeyPitchPx, 32.0f / KeyPitchPx),
        ['z'] = new(-668.63f / KeyPitchPx, -176.0f / KeyPitchPx),
    };

    private sealed class WordTemplate
    {
        public string Word = string.Empty;
        public string Dedup = string.Empty;
        public int Rank;
        public float FreqBonus;
        public Vec2 First;
        public Vec2 Last;
        public float TotalLen;
        public Vec2[] KeyPts = Array.Empty<Vec2>();
        public Vec2[] Pts = Array.Empty<Vec2>();
    }

    private readonly List<WordTemplate> _templates = new(20000);
    private readonly Dictionary<string, WordTemplate> _byWord = new(20000, StringComparer.Ordinal);
    private readonly List<string> _wordList = new(20000);

    public int WordCount => _templates.Count;

    public GeometricSwipeEngine(IEnumerable<string>? words = null)
    {
        var list = words ?? LoadEmbeddedWords();
        int rank = 0;
        foreach (string raw in list)
        {
            string w = PersonalDictionary.SanitizeWord(raw);
            if (w.Length < 2 || _byWord.ContainsKey(w)) continue;
            var tpl = BuildTemplate(w, rank++);
            if (tpl != null)
            {
                _templates.Add(tpl);
                _byWord[w] = tpl;
                _wordList.Add(w);
            }
        }
    }

    public static Vec2 CanvasLocalToNormalized(float canvasLocalX, float canvasLocalY)
        => new(canvasLocalX / KeyPitchPx, canvasLocalY / KeyPitchPx);

    public static Vec2 GetKeyCenterCanvasLocal(char ch)
    {
        char lc = char.ToLowerInvariant(ch);
        if (!KeyCenters.TryGetValue(lc, out var norm)) return new Vec2(0, 0);
        return new Vec2(norm.X * KeyPitchPx, norm.Y * KeyPitchPx);
    }

    public static char DecodeClosestKey(Vec2 normPt)
    {
        char best = 'a';
        float bestD = float.MaxValue;
        foreach (var kv in KeyCenters)
        {
            float d = normPt.Dist(kv.Value);
            if (d < bestD)
            {
                bestD = d;
                best = kv.Key;
            }
        }
        return best;
    }

    public List<SwipeCandidate> MatchSwipeCanvas(
        IReadOnlyList<Vec2> canvasLocalPoints,
        string? prevWord = null,
        PersonalDictionary? personal = null,
        int topN = 4)
    {
        if (canvasLocalPoints.Count == 0) return new List<SwipeCandidate>();
        var normPts = new List<Vec2>(canvasLocalPoints.Count);
        for (int i = 0; i < canvasLocalPoints.Count; i++)
            normPts.Add(new Vec2(canvasLocalPoints[i].X / KeyPitchPx, canvasLocalPoints[i].Y / KeyPitchPx));
        return MatchSwipeNormalized(normPts, prevWord, personal, topN);
    }

    public List<SwipeCandidate> MatchSwipeNormalized(
        IReadOnlyList<Vec2> rawStroke,
        string? prevWord = null,
        PersonalDictionary? personal = null,
        int topN = 4)
    {
        if (rawStroke.Count == 0) return new List<SwipeCandidate>();

        // Compact duplicate jitter points (< 0.08 key-widths) before resampling
        var clean = new List<Vec2>(rawStroke.Count) { rawStroke[0] };
        for (int i = 1; i < rawStroke.Count; i++)
        {
            if (rawStroke[i].Dist(clean[^1]) >= 0.08f)
                clean.Add(rawStroke[i]);
        }
        if (rawStroke.Count > 1 && clean[^1].Dist(rawStroke[^1]) > 0.001f)
            clean.Add(rawStroke[^1]);

        float strokeLen = PolylineLength(clean);
        var resampled = Resample(clean, ResampleCount);
        var strokeCorners = ExtractCorners(clean);
        Vec2 sFirst = clean[0];
        Vec2 sLast = clean[^1];

        // Short tap-like touch without drag
        if (strokeLen < 0.35f)
        {
            char c = DecodeClosestKey(sFirst);
            return new List<SwipeCandidate> { new(c.ToString(), 0f, 0) };
        }

        if (personal != null)
        {
            foreach (string learned in personal.GetAllLearnedWords())
            {
                if (!_byWord.ContainsKey(learned))
                {
                    var extra = BuildTemplate(learned, 500);
                    if (extra != null)
                    {
                        _templates.Add(extra);
                        _byWord[learned] = extra;
                        _wordList.Add(learned);
                    }
                }
            }
        }

        string cleanPrev = PersonalDictionary.SanitizeWord(prevWord);
        var results = new List<SwipeCandidate>(64);

        foreach (float maxAnchorR in new[] { 1.55f, 2.35f })
        {
            results.Clear();
            float maxLenRatio = strokeLen * 2.4f + 2.0f;

            for (int wIdx = 0; wIdx < _templates.Count; wIdx++)
            {
                var tpl = _templates[wIdx];
                float dFirst = sFirst.Dist(tpl.First);
                if (dFirst > maxAnchorR) continue;
                float dLast = sLast.Dist(tpl.Last);
                if (dLast > maxAnchorR) continue;
                if (tpl.TotalLen > maxLenRatio) continue;

                float shapeSum = 0f;
                var wPts = tpl.Pts;
                for (int k = 0; k < ResampleCount; k++)
                    shapeSum += resampled[k].Dist(wPts[k]);
                float shapeAvg = shapeSum / ResampleCount;

                float wordMissSum = 0f;
                var wKeys = tpl.KeyPts;
                for (int i = 0; i < wKeys.Length; i++)
                {
                    Vec2 kp = wKeys[i];
                    float minD = float.MaxValue;
                    for (int k = 0; k < ResampleCount; k++)
                    {
                        float d = kp.Dist(resampled[k]);
                        if (d < minD) minD = d;
                    }
                    wordMissSum += minD;
                }
                float wordMissAvg = wordMissSum / wKeys.Length;

                float turnMissSum = 0f;
                float turnMissMax = 0f;
                for (int i = 0; i < strokeCorners.Count; i++)
                {
                    Vec2 cp = strokeCorners[i];
                    float minD = float.MaxValue;
                    for (int k = 0; k < ResampleCount; k++)
                    {
                        float d = cp.Dist(wPts[k]);
                        if (d < minD) minD = d;
                    }
                    turnMissSum += minD;
                    if (minD > turnMissMax) turnMissMax = minD;
                }
                float turnMissAvg = turnMissSum / strokeCorners.Count;

                float lenDiff = MathF.Abs(strokeLen - tpl.TotalLen);
                float normLenDiff = lenDiff / MathF.Max(MathF.Max(strokeLen, tpl.TotalLen), 1.0f);

                float cost =
                    shapeAvg * 1.05f +
                    (dFirst + dLast) * 0.70f +
                    wordMissAvg * 0.55f +
                    turnMissAvg * 0.75f +
                    turnMissMax * 0.28f +
                    normLenDiff * 0.45f -
                    tpl.FreqBonus;

                if (personal != null)
                {
                    int wc = personal.GetWordCount(tpl.Word);
                    if (wc > 0)
                        cost -= MathF.Min(0.42f, 0.14f + 0.08f * MathF.Log2(1 + wc));
                    int bc = personal.GetBigramCount(cleanPrev, tpl.Word);
                    if (bc > 0)
                        cost -= MathF.Min(0.35f, 0.15f + 0.07f * MathF.Log2(1 + bc));
                }

                results.Add(new SwipeCandidate(tpl.Word, cost, tpl.Rank));
            }

            if (results.Count >= topN || maxAnchorR > 2.0f)
                break;
        }

        results.Sort((a, b) =>
        {
            int c = a.Cost.CompareTo(b.Cost);
            return c != 0 ? c : a.Rank.CompareTo(b.Rank);
        });

        return results.Take(topN).ToList();
    }

    public List<(string Label, string SuffixWithSpace)> SuggestTap(
        string prefix,
        string? prevWord = null,
        PersonalDictionary? personal = null,
        int topN = 4)
    {
        string p = PersonalDictionary.SanitizeWord(prefix);
        if (string.IsNullOrEmpty(p))
            return new List<(string, string)>();

        string cleanPrev = PersonalDictionary.SanitizeWord(prevWord);
        var picked = new HashSet<string>(StringComparer.Ordinal);
        var scored = new List<(string Word, float Score)>();

        if (personal != null)
        {
            foreach (string w in personal.GetTopLearnedWordsStartingWith(p, 8))
            {
                if (picked.Add(w))
                {
                    float sc = 100f + personal.GetWordCount(w) * 10f + personal.GetBigramCount(cleanPrev, w) * 25f;
                    scored.Add((w, sc));
                }
            }
        }

        for (int i = 0; i < _wordList.Count && picked.Count < 24; i++)
        {
            string w = _wordList[i];
            if (w.StartsWith(p, StringComparison.Ordinal) && picked.Add(w))
            {
                float sc = 60f - MathF.Log10(10f + i) * 12f;
                if (personal != null)
                    sc += personal.GetBigramCount(cleanPrev, w) * 20f;
                scored.Add((w, sc));
            }
        }

        scored.Sort((a, b) => b.Score.CompareTo(a.Score));
        var outList = scored.Take(topN)
            .Select(x => (x.Word, (x.Word.Length >= p.Length ? x.Word[p.Length..] : string.Empty) + " "))
            .ToList();

        if (outList.Count == 0)
            outList.Add((p, " "));

        return outList;
    }

    public static CaretContext ExtractCaretContext(string? text, int caretPosition)
    {
        if (string.IsNullOrEmpty(text))
            return new CaretContext(string.Empty, string.Empty, 0, 0, true);

        int caret = (caretPosition < 0 || caretPosition > text.Length) ? text.Length : caretPosition;
        bool atWordEnd = caret >= text.Length || !char.IsLetter(text[caret]);

        int wordStart = caret;
        while (wordStart > 0 && char.IsLetter(text[wordStart - 1]))
            wordStart--;

        string activeWord = wordStart < caret
            ? text[wordStart..caret].ToLowerInvariant()
            : string.Empty;

        int prevEnd = wordStart;
        while (prevEnd > 0 && !char.IsLetter(text[prevEnd - 1]))
            prevEnd--;

        int prevStart = prevEnd;
        while (prevStart > 0 && char.IsLetter(text[prevStart - 1]))
            prevStart--;

        string prevWord = prevStart < prevEnd
            ? text[prevStart..prevEnd].ToLowerInvariant()
            : string.Empty;

        return new CaretContext(activeWord, prevWord, wordStart, caret, atWordEnd);
    }

    public static bool ShouldAutoCapitalize(string? text, int caretPosition)
    {
        if (string.IsNullOrEmpty(text)) return true;

        int caret = (caretPosition < 0 || caretPosition > text.Length) ? text.Length : caretPosition;
        if (caret == 0) return true;

        int i = caret - 1;
        bool sawSpaceOrTab = false;
        while (i >= 0 && (text[i] == ' ' || text[i] == '\t'))
        {
            sawSpaceOrTab = true;
            i--;
        }

        if (i < 0) return true; // Only spaces/tabs before caret
        if (text[i] == '\n' || text[i] == '\r') return true;
        if (sawSpaceOrTab && (text[i] == '.' || text[i] == '!' || text[i] == '?')) return true;

        return false;
    }

    public static string ApplyCasing(string text, CaseMode mode)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        switch (mode)
        {
            case CaseMode.AllCaps:
                return text.ToUpperInvariant();
            case CaseMode.CapitalizeFirst:
            {
                char[] chars = text.ToCharArray();
                for (int i = 0; i < chars.Length; i++)
                {
                    if (char.IsLetter(chars[i]))
                    {
                        chars[i] = char.ToUpperInvariant(chars[i]);
                        break;
                    }
                }
                return new string(chars);
            }
            default:
                return text;
        }
    }

    public static string ApplySentenceCasing(string phrase, CaseMode mode)
    {
        if (string.IsNullOrEmpty(phrase)) return string.Empty;
        if (mode == CaseMode.AllCaps) return phrase.ToUpperInvariant();
        if (mode == CaseMode.Lower) return phrase;

        var sb = new StringBuilder(phrase.Length);
        bool capNext = true;
        for (int i = 0; i < phrase.Length; i++)
        {
            char c = phrase[i];
            if (capNext && char.IsLetter(c))
            {
                sb.Append(char.ToUpperInvariant(c));
                capNext = false;
            }
            else
            {
                sb.Append(c);
                if (c == '.' || c == '!' || c == '?' || c == '\n' || c == '\r')
                    capNext = true;
                else if (capNext && !char.IsWhiteSpace(c))
                    capNext = false;
            }
        }
        return sb.ToString();
    }

    public static CaseMode InferPrefixCaseMode(string? rawPrefix, CaseMode keyboardMode)
    {
        if (keyboardMode == CaseMode.AllCaps) return CaseMode.AllCaps;
        if (string.IsNullOrEmpty(rawPrefix)) return keyboardMode;

        int letterCount = 0;
        bool allUpper = true;
        foreach (char c in rawPrefix)
        {
            if (char.IsLetter(c))
            {
                letterCount++;
                if (!char.IsUpper(c))
                    allUpper = false;
            }
        }

        if (letterCount >= 2 && allUpper) return CaseMode.AllCaps;
        foreach (char c in rawPrefix)
        {
            if (char.IsLetter(c))
                return char.IsUpper(c) ? CaseMode.CapitalizeFirst : CaseMode.Lower;
        }
        return keyboardMode;
    }

    private static WordTemplate? BuildTemplate(string word, int rank)
    {
        var pts = new List<Vec2>(word.Length);
        string dedup = string.Empty;
        char prevCh = '\0';
        foreach (char c in word)
        {
            if (!KeyCenters.TryGetValue(c, out var kc)) return null;
            if (c != prevCh)
            {
                pts.Add(kc);
                dedup += c;
                prevCh = c;
            }
        }
        if (pts.Count == 0) return null;

        float totalLen = PolylineLength(pts);
        float bonus = MathF.Max(0f, 0.24f - 0.052f * MathF.Log10(1f + rank));
        return new WordTemplate
        {
            Word = word,
            Dedup = dedup,
            Rank = rank,
            FreqBonus = bonus,
            First = pts[0],
            Last = pts[^1],
            TotalLen = totalLen,
            KeyPts = pts.ToArray(),
            Pts = Resample(pts, ResampleCount),
        };
    }

    public static List<Vec2> ExtractCorners(IReadOnlyList<Vec2> pts)
    {
        var corners = new List<Vec2>(16);
        if (pts.Count == 0) return corners;
        corners.Add(pts[0]);
        for (int i = 1; i < pts.Count - 1; i++)
        {
            float v1x = pts[i].X - pts[i - 1].X;
            float v1y = pts[i].Y - pts[i - 1].Y;
            float v2x = pts[i + 1].X - pts[i].X;
            float v2y = pts[i + 1].Y - pts[i].Y;
            float m1 = MathF.Sqrt(v1x * v1x + v1y * v1y);
            float m2 = MathF.Sqrt(v2x * v2x + v2y * v2y);
            if (m1 < 0.05f || m2 < 0.05f) continue;
            float dot = (v1x * v2x + v1y * v2y) / (m1 * m2);
            if (dot < 0.85f)
                corners.Add(pts[i]);
        }
        if (pts.Count > 1)
            corners.Add(pts[^1]);
        return corners;
    }

    public static float PolylineLength(IReadOnlyList<Vec2> pts)
    {
        float sum = 0f;
        for (int i = 1; i < pts.Count; i++)
            sum += pts[i].Dist(pts[i - 1]);
        return sum;
    }

    public static Vec2[] Resample(IReadOnlyList<Vec2> pts, int n)
    {
        var outPts = new Vec2[n];
        if (pts.Count == 0) return outPts;
        if (pts.Count == 1)
        {
            Array.Fill(outPts, pts[0]);
            return outPts;
        }

        float total = PolylineLength(pts);
        if (total < 1e-5f)
        {
            Array.Fill(outPts, pts[0]);
            return outPts;
        }

        float step = total / (n - 1);
        float acc = 0f;
        int outIdx = 1;
        outPts[0] = pts[0];
        Vec2 prev = pts[0];

        for (int i = 1; i < pts.Count && outIdx < n; i++)
        {
            Vec2 cur = pts[i];
            float d = cur.Dist(prev);
            while (acc + d >= step && outIdx < n)
            {
                float t = (step - acc) / d;
                Vec2 np = new(prev.X + (cur.X - prev.X) * t, prev.Y + (cur.Y - prev.Y) * t);
                outPts[outIdx++] = np;
                prev = np;
                d = cur.Dist(prev);
                acc = 0f;
            }
            acc += d;
            prev = cur;
        }
        while (outIdx < n)
            outPts[outIdx++] = pts[^1];

        return outPts;
    }

    private static List<string> LoadEmbeddedWords()
    {
        var asm = Assembly.GetExecutingAssembly();
        string? resName = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("words_20k.txt.gz", StringComparison.Ordinal));
        if (resName == null) return new List<string>();
        using Stream? s = asm.GetManifestResourceStream(resName);
        if (s == null) return new List<string>();
        using var gz = new GZipStream(s, CompressionMode.Decompress);
        using var sr = new StreamReader(gz);
        var list = new List<string>(20000);
        while (sr.ReadLine() is { } line)
        {
            string trimmed = line.Trim();
            if (trimmed.Length >= 2) list.Add(trimmed);
        }
        return list;
    }
}
