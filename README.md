# Gearlight

A cinematic 3D character and armory viewer for **FINAL FANTASY XIV** (Dalamud plugin).
Pose, light and photograph your character, preview gearsets, glamours and dyes, and track your BiS, all on a
full-screen stage inspired by modern RPG showcases.

## Installing

1. In game, open `/xlsettings` → **Experimental** → **Custom Plugin Repositories**.
2. Add `https://raw.githubusercontent.com/GearlightXIV/Gearlight/main/repo.json`, tick **Enabled** and save.
3. Open `/xlplugins`, search for **Gearlight** and install.

## Features

- **3D stage**: your character in a portrait pose, emote or custom `.pose`, with drag-to-orbit camera, lighting
  presets, region artwork backdrops and native supersampling (no jagged edges). Live HP/MP bars on top.
- **Photo**: one click saves a high-resolution PNG of the character without the UI (`Pictures/Gearlight`).
- **Saved scenes & undo**: save pose, paused frame, expression, camera, light and background per job; Ctrl+Z undoes
  stage changes.
- **Gearsets & jobs**: preview any gearset in 3D, equip it, save it when your gear changes (the button glows), or
  create one for a job that has none. A stored soul crystal can be equipped in one click.
- **Swap gear from the stage**: click a worn piece to see every piece for that slot in your inventory and Armoury
  Chest, with the item level difference, materia and a BiS mark, and equip it.
- **Gear at a glance**: materia diamonds and a durability bar on every slot; repair warnings, pieces ready for
  materia extraction glow, and a "better gear" button when the game would equip something better you own.
- **Facewear**: see what you wear and pick any unlocked facewear from a slot next to the head.
- **Glamour Plates**: browse all plates and preview them on your character.
- **Dyes**: preview any dye on a piece live on the stage; "Dye for real" opens the game's own dye window on that piece.
- **Try On**: the gear slots turn blank; click one to browse every item of the game for that slot, see it on your
  character just by hovering, dye it, and save whole looks. Shows where each item comes from (craft, vendors,
  exchange shops, Grand Company, quests, achievements) and whether you already own it.
- **Cleanup**: how full each Armoury Chest page is, and the pieces no gearset uses (outdated, for jobs without a
  gearset, or better than a gearset), with Armoire / materia / duplicate marks and the game's own Discard.
- **CLASSES**: every job of the account on one screen, combat jobs and crafters/gatherers, with level and EXP; click a
  job to switch to it.
- **Status**: crit chance and damage, direct hit, determination, GCD, tenacity and mitigation, with tier hints
  (points wasted and needed for the next tier) and a short explanation of every attribute.
- **BiS**: The Balance / XivGear / Etro sets, base-stat comparison with what you wear and where you already own each
  piece (inventory, Armoury Chest, saddlebag, retainer, Glamour Dresser, Armoire).
- **Examine in 3D**: examining someone opens them in Gearlight with their gear and their own mods (synced
  collections), never yours; zoom and rotate (can be turned off).
- **Materia, extraction, repair**, profile, titles and allied society reputation.

## Commands

| Command | |
| :--- | :--- |
| `/gearlight` | Open / close |
| `/gearlight <job>` | Open on a job or gearset, e.g. `/gearlight war` |

Optional keyboard shortcut (Shift+C by default, any modifier + key): Studio 3D → Settings.

## Compatibility

Works alongside **Penumbra** (mods show on the stage), **Glamourer** (automation designs), **Customize+** and
**Honorific**. Nothing in your mods, designs or profiles is changed.

Native supersampling relies on game internals; after a game patch it switches itself off (the stage keeps working)
until the plugin is updated.

## Notes

- Actions that touch the game (equip, apply plates, extract materia, repair, open the dye window) only happen when
  you click them. Dyeing itself is always confirmed in the game's own window.
- Supersampling uses about 160 / 290 / 650 MB of VRAM at 1.5× / 2× / 3× while the window is open.
- Online requests: BiS sets come from The Balance / XivGear / Etro. Try On's "Find drops online" (off by default)
  asks Garland Tools where an item drops (only the item's number is sent) and reads Teamcraft's public Mog Station
  list from GitHub. Nothing about you or your character is sent.

## Translations

The UI ships in English, Japanese, German, French and Brazilian Portuguese, and starts in your game client's
language. Corrections and new languages are welcome: see `Localization/README.md`.

## License

Copyright (C) 2026 SyntheticG

Gearlight is free software under the [GNU Affero General Public License v3.0](LICENSE): you may use, study, modify
and share it, but any modified or redistributed version must keep this notice, credit the original and publish its
source code under the same license.
