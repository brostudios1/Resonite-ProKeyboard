# Changelog

## `v0.1.0-beta.2` (2026-12-12) — Linux RML & Whisper Native Loading Fixes

### Fixed
- **Linux RML Empty `Assembly.Location` Crash ([ProKeyboardMod.cs](ProKeyboardMod/ProKeyboardMod.cs)):** Added `ResolveRmlRoot()` and `SafeGetAssemblyLocation()` so when ResoniteModLoader loads mod assemblies from bytes on Linux (`Assembly.Location` is `""`), `Directory.GetParent("")` no longer throws `ArgumentException` during `OnEngineInit()` / `GetModelsDir()`.
- **Linux/macOS Whisper Native `.so`/`.dylib` Dependency Loading ([OfflineWhisperStt.cs](ProKeyboardMod/OfflineWhisperStt.cs)):**
  - Added `ResolveNativeLibDir()` checking `runtimes/<rid>/`, `runtimes/<rid>/native/`, and root folders.
  - Added `PreloadUnixNativeDependencies()` to preload `libggml-base-whisper` → `libggml-cpu-whisper` → `libggml-whisper` → `libwhisper` in dependency order via `NativeLibrary.TryLoad` before initializing `WhisperFactory`.
  - Registered a one-time `NativeLibrary.SetDllImportResolver` fallback on `WhisperFactory`'s assembly.
- **Cross-Platform `.csproj` HintPaths ([ProKeyboardMod.csproj](ProKeyboardMod/ProKeyboardMod.csproj)):** Normalized `<Reference>` `HintPath` separators to POSIX `/` for Linux `dotnet build`.

### Tests
- **Linux Path & Native Probing Unit Tests ([EngineTests.cs](ProKeyboardMod.Tests/EngineTests.cs)):** Added `ResolveRmlRootHandlesEmptyLocationAndRmlModsParent` and `ResolveNativeLibDirFindsDirectAndNativeSubfolderForLinux`.

> **Verified:** Built with `.NET 11.0.101` (`0` warnings, `0` errors), all `45/45` unit tests passing (`dotnet test -c Release`), and updated `dist/rml_mods/ProKeyboardMod.dll` bundled.

---

## `v0.1.0-beta.1`
- Initial beta release with `ProKeyboard.resonitepackage`, 20k geometric swipe decoder, Shift/Caps Lock/Auto-Capitalize, personal dictionary, and offline `Whisper.net` voice-to-text.
