# Resonite ProKeyboard (Beta `v0.1.0-beta.1`)

A modern VR keyboard for Resonite that makes typing fast and effortless. Swipe to type with smart suggestions that learn your words, speak using offline voice-to-text, and edit any message with a live preview bar. Works on Windows, Linux, and macOS, and can even be shared in-world without the mod.

> **Status:** Public Beta (`v0.1.0-beta.1`). Both the drag-and-drop in-world item and the companion ResoniteModLoader (`RML`) mod are included in this repository.

---

## Option 1 — Quick Start: Add the Keyboard In-World (Drag & Drop)

No mod required to spawn, type, or share with friends:

1. Download [`item/ProKeyboard.resonitepackage`](item/ProKeyboard.resonitepackage) (or grab the release bundle from the **Releases** page).
2. Drag and drop `ProKeyboard.resonitepackage` directly onto your running **Resonite** window.
3. Grab the spawned **ProKeyboard** in-world, open **Dash -> Inventory**, and press **+** to save it.
4. Click your saved `ProKeyboard` once and press the **Heart / Favorite (Set Keyboard)** button to make it your default VR keyboard whenever you click a text field.

*(On unmodded clients, ProKeyboard runs with a compact built-in dictionary and full Resonite `TextEditor` editing support. Install the optional mod below to unlock the 19k+ swipe decoder, live bidirectional text editing, personal learning, and offline Whisper voice-to-text.)*

---

## Option 2 — Full Features: Install the Optional RML Mod (`ProKeyboardMod`)

Requires **[ResoniteModLoader](https://github.com/resonite-modding-group/ResoniteModLoader) `5.0.5+`** (needed for Resonite's .NET 11 runtime) and its paired `0Harmony.dll`.

1. Copy the contents of [`dist/`](dist/) directly into your Resonite installation folder (next to `Resonite.exe`, e.g. `.../SteamLibrary/steamapps/common/Resonite/`):
   - `rml_mods/ProKeyboardMod.dll`
   - `rml_libs/Whisper.net.dll`
   - `rml_libs/Microsoft.Extensions.AI.Abstractions.dll`
   - `rml_libs/runtimes/` (`win-x64`, `linux-x64`, `linux-arm64`, `macos-arm64` native libraries)
2. Launch Resonite normally with RML enabled.
3. Spawn or pull out `ProKeyboard` — `ProKeyboardMod` automatically detects `DynamicVariableSpace("ProKeyboard")`, upgrades key bindings in place, and enables full features.

---

## What You Get

- **Glide / Swipe Typing (19k+ Dictionary):** Toggle `SWIPE`, hold and drag across letters with a glowing ribbon trail, and release to type into the focused field.
- **Smart Personal Learning:** Automatically learns custom words and common word pairs (`user_dict.json` under `rml_config/ProKeyboard/`).
- **Offline Voice-to-Text (`Whisper.net` / `whisper.cpp`):** Reads audio directly from Resonite's cross-platform `AudioInput` (zero external helper apps or WebSocket servers). On your first `VOICE` press, it downloads `ggml-tiny.en.bin` once into `rml_config/ProKeyboard/models/`.
- **Live Bidirectional Preview & Full Editing Parity:** Uses Resonite's native `VirtualKeyboard` `TargetText`, `TypeAppend("\b" / "\n")`, shift-symbols, arrows, numpad, and focus-safe buttons so backspacing, cursor movement, and chip replacements stay in sync with open chat or text fields.

---

## Building from Source

Requires the **.NET 11 SDK** and a local Resonite install (auto-detected on default Steam paths or via `RESONITE_DIR`):

```bash
export RESONITE_DIR="/path/to/Resonite"
dotnet test ProKeyboardMod.Tests/ProKeyboardMod.Tests.csproj -c Release
dotnet build ProKeyboardMod/ProKeyboardMod.csproj -c Release
```

---

## License & Open-Source Attributions

- **ProKeyboard / ProKeyboardMod:** Licensed under the [GNU General Public License v3.0](LICENSE) (`GPL-3.0`).
- **Word List:** Built on MIT-licensed `first20hours/google-10000-english` (`20k.txt`).
- **Voice-to-Text:** Powered by MIT-licensed [Whisper.net](https://github.com/sandrohanea/whisper.net) (`whisper.cpp`).
- **Patching / Mod Loader:** [Lib.Harmony](https://github.com/pardeike/Harmony) (MIT) and [ResoniteModLoader](https://github.com/resonite-modding-group/ResoniteModLoader) (LGPL-3.0).

---

## AI-Assisted Development Disclosure

Code, layout tooling, tests, and documentation in this repository were generated and iterated with the assistance of Google's **Gemini** AI model, with human direction, testing, and review in Resonite.

