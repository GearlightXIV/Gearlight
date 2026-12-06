# Changelog

## 0.1.56

- Try On: exiting Try On now holds the frame briefly while restoring your pose and facial expression, eliminating the brief expression flash on the standing pose.

## 0.1.55

- Emotes: fixed non-Portrait one-shot emotes (such as *Blown Away*) that previously got cancelled by the stage portrait pose and twitched instead of playing, and prevented the emote enforcer from overriding active Portrait emotes.

## 0.1.54

- Favorites: right-click poses, emotes, or Try On wardrobe items to star them, and filter by favorites with one click.
- Studio Presets: new **Presets** tab in Lighting & Camera to save and apply background + lighting + camera combinations across any job without changing your pose.
- Shareable Look codes (`GL1:...`): copy a compact look code from Try On or Examine to share on Discord, and import codes from your clipboard straight into Try On.
- Market Board prices (Universalis): shows the lowest Data Center price and world on missing dyes (with estimated total) and tradable items in Try On and Examine. Can be toggled in Settings.
- Item actions: added **Link in chat** plus Garland Tools / Teamcraft links to equipped gear and Examine right-click menus.
- Polish: QuickPose popup auto-sizes so tabs never clip in any language, and closing the window after a single-slot "Try On on stage" cleanly restores your real appearance without flashing the tried-on piece on reopen.

## 0.1.53

- Stability: switching jobs from Gearlight now runs on the framework tick instead of during UI rendering, preventing intermittent crashes when changing gearsets.
- Emotes & poses: switching rapidly between emotes or poses no longer briefly flashes a weapon-draw animation on non-weapon emotes.
- Examine & Showcase: custom Showcase lighting no longer bleeds onto subsequent Examine targets, and uses the struct's typed `CameraManager` field directly.
- Dye preview & batch apply: pending dyes now clear cleanly when closing the window, entering Examine/Try On, or switching jobs; shared Spectrum dye stock is no longer double-counted across colours; the top pending-dye bar stays visible while right-hand drawers are open and stays out of clean window photos.
- See-through under game menus: ESC and gamepad inputs yield cleanly while see-through is active, open Gearlight popups close automatically, and window names are localized.
- Glamourer & Profile: live Facewear (Glasses) changes in Glamourer now mirror on stage; visor state is preserved when Gearlight's override is off; Search Info handles Unicode characters and control bytes safely; photos taken within the same second no longer overwrite each other.
- Guided tour: interactive steps now allow clicking context menus, and the "What's new" tour shows only steps added since the last seen version.

## 0.1.52

- Window border: one smooth gold line with clean rounded corners. The corners no longer look jagged, and the thin dark sliver that peeked out past the gold curve is gone.

## 0.1.51

- Smoother glows: the BETTER GEAR banner, pieces ready for materia extraction, the attention halo on buttons and the Jobs list now use a continuous gradient instead of stacked layers, so no more visible rings or flicker. The materia-ready glow is also brighter.

## 0.1.50

- Guided tour: if you already saw it, a short "What's new" version shows once (Dye, Showcase, see-through under game menus). The full tour (Settings → replay) now also covers materia extraction, melding and Repair.
- Showcase lighting on the Examine view now checks itself after game patches and switches off safely if the game changed.

## 0.1.48

- Dye: right-click a piece → "Dye". Hover a colour to preview it; click to paint the piece. The colour stays after the palette closes, so you can paint several pieces, then Apply or Undo each one, or use the bar at the top to Apply all / Undo all. Applying opens the game's own dye window on each piece in turn, where you confirm the colour.
- Dye palette: bigger swatches, and a gold corner marks the dyes you have (Standard / Wide Spectrum dyes and the older one-colour dyes are both counted). Apply is disabled when a dye is missing, and the missing colours are outlined in red.
- The HP/MP bars step aside while an action bar (like the dye one) is shown at the top.
- See-through under game menus: the note now shows readable window names (e.g. "Inventory").

## 0.1.47

- A playing pose no longer restarts when the stage reloads for a gear change (equipping a piece, Recommended Gear, Glamourer or Penumbra changes): it carries on from the frame that was shown.

