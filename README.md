# <img src="images/icon.png" alt="Gearlight" width="44" align="absmiddle" /> Gearlight (FFXIV)

A cinematic 3D character, armory, glamour and examine viewer for **FINAL FANTASY XIV (FFXIV)** (Dalamud plugin).
Pose, light and photograph your character, preview gearsets, glamours and dyes, try on any item in the game, and track
your BiS — all on a full-screen 3D stage inspired by modern RPG showcases.

## Installing

1. In game, open `/xlsettings` → **Experimental** → **Custom Plugin Repositories**.
2. Add `https://raw.githubusercontent.com/GearlightXIV/Gearlight/main/repo.json`, tick **Enabled** and save.
3. Open `/xlplugins`, search for **Gearlight** and install.

## Features

- **3D stage & favorites**: your character in a portrait pose, emote or custom `.pose`, with drag-to-orbit camera,
  lighting presets, region / duty / Sightseeing Log backdrops and native supersampling (no jagged edges). Star your
  favorite poses, emotes and Try On items with a right-click and filter by favorites. Live HP/MP bars on top.
- **Studio presets & saved scenes**: save reusable background + lighting + camera presets (Lighting & Camera → Presets)
  to apply on any job in one click without changing your pose, or save full per-job scenes with pose, paused frame and
  expression. Lock a job's composition with the bottom-bar padlock and undo stage changes with Ctrl+Z.
- **Photo**: one click saves a high-resolution PNG of the character or full window (`Pictures/Gearlight`).
- **Gearsets & jobs**: preview any gearset in 3D, equip it, save it when your gear changes (the button glows), or
  create one for a job that has none. A stored soul crystal can be equipped in one click.
- **Swap gear from the stage**: click a worn piece to see every piece for that slot in your inventory and Armoury
  Chest, with the item level difference, materia and a BiS mark, and equip it.
- **Gear at a glance**: materia diamonds and a durability bar on every slot; repair warnings, pieces ready for
  materia extraction glow, and a "better gear" button when the game would equip something better you own.
- **Facewear**: see what you wear and pick any unlocked facewear from a slot next to the head.
- **Glamour Plates**: browse all plates and preview them on your character.
- **Dyes & batch preview**: preview dyes across multiple pieces live on the stage, see which dyes you already own
  (including Spectrum dyes), check Market Board prices for missing dyes, and apply or undo each piece or all at once.
- **Try On & shareable look codes**: the gear slots turn blank; click one to browse every item in the game for that
  slot, hover to preview, dye live, star favorites, and save whole looks. Share looks on Discord as a text list or a
  compact `GL1:...` code that others can import straight into Try On. Send tried-on pieces directly into an open
  Glamour Plate editor (at a Glamour Dresser) or apply them visually via Glamourer. Shows where each item comes from
  (craft, vendors, exchange shops, Grand Company, quests, achievements), whether you own it, and Market Board prices.
- **Item actions**: right-click any equipped, examined or Try On item to link it in chat, copy its name, search in
  game, or open it on Garland Tools / Teamcraft.
- **Cleanup**: how full each Armoury Chest page is, and the pieces no gearset uses (outdated, for jobs without a
  gearset, or better than a gearset), with Armoire / materia / duplicate marks and the game's own Discard.
- **CLASSES**: every job of the account on one screen, combat jobs and crafters/gatherers, with level and EXP; click a
  job to switch to it.
- **Status**: crit chance and damage, direct hit, determination, GCD, tenacity and mitigation, with tier hints
  (points wasted and needed for the next tier) and a short explanation of every attribute.
- **BiS**: The Balance / XivGear / Etro sets for combat jobs (toggleable in Settings) and local game-data best gear for
  crafters and gatherers (DoH/DoL), with base-stat comparison and where you already own each piece (inventory, Armoury
  Chest, saddlebag, retainer, Glamour Dresser, Armoire).
- **Examine in 3D**: examining someone opens them in Gearlight with their gear and their own mods (synced
  collections), never yours; zoom and rotate (can be turned off).
- **Showcase (beta, off by default)**: share your stage scene per job (pose or emote with hand props, expression,
  paused frame, gaze, camera, weapon, lighting, game background and particles) with other Gearlight users who examine
  you, preview how others see you, and see theirs — with their own mods. Turn it on in Studio 3D → Settings → Showcase.
- **Particles**: stardust, snow, embers, petals, fireflies, rain, aether crystals or autumn leaves over the stage.
- **Controller (experimental)**: Select + R1 opens Gearlight; the left stick moves a pointer, the right stick turns the
  camera.
- **Guided tour** on first use (replay it from Settings).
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
- Online requests: combat BiS sets come from The Balance / XivGear / Etro and can be turned off in Settings
  (crafter/gatherer BiS uses local game data only). Market Board prices come from Universalis (`universalis.app`, only
  your world name and the item's number are sent) and can be turned off in Settings. "Find where to get it (online)"
  (on request, or always if you turn it on) asks Garland Tools where an item drops (only the item's number is sent) and
  reads Teamcraft's public Mog Station list from GitHub.
- Showcase (only when you turn it on): sharing sends your per-job stage scene to the Gearlight server (a Cloudflare
  Worker + D1 database run by this project) under a SHA-256 code made from your character's name and world — the name
  itself is not sent. Your own background images and .pose files stay on your PC. Viewing sends that same kind of code
  for the player you examine. Scenes expire after 90 days without updates, and "Delete my showcase from the server" in
  Settings removes yours at once.

## Translations

The UI ships in English, Japanese, German, French and Brazilian Portuguese, and starts in your game client's
language. Corrections and new languages are welcome: see [Localization/README.md](Localization/README.md).

## License

Copyright (C) 2026 SyntheticG

Gearlight is free software under the [GNU Affero General Public License v3.0](LICENSE): you may use, study, modify
and share it, but any modified or redistributed version must keep this notice, credit the original and publish its
source code under the same license.
