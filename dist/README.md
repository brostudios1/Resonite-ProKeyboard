# ProKeyboard Bundle (`v0.1.0-beta.1`)

## Contents
- `rml_mods/ProKeyboardMod.dll` — Companion ResoniteModLoader mod (`.NET 11`, requires RML `5.0.5+` + `0Harmony 3.0.0+`).
- `rml_libs/` — Managed & cross-platform native `Whisper.net` runtime libraries (`linux-x64`, `linux-arm64`, `win-x64`, `macos-arm64`). `ProKeyboardMod` automatically selects the right native library for your OS.
- `../item/ProKeyboard.resonitepackage` — Drag-and-drop in-world Resonite item (works standalone or mod-enhanced).

## Install (Windows & Linux)
1. Install ResoniteModLoader `5.0.5+` (`Libraries/ResoniteModLoader.dll` + `rml_libs/0Harmony.dll`) and add `-LoadAssembly Libraries/ResoniteModLoader.dll` to Steam Launch Options.
2. Extract the release zip (`Resonite-ProKeyboard-v0.1.0-beta.1.zip`) directly into your Resonite installation folder (next to `Resonite.exe` / `Resonite`):
   - Linux: `unzip -o Resonite-ProKeyboard-v0.1.0-beta.1.zip -d ~/.local/share/Steam/steamapps/common/Resonite`
   - Windows: Extract directly into your Resonite folder and merge `rml_mods` and `rml_libs`.
3. Launch Resonite, drag `ProKeyboard.resonitepackage` onto the window, save it to your Inventory, and click **Favorite (Set Keyboard)**.