## 0.1.46

- Glamourer: items and dyes you change by hand in Glamourer now show on your character in Gearlight (worn look only; other gearsets and Glamour Plates keep their own gear). A design's "hat invisible" / visor is followed too, unless you set the headgear toggle in Gearlight.
- The headgear toggle beside HEAD now shows the real state and your choice wins over Glamourer and the gearset.
- Game menus: when a game window (Character, Inventory...) opens under Gearlight, Gearlight turns see-through and lets your clicks reach the game until it closes. Can be turned off in Settings.
- Showcase: the shared lighting now shows on the Examine view, and custom lighting is shared too.

## 0.1.45

- Dye preview: the dye palette now opens in a popup beside the gear slot (like Try On) instead of covering the character.
- Repair: the character on the stage plays the repair animation along with your character, and the "repaired" message waits for the animation to finish.
- New look for the bottom messages (meld, repair, extract...): a glass panel with a gold edge that rises in and fades out.
- Jobs: removed the coloured bars on the left of the job rows.
- Profile: your status (Mentor / PvE / Trade / PvP Mentor, New Adventurer, Returner, Trial) shows as a badge in its colour on the World row.
- Profile: new Search Info card under Commendations — shows your search comment and lets you edit it (multi-line, 60 characters); it is saved with the game's own /searchcomment command. Line breaks are experimental.
- Jobs: the job emblems are now centred on their visible part (crafter crystals no longer sit lower than the others).

## 0.1.44

- Repair: new REPAIR entry in the left menu that opens the Repair drawer (it replaces the hammer button beside the HANDS slot from 0.1.43).
- Repair: the "Repair all" button is now a compact centred button in the drawers' style instead of a full-width bar; it turns gold when you can repair the gear yourself.

## 0.1.43

- Quick repair: a hammer button beside the HANDS slot repairs all your worn gear at once when you have the crafter level and Dark Matter (like the game's Repair All). It glows when a piece is at 20% or less, and opens the Repair drawer when you can't repair yourself (right-click always opens it). Its tooltip updates live while the repair happens.
- The small buttons beside the gear slots (weapon, headgear, visor, facewear, recommended gear, save gearset, repair) are now vertically centred on the slot names.

## 0.1.42

- Photo: the PHOTO button now saves the whole window with just the scene, the character and the name / title / FC / job / item level (no buttons, menus or drawers). Optional: include the gear slots. The old character-only high-resolution photo is still available in Settings.
- Photo: choose the folder where photos are saved, open it from Settings, or go back to the default (Pictures/Gearlight).
- Animations: drawers slide in, gear slots appear one after another on a job or gearset switch, buttons and tabs glow smoothly on hover and selection, the EXP bar fills up, the item level counts up after equipping a better piece, and the "Better gear" banner rises in with a light sweep. Settings → "Reduce animations" turns them off.
- Try On: no more one-frame flash of the job's pose before the standing pose.
- Tabs in the background, lighting, quick pose and duty galleries, plus the dye channel and gaze mode choices, now use the same gold tab style as the Profile drawer; the two rows of background tabs line up.

## 0.1.41

- Examine: players whose race or body is changed by a sync plugin (Glamourer via Lightless, Mare...) now load their synced race/skeleton natively before the Examine model is created, so their body, hair, face and synced mods appear properly without disappearing.
- Examine: players without a Showcase now use the current zone's region backdrop with no particles instead of borrowing the viewer's own background and particles.

## 0.1.40

- Examine: fixed players with a race changed by a sync plugin vanishing from the Examine view (0.1.39); their body is now reloaded through the Examine's own loading.

## 0.1.39

- Examine: players whose race or body is changed by a sync plugin (Lightless, Mare...) now get their model rebuilt with that body, instead of keeping the server's one.

## 0.1.38

- Try On: the character's face is neutral while trying clothes on (the job's expression no longer carries over, e.g. after Copy glamour from Examine); the job's expression comes back when leaving Try On.
- Examine: when a sync plugin (Lightless, Mare...) changes a player's race or body, the Examine now loads their real body from the world, so their hair, face and modded pieces show correctly (fixes stretched nails / missing hair mods).
- Showcase: emote effects (e.g. All Saints' Charm's star) no longer freeze on screen when someone examines you; the emote's hand prop still shows.

