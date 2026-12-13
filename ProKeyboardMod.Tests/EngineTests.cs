using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using ProKeyboardMod;
using Xunit;

namespace ProKeyboardMod.Tests;

internal static class TestModuleInit
{
    [ModuleInitializer]
    internal static void Init()
    {
        string[] candidates =
        {
            Environment.GetEnvironmentVariable("RESONITE_DIR") ?? "",
            @"C:\Program Files (x86)\Steam\steamapps\common\Resonite",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "Steam", "steamapps", "common", "Resonite"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "Steam", "steamapps", "common", "Resonite"),
        };
        string? rDir = Array.Find(candidates, d => !string.IsNullOrEmpty(d) && File.Exists(Path.Combine(d, "FrooxEngine.dll")));
        if (rDir == null) return;

        AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
        {
            string fn = new AssemblyName(args.Name).Name + ".dll";
            foreach (string sub in new[] { rDir, Path.Combine(rDir, "Libraries"), Path.Combine(rDir, "rml_libs") })
            {
                string p = Path.Combine(sub, fn);
                if (File.Exists(p)) return Assembly.LoadFrom(p);
            }
            return null;
        };
    }
}

public sealed class EngineTests
{
    private static readonly GeometricSwipeEngine Engine = new();

    private static List<Vec2> SimulateCanvasStroke(string pathLetters, float jitterKeyRatio = 0f, int seed = 42)
    {
        var rng = new Random(seed);
        var pts = new List<Vec2>();
        var wp = new List<Vec2>();
        char prevCh = '\0';
        foreach (char ch in pathLetters)
        {
            if (ch == prevCh) continue;
            prevCh = ch;
            var c = GeometricSwipeEngine.GetKeyCenterCanvasLocal(ch);
            if (jitterKeyRatio > 0f)
            {
                float jx = (float)(rng.NextDouble() * 2 - 1) * jitterKeyRatio * GeometricSwipeEngine.KeyPitchPx;
                float jy = (float)(rng.NextDouble() * 2 - 1) * jitterKeyRatio * GeometricSwipeEngine.KeyPitchPx;
                c = new Vec2(c.X + jx, c.Y + jy);
            }
            wp.Add(c);
        }
        for (int i = 0; i < wp.Count - 1; i++)
        {
            float dx = wp[i + 1].X - wp[i].X;
            float dy = wp[i + 1].Y - wp[i].Y;
            float d = MathF.Sqrt(dx * dx + dy * dy);
            int steps = Math.Max(4, (int)(d / 10f));
            for (int s = 0; s < steps; s++)
            {
                float t = s / (float)steps;
                pts.Add(new Vec2(wp[i].X + dx * t, wp[i].Y + dy * t));
            }
        }
        pts.Add(wp[^1]);
        return pts;
    }

    [Fact]
    public void DictionaryLoads19kWordsCleanly()
    {
        Assert.True(Engine.WordCount >= 18000, $"Expected >= 18000 words, got {Engine.WordCount}");
    }

    [Theory]
    [InlineData("monster")]
    [InlineData("nacho")]
    [InlineData("jelly")]
    [InlineData("henry")]
    [InlineData("mode")]
    [InlineData("mother")]
    [InlineData("gobble")]
    [InlineData("elitist")]
    [InlineData("front")]
    [InlineData("me")]
    [InlineData("psychiatric")]
    [InlineData("grandma")]
    [InlineData("machine")]
    [InlineData("georgia")]
    [InlineData("coffee")]
    [InlineData("resonite")]
    [InlineData("keyboard")]
    public void ExactAndNoisyContinuousPolylineSwipeMatchesTarget(string word)
    {
        var stroke = SimulateCanvasStroke(word);
        var sw = Stopwatch.StartNew();
        var cands = Engine.MatchSwipeCanvas(stroke);
        sw.Stop();

        Assert.NotEmpty(cands);
        Assert.Equal(word, cands[0].Word);
        Assert.True(sw.Elapsed.TotalMilliseconds < 20.0, $"Match took {sw.Elapsed.TotalMilliseconds:F2}ms");

        var noisyStroke = SimulateCanvasStroke(word, jitterKeyRatio: 0.32f, seed: word.GetHashCode());
        var noisyCands = Engine.MatchSwipeCanvas(noisyStroke);
        Assert.Contains(noisyCands, c => c.Word == word);
    }

    [Theory]
    [InlineData("grandmna", "grandma")]
    [InlineData("grandmba", "grandma")]
    [InlineData("psyciatric", "psychiatric")]
    [InlineData("psychatric", "psychiatric")]
    [InlineData("cofe", "coffee")]
    public void SloppyAndExtraTransitPathsRecoverIntendedWord(string path, string expectedWord)
    {
        var stroke = SimulateCanvasStroke(path);
        var cands = Engine.MatchSwipeCanvas(stroke);
        Assert.NotEmpty(cands);
        Assert.Equal(expectedWord, cands[0].Word);
    }

