using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Elements.Assets;
using FrooxEngine;
using Whisper.net;
using Whisper.net.Ggml;
using Whisper.net.LibraryLoader;

namespace ProKeyboardMod;

/// <summary>
/// Pure cross-platform audio resampling + Whisper.net offline STT fed from Resonite's AudioInput.
/// </summary>
public sealed class OfflineWhisperStt : IDisposable
{
    public const int TargetSampleRate = 16000;

    private readonly string _modelsDir;
    private readonly Action<string> _onStatus;
    private readonly Action<string> _onTranscript;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly object _audioLock = new();
    private readonly List<float> _utterance = new(TargetSampleRate * 10);
    private readonly float[] _scratchMono = new float[4096];

    private WhisperFactory? _factory;
    private WhisperProcessor? _processor;
    private string? _loadedModelKey;
    private AudioInput? _subscribedInput;
    private double _resamplePhase;
    private bool _speechStarted;
    private int _silenceSamples;
    private bool _isListening;
    private int _processingFlag;

    public bool IsListening => _isListening;

    public OfflineWhisperStt(string modelsDir, Action<string> onStatus, Action<string> onTranscript)
    {
        _modelsDir = modelsDir;
        _onStatus = onStatus;
        _onTranscript = onTranscript;
    }

    public static void ResampleMonoTo16k(
        ReadOnlySpan<float> monoInput,
        int inputSampleRate,
        List<float> dest16k,
        ref double phase)
    {
        if (monoInput.IsEmpty || inputSampleRate <= 0) return;
        if (inputSampleRate == TargetSampleRate)
        {
            for (int i = 0; i < monoInput.Length; i++)
                dest16k.Add(monoInput[i]);
            return;
        }

        double step = (double)inputSampleRate / TargetSampleRate;
        while (phase < monoInput.Length - 1)
        {
            int idx = (int)phase;
            float frac = (float)(phase - idx);
            float sample = monoInput[idx] * (1f - frac) + monoInput[idx + 1] * frac;
            dest16k.Add(sample);
            phase += step;
        }
        phase -= monoInput.Length;
        if (phase < 0.0) phase = 0.0;
    }

    public static GgmlType ResolveModelType(string modelKey) => modelKey?.Trim().ToLowerInvariant() switch
    {
        "base.en" => GgmlType.BaseEn,
        "small.en" => GgmlType.SmallEn,
        _ => GgmlType.TinyEn,
    };

    public static string ResolveModelFileName(string modelKey) => modelKey?.Trim().ToLowerInvariant() switch
    {
        "base.en" => "ggml-base.en.bin",
        "small.en" => "ggml-small.en.bin",
        _ => "ggml-tiny.en.bin",
    };