## 0.1.36

- Emotes:
  - Fixed emotes with duplicate targeted/untargeted rows (such as **All Saints' Charm** and **Dote**) so they resolve to their native portrait pose instead of cutting off and restarting mid-animation.
  - Fixed persistent emotes (such as **Ranger Poses**, dances, `/sit`, `/read`) getting stuck in `EmoteLoop` when switching to another pose or emote.
  - Fixed switching from banner emotes with props (such as **Drink Tea**) or animated poses (such as **Happy**) into non-banner emotes (such as **Blow Bubbles**) by resetting to neutral Standing 1 first and tracking all timeline slots (`0..13`).

## 0.1.35

- Showcase (Examine):
  - Switched Showcase framing in Examine to match the owner's perspective camera (FoV, distance, pitch and zoom), so proportions, hats/crowns and held weapons match what the owner sees while restoring Examine's native camera when closing.
  - Mirrored Gaze (head and eyes) directly onto the examined skeleton, matching whether the pose turns only the eyes or both head and eyes.
  - Mirrored synced Customize+ bone scales from the nearby world player onto the Examine actor.
- Try On:
  - Entering Try On (including via "Copy glamour" from Examine) now resets Gaze to neutral while standing straight, and restores your saved Gaze on exit.
  - Fixed an issue where using "Copy glamour" from Examine and then switching to another menu could reset your job's saved paused pose or emote frame.

## 0.1.34

- Backgrounds:
  - New **Duties** tab in the background gallery with over 500 dungeon, trial, raid, ultimate, deep dungeon and PvP artworks from the game, with search and category filters.
  - New **Vistas** tab with 340 Sightseeing Log landscapes from across the game (search by vista or zone name).
  - Horizontal pan slider now works on Duties and Vistas as well as Regions, and both sync with Showcase.
- Updated plugin icon.

## 0.1.33

- Try On:
  - Leaving Try On now restores your saved pose, battle stance, emote, paused frame and camera immediately with no lag — and hand props on paused emotes (such as Drink Tea's cup) stay visible without having to hit Play.
  - "Copy glamour" from Examine now opens directly in Standing 1 with no brief job-emote flash, and exiting Try On (including via JOBS) reliably removes every copied piece even when some original slots are hidden or modded.
- Examine:
  - Fixed an issue where examining an unsynced player could cause their character to briefly vanish and reload while orbiting the camera.
  - Improved full-body framing for shorter races (Lalafell, female Au Ra) in both Examine and Try On so feet no longer sit right against the bottom bar while keeping taller races well-centered.
- Showcase & reliability:
  - Migrated the Showcase backend to Cloudflare D1 with stricter payload validation and rate limiting, and fixed stale request races when switching examined players quickly.
  - Added a BiS toggle in Settings for external BiS data (The Balance / XivGear / Etro), plus stability and memory-safety improvements across D3D11 textures, offscreen backgrounds, thread-safe caches, font/icon lifecycles, and CI release checks.

## 0.1.32

- Scene lock: a padlock left of the bottom bar keeps a composition you like from being changed by accident — camera, pose / emote, pause, expression and gaze are locked (the photo still works). Remembered per job.
- Try On:
  - Opens in a plain standing pose, animated, framed full-body and straight on; your job's own pose, camera and paused frame come back when you leave (also if the plugin is reloaded meanwhile). Emote hand props (e.g. Drink Tea's cup) no longer go missing afterwards.
  - Weapon try-ons keep the standing pose instead of jumping back to your saved one.
  - New hanger button beside BODY: with the Glamour Plate editor open at a Glamour Dresser, it puts the tried-on pieces you own (Dresser or Armoire) onto the plate — you check it and click Save in the game.
  - New sparkle button: wears the tried-on look on your character through Glamourer (visual only, anywhere).
  - The dye palette opens beside the slot, away from the character, and hovering a dye previews it on the piece.
- Hiding the weapon no longer plays the weapon-draw movement first.
- A Glamourer design shared by several jobs no longer puts another job's weapon on the stage (e.g. a Pictomancer brush on a Summoner).
- Showcase: paused scenes show their exact frame, and the job you're on shares exactly the background on screen.
- Sharper text on large windows (left menu and character name).
- BiS slot names follow the plugin's language.
- Removed the "Examined" menu entry.

## 0.1.31

- Showcase (beta) sync fixes:
  - Camera framing (angle, zoom, pan and presets), non-portrait body emotes (e.g. dances), facial emotes, gaze direction, headgear/visor overrides, lighting preset, and background brightness/blur are now saved and applied when others examine you.
  - Fixed shared region backgrounds showing the viewer's current zone instead of the owner's chosen backdrop, and fixed showcase poses/expressions being reset right after Examine settled.
  - Facial expressions now mirror face bone translations accurately, and closing Examine or returning from Try On cleans up and re-applies showcases reliably.
  - Added "Update showcase now" and "Preview how others see me" buttons in Studio 3D → Settings → Showcase so you can publish changes immediately and preview your live server showcase on your own character.

## 0.1.30

- Showcase (beta, off by default): share your stage scene with other Gearlight users who examine you, and see theirs. For each job it keeps your pose or emote, expression, paused frame, weapon, game background and particles; the examined player keeps their own mods while posing. Turn it on in Studio 3D → Settings → Showcase. Your own background images and .pose files are not shared (yet). Sharing uses the project's own server: only a code made from your character's name and world is sent, never the name, and "Delete my showcase from the server" removes it at once.

## 0.1.29

- Controller support (experimental, on by default, can be turned off in Studio 3D → Settings): Select + R1 opens and closes Gearlight. The left stick moves a pointer and the D-pad jumps between buttons; A clicks, X opens a piece's menu, B goes back, Start closes. The right stick rotates the camera (or scrolls lists), L2/R2 zoom, R3 resets the camera, Y pauses and L1/R1 switch jobs. So the game doesn't react at the same time, allow plugin gamepad input in Dalamud's settings.
- The "Replay the Gearlight tour" button in Settings now has the right size.

## 0.1.28

- New guided tour: a short step-by-step walk through the window that highlights each part (stage, gear slots, menu, HUD, bottom bar, galleries, Try On / Examine). It shows once for everyone, and can be replayed from Studio 3D → Settings.
- Particles: pick from stardust, snow, embers, petals, fireflies, rain, aether crystals or autumn leaves (or none) in the background gallery's new Particles tab, with an amount slider. Each job remembers its choice.
- Smoother backgrounds: no more colour bands, blotches or square patches on dark or plain backgrounds and around the window edges.
- Stage changes: no more "Loading 3D model" text. Reloads of the same job (gearset, plate, Glamourer/Penumbra changes, Try On weapons) keep the previous picture until the new one is ready and cross-fade; switching jobs changes the gear and background together and the character fades in when loaded. Several double reloads on job changes are gone.
- Equip picker: hovering a piece shows what changes against the worn one (item level, each stat with materia, and the GCD when speed changes).
- Copy a glamour as text for Discord: from an Examine ("Copy list"), from Try On's Looks menu, or from any saved look.
- Examined players of the session are listed under a new "EXAMINED" menu entry and can be reopened after they leave.
- Try On: pieces with no source in the game data have "Find where to get it (online)" in their right-click menu; the item tooltips only state what is known.
- Jobs list: a styled Equip button in the job's colour; closing the list without equipping brings the stage back to your current job; the left menu scrolls while the list covers it.
- Facial expressions start neutral on every job (they used to carry over from the previous job, so they were reset once).
- Fixes: the Draw Weapon pose now draws and settles into the battle stance; one-shot emotes like Joy keep repeating; saving a gearset other than the first no longer reports a false error; the BETTER GEAR notice sits higher when there's no EXP bar.

## 0.1.27

- Examine: the player's search comment now sits under their name and job on the right, in a readable size, wrapped over up to three lines (the full text on hover); the gear slots move down to make room.
- Profile: the header card no longer has an empty band at the bottom.

## 0.1.26

- Cleanup: pieces you already have a copy of in the Glamour Dresser get a dresser badge, and the Armoire badge turns gold when a copy is already stored there, so you know discarding that one won't lose the look. (The game only knows the Dresser's contents after you open it once per session.)