    [Fact]
    public void PersonalDictionaryPersistsAndPromotesCustomWordsAndBigrams()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"prokb_pdict_{Guid.NewGuid():N}.json");
        try
        {
            var pd1 = new PersonalDictionary(tmp);
            pd1.LearnWord("zqxcustom", "hello");
            pd1.LearnWord("zqxcustom", "hello");

            var pd2 = new PersonalDictionary(tmp);
            Assert.Equal(2, pd2.GetWordCount("zqxcustom"));
            Assert.Equal(2, pd2.GetBigramCount("hello", "zqxcustom"));

            var tap = Engine.SuggestTap("zqx", "hello", pd2, 4);
            Assert.Equal("zqxcustom", tap[0].Label);

            var swp = Engine.MatchSwipeCanvas(SimulateCanvasStroke("zqxcustom"), "hello", pd2, 4);
            Assert.Equal("zqxcustom", swp[0].Word);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void AudioResamplerDownsamples48kTo16kAndCleansTranscript()
    {
        var mono48k = new float[4800];
        for (int i = 0; i < mono48k.Length; i++)
            mono48k[i] = MathF.Sin(2f * MathF.PI * 440f * i / 48000f);

        var out16k = new List<float>();
        double phase = 0.0;
        OfflineWhisperStt.ResampleMonoTo16k(mono48k, 48000, out16k, ref phase);

        Assert.InRange(out16k.Count, 1595, 1605);
        Assert.Equal("hello world", OfflineWhisperStt.CleanWhisperText(" [BLANK_AUDIO]  hello   world (music) "));
        string rid = OfflineWhisperStt.ResolveRuntimeRid();
        Assert.False(string.IsNullOrWhiteSpace(rid));
        Assert.Contains("-", rid);
    }

    [Fact]
    public void ExtractCaretContextTracksActiveAndPreviousWordsAtCaret()
    {
        var c1 = GeometricSwipeEngine.ExtractCaretContext("hey how are yo", -1);
        Assert.Equal("yo", c1.ActiveWord);
        Assert.Equal("are", c1.PrevWord);
        Assert.Equal(12, c1.ActiveWordStart);
        Assert.Equal(14, c1.Caret);
        Assert.True(c1.AtWordEnd);

        var c1End = GeometricSwipeEngine.ExtractCaretContext("hey how are yo", 14);
        Assert.Equal(c1, c1End);

        var c2 = GeometricSwipeEngine.ExtractCaretContext("hello ", 6);
        Assert.Equal(string.Empty, c2.ActiveWord);
        Assert.Equal("hello", c2.PrevWord);
        Assert.Equal(6, c2.Caret);
        Assert.True(c2.AtWordEnd);

        var c3 = GeometricSwipeEngine.ExtractCaretContext("hello world", 5);
        Assert.Equal("hello", c3.ActiveWord);
        Assert.Equal(string.Empty, c3.PrevWord);
        Assert.True(c3.AtWordEnd);

        var c4 = GeometricSwipeEngine.ExtractCaretContext("hello world", 3);
        Assert.Equal("hel", c4.ActiveWord);
        Assert.Equal(string.Empty, c4.PrevWord);
        Assert.False(c4.AtWordEnd);

        var c5 = GeometricSwipeEngine.ExtractCaretContext("first, sec", 10);
        Assert.Equal("sec", c5.ActiveWord);
        Assert.Equal("first", c5.PrevWord);
        Assert.True(c5.AtWordEnd);

        var c6 = GeometricSwipeEngine.ExtractCaretContext("", 0);
        Assert.Equal(string.Empty, c6.ActiveWord);
        Assert.Equal(string.Empty, c6.PrevWord);
        Assert.Equal(0, c6.Caret);
        Assert.True(c6.AtWordEnd);
    }

    [Theory]
    [InlineData("", 0, true)]
    [InlineData("   ", 3, true)]
    [InlineData("hello\n", 6, true)]
    [InlineData("Hello. ", 7, true)]
    [InlineData("Wait!  ", 7, true)]
    [InlineData("Really? ", 8, true)]
    [InlineData("Hello.", 6, false)]
    [InlineData("hel", 3, false)]
    [InlineData("hello ", 6, false)]
    [InlineData("hello world", 5, false)]
    public void ShouldAutoCapitalizeDetectsSentencesAndEmptyFields(string text, int caret, bool expected)
    {
        Assert.Equal(expected, GeometricSwipeEngine.ShouldAutoCapitalize(text, caret));
    }

    [Fact]
    public void ApplyCasingAndSentenceCasingWorkAcrossAllModes()
    {
        Assert.Equal("hello", GeometricSwipeEngine.ApplyCasing("hello", CaseMode.Lower));
        Assert.Equal("Hello", GeometricSwipeEngine.ApplyCasing("hello", CaseMode.CapitalizeFirst));
        Assert.Equal("HELLO", GeometricSwipeEngine.ApplyCasing("hello", CaseMode.AllCaps));

        Assert.Equal("hello. how are you? great!", GeometricSwipeEngine.ApplySentenceCasing("hello. how are you? great!", CaseMode.Lower));
        Assert.Equal("Hello. How are you? Great!", GeometricSwipeEngine.ApplySentenceCasing("hello. how are you? great!", CaseMode.CapitalizeFirst));
        Assert.Equal("HELLO. HOW ARE YOU? GREAT!", GeometricSwipeEngine.ApplySentenceCasing("hello. how are you? great!", CaseMode.AllCaps));
    }

    [Theory]
    [InlineData("He", CaseMode.Lower, CaseMode.CapitalizeFirst)]
    [InlineData("HE", CaseMode.Lower, CaseMode.AllCaps)]
    [InlineData("he", CaseMode.CapitalizeFirst, CaseMode.Lower)]
    [InlineData("", CaseMode.CapitalizeFirst, CaseMode.CapitalizeFirst)]
    [InlineData("he", CaseMode.AllCaps, CaseMode.AllCaps)]
    public void InferPrefixCaseModeRespectsTypedPrefixAndKeyboardMode(string prefix, CaseMode kbMode, CaseMode expected)
    {
        Assert.Equal(expected, GeometricSwipeEngine.InferPrefixCaseMode(prefix, kbMode));
    }

    [Fact]
    public void ResolveRuntimeBaseDirFindsRmlLibsForLinuxAndWindowsRids()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"prokb_rid_{Guid.NewGuid():N}");
        try
        {
            string rmlLibs = Path.Combine(tmp, "rml_libs");
            string linuxDir = Path.Combine(rmlLibs, "runtimes", "linux-x64");
            string winDir = Path.Combine(rmlLibs, "runtimes", "win-x64");
            Directory.CreateDirectory(linuxDir);
            Directory.CreateDirectory(winDir);
            File.WriteAllBytes(Path.Combine(linuxDir, "libwhisper.so"), Array.Empty<byte>());
            File.WriteAllBytes(Path.Combine(winDir, "whisper.dll"), Array.Empty<byte>());

            string[] candidates =
            {
                Path.Combine(tmp, "missing"),
                rmlLibs,
                tmp,
            };

            Assert.Equal(rmlLibs, OfflineWhisperStt.ResolveRuntimeBaseDir(candidates, "linux-x64", "libwhisper.so"));
            Assert.Equal(rmlLibs, OfflineWhisperStt.ResolveRuntimeBaseDir(candidates, "win-x64", "whisper.dll"));
            Assert.Null(OfflineWhisperStt.ResolveRuntimeBaseDir(candidates, "macos-arm64", "libwhisper.dylib"));
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true);
        }
    }

    [Fact]
    public void ResolveRmlRootHandlesEmptyLocationAndRmlModsParent()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "ResoniteBase");
        Assert.Equal(baseDir, ProKeyboardMod.ResolveRmlRoot(string.Empty, baseDir));
        Assert.Equal(baseDir, ProKeyboardMod.ResolveRmlRoot(null, baseDir));

        string modDll = Path.Combine(baseDir, "rml_mods", "ProKeyboardMod.dll");
        Assert.Equal(baseDir, ProKeyboardMod.ResolveRmlRoot(modDll, "/fallback"));
    }

    [Fact]
    public void ResolveNativeLibDirFindsDirectAndNativeSubfolderForLinux()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"prokb_nat_{Guid.NewGuid():N}");
        try
        {
            string direct = Path.Combine(tmp, "a", "runtimes", "linux-x64");
            string nested = Path.Combine(tmp, "b", "runtimes", "linux-x64", "native");
            Directory.CreateDirectory(direct);
            Directory.CreateDirectory(nested);
            File.WriteAllBytes(Path.Combine(direct, "libwhisper.so"), Array.Empty<byte>());
            File.WriteAllBytes(Path.Combine(nested, "libwhisper.so"), Array.Empty<byte>());

            Assert.Equal(direct, OfflineWhisperStt.ResolveNativeLibDir(new[] { Path.Combine(tmp, "a") }, "linux-x64", "libwhisper.so"));
            Assert.Equal(nested, OfflineWhisperStt.ResolveNativeLibDir(new[] { Path.Combine(tmp, "b") }, "linux-x64", "libwhisper.so"));
            Assert.Equal(new[] { "libggml-base-whisper.so", "libggml-cpu-whisper.so", "libggml-whisper.so", "libwhisper.so" },
                OfflineWhisperStt.GetUnixPreloadOrder(isMacOs: false));
        }
        finally
        {
            if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true);
        }
    }
}
