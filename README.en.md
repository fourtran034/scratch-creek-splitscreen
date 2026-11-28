# Local Split-Screen Mod for Fears to Fathom: Scratch Creek

**Version 1.0.0**

Fears to Fathom: Scratch Creek (Steam app 4121170, by Rayll Studios) is designed as an **online-only**
two-player co-op game — each player normally needs their own PC and their own copy of the game.

This mod adds a **local split-screen mode**: both characters (Marcus and Tessa) can be played on a single
PC, one on a gamepad and one on keyboard + mouse. Each half has its own camera, HUD, prompts and
subtitles. Both players hear one shared audio mix.

This is a **fan-made, non-commercial modification**. It requires a legitimately purchased Steam copy of the
game and does not include, redistribute or modify any of the original game's files.

---

## What it does

- Adds a **"Split screen"** button to the game's own online menu, next to "Invite a friend" — it starts a
  local two-seat session on this PC instead of a network invite.
- Both seats get independent camera, HUD, subtitles, prompts, inventory/phone UI, and seat-aware controls
  for interacting, doors/locks, the peephole, books, and vehicles.
- In `Nearest` mode, supported 3D sounds are mixed from the perspective of the closer player. Audio output
  is shared.
- Development testing covered all seven chapters and the credits, using test-bench shortcuts in some
  sections. Both `1.0.0` plugins loaded through Steam after a clean install from the release ZIP.
- Optional quality-of-life features: a checkpoint in one late-game chase, skipping dialogue you already
  heard this attempt, and a gentle "unstuck" nudge if a
  seat gets pinned against geometry or an NPC.

## Requirements

- A **Steam** copy of *Fears to Fathom: Scratch Creek* (Unity 6000.0.78f1, Steam build 24065593 at the time
  this mod was built; see **Known limitations** for what happens if the game updates).
- **BepInEx 5.4.23.5 (x64)** is included in `SplitScreenMod-v1.0.0.zip`.
- A **gamepad** recognized by Windows as an Xbox-style (XInput) controller, for one of the two seats. The
  other seat uses keyboard + mouse. See **Known limitations** about controller testing coverage.
- Windows x64. One Steam copy of the game is enough to play on one PC.

## Installation

1. Close the game. In your Steam library, open the game's folder via **Manage → Browse local files**.
2. Extract the contents of `SplitScreenMod-v1.0.0.zip` directly into that folder. `winhttp.dll`,
   `doorstop_config.ini` and `BepInEx` should sit beside the game's `.exe`, without an extra
   `SplitScreenMod-v1.0.0` folder. If BepInEx 5.4.23.5 x64 is already installed, copy only the mod's
   folder under `BepInEx/plugins/` and its two files under `BepInEx/config/` to the matching folders.
3. Plug in your gamepad and launch the game through Steam.

## How to start split-screen

1. From the main menu, open the game's own online menu (**"Подключиться"** / **"Connect"**).
2. Click the mod's own **"Split screen"** button (**"На одном экране"** in Russian), shown right under
   "Invite a friend". Do not click the "Find a survivor" button next to it — that is the game's own public
   matchmaking search and has nothing to do with this mod.
3. Pick a chapter from the chapter list (this is also how you continue a previously unlocked chapter).
4. The keyboard player clicks their character with the mouse. The gamepad player chooses with the stick
   or D-pad and presses **A** to confirm. If the mouse player picks first, the other character is
   preselected for the gamepad.
5. Play. Progress and unlocked chapters save normally, the same as a regular playthrough.

## Controls

The shipped config assigns Marcus to the gamepad. Choosing characters in-game can change this assignment.

**Gamepad:**
| Action | Button |
|---|---|
| Interact | X (or RT) |
| Get up from a seat / jump | A |
| Crouch | B |
| Secondary interact (knock / peek) | LB |
| Drop item | RB |
| Focus | LT |
| Flashlight | Right stick click (RS) |
| Phone | Back |
| Start conversation | Right stick click (RS) when prompted |
| Door lock | D-pad Down |
| Run | Left stick click (L3) |
| Pause | Start |

**Keyboard + mouse:**
| Action | Key |
|---|---|
| Interact | E / Left mouse button |
| Secondary interact | Right mouse button |
| Flashlight | F |
| Phone | Tab |
| Start conversation | F when prompted |
| Drop item | G |
| Crouch | C |
| Run | Shift |
| Door lock | L |
| Pause | Esc |

> For context-sensitive actions, follow the prompts on your own half of the screen.

## Configuration

Edit `BepInEx/config/local.scratchcreek.campaigninput.cfg` (plain text, comments explain every option) and
relaunch the game. The main options you might want to change:

| Option | Default | What it does |
|---|---|---|
| `GamepadCharacter` | `Marcus` | Which character the gamepad plays (`Marcus` or `Tessa`); the other seat gets keyboard+mouse. |
| `ChaseCheckpoints` | `true` | In one late-game chase, retries resume from a checkpoint once it has been reached. |
| `SkipHeardDialogue` | `true` | Lets you hold the skip-dialogue button to fast-forward lines you already heard this attempt (after dying and retrying). New lines are never skipped this way. |
| `UnstuckHelp` | `true` | Gently frees a seat that's stuck against geometry/an NPC after ~1.5s of held real input with no movement. |
| `SplitAudioMode` | `Nearest` | Shared audio mix: `Nearest` mixes supported 3D sounds from the closer player's perspective; `Primary` uses the first player's perspective. |
| `StoryHostMarcus` | `true` | Keeps Marcus as the story host regardless of device assignment. Leave enabled for normal play. |
| `LocalCoopFromFriendButton` | `false` | If enabled, "Invite a friend" starts local split-screen instead of a Steam invite. The default uses a separate "Split screen" button. |

## Uninstalling

1. Close the game.
2. Remove `BepInEx/plugins/ScratchCreek.SplitScreen/` and the two `local.scratchcreek.*.cfg` files from `BepInEx/config/`.
3. If nothing else uses BepInEx, you can also remove `BepInEx/`, `winhttp.dll`, `doorstop_config.ini`
   and `.doorstop_version` from the game folder. Saves are stored separately.

## FAQ

**Does this need two Steam accounts or two copies of the game?** No — one Steam account, one purchased
copy, played by two people on one PC.

**What about normal online play?** With the shipped settings, "Invite a friend" remains a separate button.
Public matchmaking has not been verified on the release build.

**Does it work with two gamepads?** Not currently — the tested and supported setup is one gamepad +
keyboard/mouse. See Known limitations.

**Where is progress saved?** The mod uses the game's normal saves. Split-screen has no separate profile.

**The game updated and something looks wrong.** This mod is built against Steam build 24065593. See Known
limitations below for what to expect after a game update.

## Known limitations

See [`LIMITATIONS.md`](LIMITATIONS.md) for the full, detailed list. In short, generically (no story
details):

- Development testing used a virtual Xbox 360 controller on one PC. Physical controllers and other display
  configurations have not been independently verified. A standard XInput controller does not require ViGEmBus.
- A full playthrough without test-bench shortcuts has not been verified.
- The in-game phone's "no network" indicator is shared between both players' phones rather than being
  per-seat — this is a known, left-as-is limitation.
- The pause menu is shared and full-screen for both seats when either one opens it (by design decision,
  considered safe as-is).
- A couple of camera/audio moments are simply the stock game's own behavior and were intentionally left
  unchanged.
- Startup was verified on Steam build `24065593`. Compatibility and automatic disabling after a game
  update are not guaranteed.