## 0.1.25

- Supersampling: Hrothgar fur and skin no longer turn into big blocky pixels (a few reduced-size stage buffers weren't scaled up with the rest).
- Examine: shorter characters are framed whole again instead of having their legs cut off at the bottom.

## 0.1.24

- Materia melding works again (it was opening the wrong game action) and follows the game's real steps, so success and failure are reported correctly. The meld list only shows materia useful for the selected piece ("Show all" lists every one), and the piece card shows its stats with what the melded materia add.
- While extracting, melding or retrieving materia, the character on the stage performs the same movement as your character (any pose prop is hidden meanwhile), and extraction shows a progress bar.
- Extraction no longer gets stuck on "Extracting…", works when another plugin (e.g. Automaton) confirms the game's dialog, no longer flashes the game's window at the end, and no longer pops an item tooltip up behind Gearlight.
- Cleanup: Discard now opens the game's own discard confirmation for Armoury pieces; layout and icon fixes.
- BiS for crafters and gatherers: the best gear for each slot from the game data, or your own Etro link. BiS also works on German and French clients now.
- Game Yes/No prompts show inside Gearlight in its own style; "Show" closes Gearlight so you can answer in the game, and it comes back afterwards.
- Examine: the Free Company's full name on hovering its tag, zoom out as well as in, weapon / headgear / visor toggles, and "Copy glamour" to try that look on your own character in Try On (or try single pieces), with a button back to the Examine.
- Weapon: hide / show the weapon separately from drawn / sheathed, remembered per job.
- Try On: pose, camera and light changes made there stay in Try On; leaving it brings back your job's look.
- Materia, extraction and repair use the plugin's icon buttons; several alignment fixes (Glamour Plate dye dots, Overmeld button, cards).

## 0.1.23

- New: Try On (left menu). The gear slots around your character turn blank: click one to browse every item of the game for that slot (search, filters for owned / dyeable / your job, sorting) and see it on your character just by hovering it; click to keep it. Right-click a slot to dye it or undo it. Save whole looks and put them back on later. Leaving Try On (Exit, ESC or closing the window) puts your real look back.
- Try On shows where each item comes from: crafted (class and level), vendors, exchange shops (tomestones, scrips, gems...), Grand Company, quests and achievements, plus whether you already own it. Optional "Find drops online" (off by default) asks Garland Tools for dungeon drops and Teamcraft's public data for Mog Station items; right-click any item to open it on Garland Tools or Teamcraft.
- New: Cleanup (left menu). Shows how full each Armoury Chest page is and lists the pieces no gearset uses: outdated, for jobs without a gearset, or better than what a gearset wears. Icons mark pieces that can go to the Armoire, have materia or are duplicates; Discard uses the game's own discard, with its confirmation.
- Jobs list: one row per job. Jobs with several gearsets (ultimate, daily...) show a count; right-click picks which one, and the choice is remembered.
- Auto turntable: adjustable speed and direction, pauses while you drag the camera, and returns to your angle when turned off.
- Hide button for the bottom pose bar, like the HP/MP one.
- The Classes panel blurs the stage behind it and hides the HUD, HP/MP and pose bars.
- Hovering the FC tag shows the Free Company's full name; any text cut with "…" shows in full when hovered.
- Visual polish: icon buttons share one style and are sharper, small icons are pixel-crisp, Gearlight's text uses the game's Axis font, HP/MP numbers match the item level row, job names are capitalised properly ("Dark Knight"), the gearset name isn't repeated when it's just the job's name, and the window scales down better when made small.

## 0.1.22

- Materia extraction no longer opens and closes the game's extraction window in a loop when it is slow to appear.
- Examine: smoother while examining (no small hitches from refreshing mod collections too often or from diagnostics).

## 0.1.21

- Examine: the examined model now loads with that player's mods from the start, custom skeletons included (e.g. IVCS hands no longer come out broken), instead of keeping the previously examined player's.
- Examine: the default framing is applied immediately, so the examined player never shows at your own character's camera angle.

## 0.1.20

- Examine: the examined player's synced mods now show completely: modded hairstyle, Glamourer outfit and weapon glamour included (taken from their character in the world when they're nearby).
- Examine: the character appears already in its final look, instead of changing size a moment after showing.
- Examine: the examined player always starts on the default framing, not on your own character's camera angle.