    public static string ResolveRuntimeRid()
    {
        string os = OperatingSystem.IsWindows() ? "win"
            : OperatingSystem.IsMacOS() ? "macos"
            : "linux";
        string arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.Arm => "arm",
            Architecture.X86 => "x86",
            _ => "x64",
        };
        return $"{os}-{arch}";
    }

    private static readonly object NativeSync = new();
    private static bool _resolverRegistered;
    private static string? _resolvedNativeDir;

    public static string? ResolveRuntimeBaseDir(IEnumerable<string> candidateRoots, string rid, string libFile)
    {
        foreach (string root in candidateRoots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            if (File.Exists(Path.Combine(root, "runtimes", rid, libFile))
                || File.Exists(Path.Combine(root, "runtimes", rid, "native", libFile))
                || File.Exists(Path.Combine(root, libFile)))
            {
                return root;
            }
        }
        return null;
    }

    public static string? ResolveNativeLibDir(IEnumerable<string> candidateRoots, string rid, string libFile)
    {
        foreach (string root in candidateRoots)
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            string[] candidates =
            {
                Path.Combine(root, "runtimes", rid, libFile),
                Path.Combine(root, "runtimes", rid, "native", libFile),
                Path.Combine(root, libFile),
            };
            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate))
                    return Path.GetDirectoryName(candidate);
            }
        }
        return null;
    }

    public static IReadOnlyList<string> GetUnixPreloadOrder(bool isMacOs) => isMacOs
        ? new[] { "libggml-base-whisper.dylib", "libggml-blas-whisper.dylib", "libggml-cpu-whisper.dylib", "libggml-metal-whisper.dylib", "libggml-whisper.dylib", "libwhisper.dylib" }
        : new[] { "libggml-base-whisper.so", "libggml-cpu-whisper.so", "libggml-whisper.so", "libwhisper.so" };

    public static void PreloadUnixNativeDependencies(string? nativeDir)
    {
        if (string.IsNullOrWhiteSpace(nativeDir) || !Directory.Exists(nativeDir)) return;
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;

        foreach (string file in GetUnixPreloadOrder(OperatingSystem.IsMacOS()))
        {
            string fullPath = Path.Combine(nativeDir, file);
            if (File.Exists(fullPath))
                NativeLibrary.TryLoad(fullPath, out _);
        }
    }

    public static void ConfigureNativeLibraryPath()
    {
        try
        {
            string rid = ResolveRuntimeRid();
            string libFile = OperatingSystem.IsWindows() ? "whisper.dll"
                : OperatingSystem.IsMacOS() ? "libwhisper.dylib"
                : "libwhisper.so";

            string? whisperLoc = ProKeyboardMod.SafeGetAssemblyLocation(typeof(WhisperFactory).Assembly);
            string? modLoc = ProKeyboardMod.SafeGetAssemblyLocation(typeof(OfflineWhisperStt).Assembly);
            string whisperAsmDir = !string.IsNullOrEmpty(whisperLoc) ? (Path.GetDirectoryName(whisperLoc) ?? string.Empty) : string.Empty;
            string modRoot = ProKeyboardMod.ResolveRmlRoot(modLoc, AppContext.BaseDirectory);

            string[] candidates =
            {
                whisperAsmDir,
                Path.Combine(modRoot, "rml_libs"),
                Path.Combine(AppContext.BaseDirectory, "rml_libs"),
                modRoot,
                AppContext.BaseDirectory,
            };

            string? baseDir = ResolveRuntimeBaseDir(candidates, rid, libFile);
            string? nativeDir = ResolveNativeLibDir(candidates, rid, libFile);

            if (!string.IsNullOrEmpty(baseDir) && string.IsNullOrEmpty(RuntimeOptions.LibraryPath))
            {
                // NativeLibraryLoader appends "<dir>/runtimes/<rid>/<lib>" to Path.GetDirectoryName(LibraryPath).
                RuntimeOptions.LibraryPath = Path.Combine(baseDir, "Whisper.net.dll");
            }

            if (!string.IsNullOrEmpty(nativeDir))
            {
                _resolvedNativeDir = nativeDir;
                PreloadUnixNativeDependencies(nativeDir);

                lock (NativeSync)
                {
                    if (!_resolverRegistered)
                    {
                        _resolverRegistered = true;
                        NativeLibrary.SetDllImportResolver(typeof(WhisperFactory).Assembly, (libraryName, _, _) =>
                        {
                            string? dir = _resolvedNativeDir;
                            if (string.IsNullOrEmpty(dir)) return IntPtr.Zero;

                            string ext = OperatingSystem.IsWindows() ? ".dll"
                                : OperatingSystem.IsMacOS() ? ".dylib"
                                : ".so";
                            string stem = libraryName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)
                                ? libraryName[..^ext.Length]
                                : libraryName;
                            string[] names = OperatingSystem.IsWindows()
                                ? new[] { stem + ext }
                                : new[] { stem + ext, stem.StartsWith("lib", StringComparison.Ordinal) ? stem + ext : "lib" + stem + ext };

                            foreach (string n in names)
                            {
                                string full = Path.Combine(dir, n);
                                if (File.Exists(full) && NativeLibrary.TryLoad(full, out IntPtr handle))
                                    return handle;
                            }
                            return IntPtr.Zero;
                        });
                    }
                }
            }
        }
        catch
        {
            // Fall back to default Whisper.net probing
        }
    }

    public async Task<bool> StartListeningAsync(AudioSystem? audioSystem, string modelKey = "tiny.en")
    {
        if (_isListening) return true;

        var input = audioSystem?.DefaultAudioInput;
        if (input == null)
        {
            _onStatus("Voice: No active microphone found in Resonite AudioSystem");
            return false;
        }

        if (!await EnsureModelLoadedAsync(modelKey).ConfigureAwait(false))
            return false;

        lock (_audioLock)
        {
            _utterance.Clear();
            _speechStarted = false;
            _silenceSamples = 0;
            _resamplePhase = 0.0;
        }

        _subscribedInput = input;
        input.NewRawSamples += OnRawSamples;
        _isListening = true;
        _onStatus($"Voice ON ({modelKey}) - Speak into mic...");
        return true;
    }

    public void StopListening()
    {
        if (!_isListening) return;
        _isListening = false;

        if (_subscribedInput != null)
        {
            _subscribedInput.NewRawSamples -= OnRawSamples;
            _subscribedInput = null;
        }

        float[]? pending = null;
        lock (_audioLock)
        {
            if (_speechStarted && _utterance.Count >= TargetSampleRate / 3)
                pending = _utterance.ToArray();
            _utterance.Clear();
            _speechStarted = false;
            _silenceSamples = 0;
        }
        if (pending != null)
            _ = TranscribeChunkAsync(pending);
    }

    private async Task<bool> EnsureModelLoadedAsync(string modelKey)
    {
        await _initLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_processor != null && string.Equals(_loadedModelKey, modelKey, StringComparison.OrdinalIgnoreCase))
                return true;

            Directory.CreateDirectory(_modelsDir);
            string fileName = ResolveModelFileName(modelKey);
            string modelPath = Path.Combine(_modelsDir, fileName);

            if (!File.Exists(modelPath) || new FileInfo(modelPath).Length < 1024 * 1024)
            {
                _onStatus($"Voice: Downloading offline Whisper model ({fileName})...");
                string tmp = modelPath + ".downloading";
                using System.IO.Stream remote = await WhisperGgmlDownloader.Default
                    .GetGgmlModelAsync(ResolveModelType(modelKey))
                    .ConfigureAwait(false);
                using (var fs = File.Create(tmp))
                    await remote.CopyToAsync(fs).ConfigureAwait(false);
                File.Move(tmp, modelPath, overwrite: true);
            }

            ConfigureNativeLibraryPath();
            _processor?.Dispose();
            _factory?.Dispose();
            _factory = WhisperFactory.FromPath(modelPath);
            _processor = _factory.CreateBuilder()
                .WithLanguage("en")
                .Build();
            _loadedModelKey = modelKey;
            return true;
        }
        catch (Exception ex)
        {
            _onStatus($"Voice model error: {ex.Message}");
            return false;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private void OnRawSamples(ReadOnlySpan<StereoSample> buffer)
    {
        if (!_isListening || buffer.IsEmpty) return;

        int sr = _subscribedInput?.SampleRate ?? 48000;
        if (sr <= 0) sr = 48000;

        float[] mono = buffer.Length <= 4096 ? _scratchMono[..buffer.Length] : new float[buffer.Length];
        float sumSq = 0f;
        for (int i = 0; i < buffer.Length; i++)
        {
            float m = 0.5f * (buffer[i].left + buffer[i].right);
            mono[i] = m;
            sumSq += m * m;
        }
        float rms = MathF.Sqrt(sumSq / buffer.Length);

        float[]? chunkToRun = null;
        lock (_audioLock)
        {
            if (rms >= 0.012f)
            {
                _speechStarted = true;
                _silenceSamples = 0;
            }
            else if (_speechStarted)
            {
                _silenceSamples += (int)(buffer.Length * ((double)TargetSampleRate / sr));
            }

            if (_speechStarted)
            {
                ResampleMonoTo16k(mono.AsSpan(0, buffer.Length), sr, _utterance, ref _resamplePhase);
                if (_silenceSamples >= (int)(TargetSampleRate * 0.70) || _utterance.Count >= TargetSampleRate * 10)
                {
                    if (_utterance.Count >= TargetSampleRate / 3)
                        chunkToRun = _utterance.ToArray();
                    _utterance.Clear();
                    _speechStarted = false;
                    _silenceSamples = 0;
                }
            }
        }

        if (chunkToRun != null && Interlocked.CompareExchange(ref _processingFlag, 1, 0) == 0)
        {
            _ = TranscribeChunkAsync(chunkToRun);
        }
    }

    private async Task TranscribeChunkAsync(float[] samples16k)
    {
        try
        {
            if (_processor == null) return;
            var parts = new List<string>();
            await foreach (var seg in _processor.ProcessAsync(samples16k).ConfigureAwait(false))
            {
                string t = CleanWhisperText(seg.Text);
                if (!string.IsNullOrEmpty(t))
                    parts.Add(t);
            }
            string finalText = string.Join(" ", parts).Trim();
            if (!string.IsNullOrEmpty(finalText))
                _onTranscript(finalText);
        }
        catch (Exception ex)
        {
            _onStatus($"Voice STT error: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _processingFlag, 0);
        }
    }

    public static string CleanWhisperText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string s = Regex.Replace(raw, @"\[[^\]]*\]|\([^\)]*\)", string.Empty);
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s;
    }

    public void Dispose()
    {
        StopListening();
        _processor?.Dispose();
        _factory?.Dispose();
        _initLock.Dispose();
    }
}
