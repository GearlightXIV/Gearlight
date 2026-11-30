# Gearlight

<img src="images/icon.png" width="96" align="right" alt="Gearlight icon">

A cinematic 3D character and armory viewer for **FINAL FANTASY XIV** (Dalamud plugin).
Pose, light and photograph your character, preview gearsets, glamours and dyes, and track your BiS, all on a
full-screen stage inspired by modern RPG showcases.

> Screenshots: _add a few here (stage, Jobs drawer, BiS, photo output)._

## Installing

1. In game, open `/xlsettings` → **Experimental** → **Custom Plugin Repositories**.
2. Add `https://raw.githubusercontent.com/GearlightXIV/Gearlight/main/repo.json`, tick **Enabled** and save.
3. Open `/xlplugins`, search for **Gearlight** and install.

## Features

- **3D stage**: your character in a portrait pose, emote or custom `.pose`, with drag-to-orbit camera, lighting
  presets, region artwork backdrops and native supersampling (no jagged edges).
- **Gearsets & jobs**: preview any gearset in 3D, equip it, and save changes when your gear differs from the saved set.
  Linked Glamour Plates show automatically.
- **Glamour Plates**: browse all plates and preview them on your character.
- **Photo**: one click saves a high-resolution PNG of the character without the UI (`Pictures/Gearlight`).
- **Saved scenes & undo**: save pose, paused frame, expression, camera, light and background per job; Ctrl+Z undoes
  stage changes.
- **Dyes**: preview any dye on a piece live on the stage; "Dye for real" opens the game's own dye window on that piece.
- **Try on stage**: put BiS items (or the real item under a glamour) on your character.
- **BiS**: The Balance / XivGear / Etro sets, base-stat comparison with what you wear and where you already own each
  piece (inventory, Armoury Chest, saddlebag, retainer, Glamour Dresser, Armoire).
- **Materia, extraction, repair**, gear-care warnings on the HUD, profile, titles and allied society reputation.

## Commands

| Command | |
| :--- | :--- |
| `/gearlight` (or `/armory`) | Open / close |
| `/gearlight <job>` | Open on a job or gearset, e.g. `/gearlight war` |

Optional **Ctrl+C** shortcut: Studio 3D → Settings.

## Compatibility

Works alongside **Penumbra** (mods show on the stage), **Glamourer** (automation designs), **Customize+** and
**Honorific**. Nothing in your mods, designs or profiles is changed.

Native supersampling relies on game internals; after a game patch it switches itself off (the stage keeps working)
until the plugin is updated.

## Notes

- Actions that touch the game (equip, apply plates, extract materia, repair, open the dye window) only happen when
  you click them. Dyeing itself is always confirmed in the game's own window.
- Supersampling uses about 160 / 290 / 650 MB of VRAM at 1.5× / 2× / 3× while the window is open.

## Translations

The UI ships in English and Brazilian Portuguese. Drop a `Localization/<code>.json` (see `Localization/README.md`)
to add a language.

## Building

```powershell
dotnet build Gearlight.csproj -c Release
```

Requires the Dalamud dev environment (`%APPDATA%\XIVLauncher\addon\Hooks\dev`). Output: `bin\Release\Gearlight.dll`.