## 0.1.19

- Examine: the examined player's hair, face and outfit now match what their sync plugin shows in the world (modded hairstyles and Glamourer outfits), not only their file mods.
- Examine: rotating or panning the examined player no longer moves your own character's camera.
- Examine: item levels are coloured by BiS like on your own gear (green = full BiS, blue = item only), against the BiS set picked for that job.
- Examine: ESC closes Gearlight, like the game's own window.
- The game's yes/no prompts (a gearset whose saved weapon is gone, "update the portrait?"...) open behind Gearlight: their question now shows on top of the stage, with buttons that answer it, or "Show" to answer in the game's window.
- Extract All no longer stops after the first piece, and never leaves the game's Character window greyed out.

## 0.1.18

- Examine: the examined player now shows with their own mods (synced collections such as Mare / Lightless), never yours; they stand still in a neutral pose, on Gearlight's background, and the mouse wheel zooms in for real.
- Changing your hair or face in Glamourer updates the stage within a second.
- ESC steps back one thing at a time (menus, CLASSES, the right panel, Jobs, Examine) and closes Gearlight last; it works even when the window isn't focused.
- A paused pose no longer plays for a moment when the stage loads (after a game restart or plugin update).
- No black frame or flicker when opening and closing Gearlight quickly.
- The game's Glamour Plate window no longer blinks when opening the Jobs tab.
- Stability: reloading or updating the plugin can no longer freeze the stage or fail to unload (which could crash the game).

