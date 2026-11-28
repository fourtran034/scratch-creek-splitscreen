# Fears to Fathom: Scratch Creek — Local Split-Screen Co-op

![Local split-screen co-op in Scratch Creek: two players, one PC](media/cover.jpg)

A free fan mod that lets two people play Marcus and Tessa on one PC. One player uses an Xbox-compatible gamepad; the other uses a keyboard and mouse. Both get their own camera, HUD, interaction prompts, subtitles, and phone and inventory UI. Audio is shared.

**[Download on Nexus Mods](https://www.nexusmods.com/fearstofathomscratchcreek/mods/17)** · **[Download ZIP on GitHub](https://github.com/fourtran034/scratch-creek-splitscreen/releases/latest/download/SplitScreenMod-v1.0.0.zip)** · **[Release notes](https://github.com/fourtran034/scratch-creek-splitscreen/releases/latest)** · **[Установка и управление на русском](README.ru.md)**

## Quick start

1. Use the Steam version on Windows x64. Connect one XInput gamepad; two gamepads are not supported.
2. Close the game and download `SplitScreenMod-v1.0.0.zip`. Open the game folder in Steam via **Manage → Browse local files**. Extract the contents there, beside the game's EXE. The ZIP includes **BepInEx 5.4.23.5 x64**.
3. Launch through Steam. Choose **Connect → Split screen** and select a chapter. The gamepad player chooses with the stick or D-pad and confirms with **A**. The other player clicks their character.

The mod UI follows the game's English or Russian language setting. See [the full English guide](README.en.md) or [the Russian guide](README.ru.md) for controls, configuration, and uninstall steps. [Known limitations](LIMITATIONS.md) · [Changelog](CHANGELOG.md)

| Two views and separate controls | The mod's entry in the Connect menu |
| :---: | :---: |
| ![Gamepad view on the left; keyboard and mouse on the right](media/02-controls.jpg) | ![Split screen option under Invite Friend](media/05-menu-en.jpg) |

## Build from source

Use Roslyn with library output and `-nostdlib+`. Reference the Steam installation's `*_Data/Managed/*.dll` assemblies and `BepInEx/core/BepInEx.dll` and `0Harmony.dll` from BepInEx 5.4.23.5. Compile `src/campaigninput/*.cs` to `ScratchCreek.CampaignInput.dll`, then compile `src/secondaryrig/*.cs` to `ScratchCreek.SecondaryRig.dll` with the first plugin as an additional reference. For a local installation, place both DLLs in `BepInEx/plugins/ScratchCreek.SplitScreen/` and use the two config files from the release ZIP.

## Feedback and support

If you hit a bug, [open an issue](https://github.com/fourtran034/scratch-creek-splitscreen/issues/new/choose) and include your game build, mod version, controller model, and steps to reproduce. A trimmed `BepInEx/LogOutput.log` can help; remove personal details before attaching it.

[Support the author on Boosty](https://boosty.to/fourtran034) if you'd like. The mod and its updates are free for everyone.

## Credits and license

Unofficial fan mod for the game by Rayll Studios. Thanks to [BepInEx](https://github.com/BepInEx/BepInEx) and [HarmonyX](https://github.com/BepInEx/HarmonyX). The install ZIP contains no original game files. Screenshots show recorded gameplay. An AI assistant wrote most of the mod code under the author's direction; the author reviewed changes and tested the mod in-game.

No reuse license has been granted for the mod's source code. Bundled third-party software has its own licenses, included under `THIRD-PARTY/` in the install archive.
