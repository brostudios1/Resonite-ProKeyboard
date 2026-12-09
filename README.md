# Resonite ProKeyboard (Beta `v0.1.0-beta.1`)

A modern VR keyboard for Resonite that makes typing fast and effortless. Swipe to type with smart suggestions that learn your words, speak using offline voice-to-text, and edit any message with a live preview bar. Works on Windows, Linux, and macOS, and can even be shared in-world without the mod.

> **Status:** Public Beta (`v0.1.0-beta.1`). Both the drag-and-drop in-world item and the companion ResoniteModLoader (`RML`) mod are included in the release bundle, packaged with standard POSIX forward-slash (`/`) paths so it extracts cleanly on Linux, macOS, and Windows.

---

## Step 1 — Add the Keyboard In-World (Drag & Drop)

Works standalone on Windows, Linux, and macOS (even for friends who don't install mods):

1. Download **`ProKeyboard.resonitepackage`** from the **[Releases](https://github.com/brostudios1/Resonite-ProKeyboard/releases)** page (or [`item/ProKeyboard.resonitepackage`](item/ProKeyboard.resonitepackage)).
2. Drag and drop `ProKeyboard.resonitepackage` directly onto your running **Resonite** window.
3. Grab the spawned **ProKeyboard** in-world, open **Dash -> Inventory**, and press **+** to save it.
4. Single-click your saved `ProKeyboard` and press the **Heart / Favorite (Set Keyboard)** button so Resonite spawns it automatically whenever you click a text field.

*(Without the mod, ProKeyboard uses a compact built-in dictionary and full Resonite `TextEditor` editing support. Follow Steps 2 & 3 below to unlock the 19k+ swipe decoder, sentence Auto-Capitalize, personal word learning, and offline Whisper voice-to-text.)*

---

## Step 2 — Install ResoniteModLoader (`5.0.5+`)

If you already use ResoniteModLoader `5.0.5` or newer on Resonite `.NET 11`, skip to Step 3.

1. Download **`ResoniteModLoader.dll`** and **`0Harmony.dll`** (`v3.0.0-rc.9`) from the official **[ResoniteModLoader 5.0.5+ Releases](https://github.com/resonite-modding-group/ResoniteModLoader/releases)**.
2. Open your Resonite folder (**Steam -> Right-click Resonite -> Manage -> Browse local files**):
   - Windows default: `C:\Program Files (x86)\Steam\steamapps\common\Resonite\`
   - Linux default: `~/.local/share/Steam/steamapps/common/Resonite/`
3. Place these two files:
   - `ResoniteModLoader.dll` -> `<Resonite>/Libraries/ResoniteModLoader.dll`
   - `0Harmony.dll` -> `<Resonite>/rml_libs/0Harmony.dll` (create `rml_libs` if needed; folder names are case-sensitive on Linux)
4. Set **Steam Launch Options** (**Right-click Resonite -> Properties -> General -> Launch Options**):
   - **Windows (or Linux with empty Launch Options):**
     ```text
     -LoadAssembly Libraries/ResoniteModLoader.dll
     ```
   - **Linux if you already have environment variables or `%command%`:**
     ```text
     YOUR_EXISTING_ENV_VARS %command% -LoadAssembly Libraries/ResoniteModLoader.dll
     ```

---

## Step 3 — Unzip the ProKeyboard Mod Bundle (Windows & Linux)

Yes — **you just extract the release zip directly into your Resonite folder**. It uses standard `/` paths and keeps the `rml_mods/` and `rml_libs/` folder structure intact, and `ProKeyboardMod` + `Whisper.net` automatically pick the right native library for your OS (`win-x64`, `linux-x64`, `linux-arm64`, or `macos-arm64`). You don't need to delete or sort the other OS folders.

### Windows
1. Download **`Resonite-ProKeyboard-v0.1.0-beta.1.zip`** from **[Releases](https://github.com/brostudios1/Resonite-ProKeyboard/releases)**.
2. Open your Resonite folder (`Steam -> Resonite -> Manage -> Browse local files`).
3. Extract the zip contents straight into that Resonite folder (merge `rml_mods` and `rml_libs` when asked — keep `0Harmony.dll` inside `rml_libs/`).

### Linux
1. Download **`Resonite-ProKeyboard-v0.1.0-beta.1.zip`** from **[Releases](https://github.com/brostudios1/Resonite-ProKeyboard/releases)**.
2. Unzip it straight into your Resonite directory (change the path if yours is on another drive):
   ```bash
   unzip -o ~/Downloads/Resonite-ProKeyboard-v0.1.0-beta.1.zip -d ~/.local/share/Steam/steamapps/common/Resonite
   ```
   *(Your folder will now have `rml_mods/ProKeyboardMod.dll` and `rml_libs/Whisper.net.dll`, `Microsoft.Extensions.AI.Abstractions.dll`, `0Harmony.dll`, and `runtimes/linux-x64/*.so` — plus `ProKeyboard.resonitepackage` right there ready to drag & drop onto Resonite.)*

### Verify It Loaded
After launching Resonite, check the top status bar on your spawned `ProKeyboard` — it will read `ProKeyboardMod Active`. On Linux you can also verify in your newest log:
```bash
grep -E "ResoniteModLoader|ProKeyboard" "$(ls -t ~/.local/share/Steam/steamapps/common/Resonite/Logs/*.log | head -n 1)"
```

*(Note: `Microsoft.Extensions.AI.Abstractions.dll` is an MIT-licensed .NET interface helper required by `Whisper.net`; it makes zero cloud/internet calls and everything stays 100% offline. On your first `VOICE` press, `ggml-tiny.en.bin` downloads once into `rml_config/ProKeyboard/models/`.)*

---

## What You Get

- **Glide / Swipe Typing (19k+ Dictionary):** Toggle `SWIPE`, hold and drag across letters with a glowing ribbon trail, and release to type straight into the focused field.
- **Smart Shift, Caps Lock & Auto-Capitalize:** One-shot Shift, double-tap Shift-Lock, Caps Lock, and automatic sentence capitalization across tap typing, autocomplete chips, swipe typing, and voice-to-text.
- **Personal Learning:** Automatically learns custom words and word pairs (`rml_config/ProKeyboard/user_dict.json`).
- **Offline Voice-to-Text (`Whisper.net` / `whisper.cpp`):** Reads audio directly from Resonite's cross-platform `AudioInput` (zero external helper apps or WebSocket servers).
- **Live Bidirectional Preview & Full Editing Parity:** Syncs directly with Resonite's `VirtualKeyboard` `TargetText`, `TypeAppend("\b" / "\n")`, shift-symbols, arrows, numpad, and focus-safe buttons.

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
- **Voice-to-Text:** Powered by MIT-licensed [Whisper.net](https://github.com/sandrohanea/whisper.net) (`whisper.cpp`) and `Microsoft.Extensions.AI.Abstractions` (MIT).
- **Patching / Mod Loader:** [Lib.Harmony](https://github.com/pardeike/Harmony) (MIT) and [ResoniteModLoader](https://github.com/resonite-modding-group/ResoniteModLoader) (LGPL-3.0).

---

## AI-Assisted Development Disclosure

Code, layout tooling, tests, and documentation in this repository were generated and iterated with the assistance of Google's **Gemini** AI model, with human direction, testing, and review in Resonite.