## 0.1.17

- Fix: since 0.1.16 your character could show without the face/hair set by your Glamourer automation. Glamourer automation designs apply to your current character again.

## 0.1.16

- The stage reloads by itself when a mod in your Penumbra collection is turned on/off or your character is redrawn (a re-enabled hair mod used to stay missing until the next gear change).
- Your current character keeps its live Glamourer appearance (an automation design no longer brings back an older face or hair).
- GAZE: the left/right direction was mirrored in Camera and Manual modes; "Turn the head too" now actually turns the head.

## 0.1.15

- The GAZE panel opens above the bottom bar, inside the window; the direction pad only shows in Manual mode.

## 0.1.14

- New GAZE button on the bottom bar: choose where the character looks — the animation's own gaze, at the camera (follows when you orbit), or a manual direction you drag on a pad; the head can turn along. Saved per job.
- BiS pieces: the item level is green when item and melds match the BiS, blue when only the item matches (gold/amber read like a warning).
- The "Different background per job" option no longer pushes the background gallery into scrolling.

## 0.1.13

- Custom backgrounds: you can keep several images (adding one no longer replaces the last), each with its own remove button, available on every job.
- New option under the background gallery: "Different background per job" (turn it off to use one background everywhere).
- Switching job from Gearlight closes the open drawers.
- BiS pieces keep showing their item level, coloured gold (item and melds match the BiS) or amber (item matches, melds differ), instead of a check mark.
- The default open/close shortcut is now Shift+C (Alt+C is Discord's clip key). If you never turned the shortcut on, it moves to Shift+C; a shortcut you already use is kept.

## 0.1.12

- Portrait backdrops are now built by Gearlight from the portrait image, like the plate artworks: the character is no longer squashed and the backdrop fills the whole window (brightness, blur and framing apply too).

## 0.1.11

- Custom background images and Portrait backdrops no longer leave the stage stuck on "Loading 3D model..." in widescreen; custom images now fill the whole window like the game's paintings (very large images are scaled down to 4096 px).
- Equipping a gearset keeps that job's paused pose frame (the reloads while the game swaps pieces reset it to 0).
- New optional setting: short materia stat summary under each gear slot (e.g. CRT +108  DH +54). Off by default.

## 0.1.10

- "BETTER GEAR" banner: when the game's Recommended Gear would swap something in from your bags or Armoury Chest, a glowing yellow button shows up above the bottom bar; one click equips it. The tooltip lists the pieces.
- Pieces at 100% spiritbond glow on the stage (right-click → Extract Materia) instead of a HUD chip.
- Per-job scenes: a paused pose comes back on the exact frame and camera angle after switching jobs (it used to restart at 0).
- Custom background images load reliably (they could get stuck on a gradient); BMP and WebP are accepted too. The custom image card has an ✕ to remove it (the file isn't deleted).

## 0.1.9

- Eye button next to the HP/MP bars to hide them, in the same style as the weapon/headgear buttons; while hidden it shows up when you hover where the bars were.
- CLASSES: jobs whose gearset is linked to a glamour plate show the plate number.
- Facewear: the "remove" button now sends the worn facewear's name again, and warns you if the game kept it on.

## 0.1.8

- New setting to hide the HP/MP (CP/GP) bars at the top of the stage.

## 0.1.7

- Facewear slot next to the head toggles: shows the facewear you're wearing and opens a picker with every facewear you've unlocked (equipped with the game's /facewear command, no game window).
- The stage now shows the facewear you're actually wearing, even if the gearset wasn't saved after changing it; a different facewear also lights up the save-gearset button.
- CLASSES: click a job to switch to it right there (right-click only previews its gearset); the current job is marked.
- CLASSES: tanks, healers and ranged on the first column, melee and casters on the second, and rows shrink on small windows so every job fits (Beastmaster no longer falls off the panel). Gear slots are hidden behind the panel.
- Left menu entries covered by the Jobs drawer are drawn blurred instead of cutting across its header.

## 0.1.6

- Swap gear from the stage: click a worn piece to list every piece for that slot in your inventory and Armoury Chest (item level difference, location, materia, BiS mark) and equip it.
- Gear slots show their materia as small diamonds and a durability bar on your equipped gear.
- New CLASSES screen: every job of the account at a glance, combat jobs on the left, crafters and gatherers on the right, with level and EXP.
- Status: derived values (crit chance and damage, direct hit, determination, GCD, tenacity, piety, mitigation), tier hints (points wasted / needed for the next tier) and a short description of every attribute.
- Playing a job without a gearset shows your current gear and a glowing button to create one; the save-gearset button now glows when a new piece is equipped.
- Playing a base class with its job's soul crystal stored shows a "BECOME <JOB>" button that equips it.

## 0.1.5

- Examine: the game's own window no longer flashes behind Gearlight.

## 0.1.4

- Japanese, German and French translations; the UI starts in your game client's language.
- The open/close shortcut is configurable (Ctrl, Shift or Alt + any letter, number or F-key); Alt+C by default.
- Studio 3D no longer repeats the pose, emote and expression lists of the bottom picker (only .pose files remain there).
- /armory still works but is no longer listed twice in the command help.

## 0.1.3

- The HP bar turns amber below 50% and red (pulsing) below 25%.

## 0.1.2

- Live HP and MP (CP for crafters, GP for gatherers) bars at the top of the stage while viewing your equipped gearset.
- New plugin icon.

## 0.1.1

- Licensed under the GNU AGPL v3.0.
- Custom BiS links: HTTPS only, responses capped at 5 MB; XivGear paths are filtered.
- Opening the .pose folder handles paths with spaces.

## 0.1.0

- First public version: 3D stage with poses, emotes, expressions and custom .pose files; gearsets and jobs;
  Glamour Plates; BiS with stat comparison and item locations; dye preview; try-on; photo; saved scenes and undo;
  Gearlight Inspect; materia, extraction and repair; profile and reputation; native supersampling.
