# CrossoverReX

A native Windows PC port of a **2008 Xbox 360 crossover fighting game**, made by static recompilation with the
[ReXGlue SDK](https://github.com/rexglue/rexglue-sdk). It runs the original game code natively. It is not an emulator.

**This download contains no game files.** You need your own legally obtained copy of the game
(Xbox 360 disc, title ID 4D5707E9) as a disc image (`.iso`), and the game's title update 1 from your own console.

`mkvsdc.exe` is the game's own code translated to native PC code, which is how a recompilation works.

## Features

- Native Direct3D 12 renderer: the game draws directly through Direct3D 12 instead of an emulated GPU, at up to 4K and beyond
- Launcher that sets the game up from your disc image, updates itself and installs mod packs
- **F4 in game** (or Back + Start on the controller): settings and Quit
- A choice of movement controls, with free movement on the left stick
- The hidden boss fighter that the disc has but the select screen does not offer
- The two fatalities that were cut in the North American release, as in the European one (F4 turns this off)
- **Mod packs:** more fighters as their own tiles on the select screen, with their own moves, fatalities, move lists and
  Kombo Challenges, costumes on LB, and their own arcade ending if the pack brings one

## Install

1. Download `MKvsDC-Recomp-<version>.zip` from [Releases](../../releases) and unzip it anywhere you can write to, for example
   `C:\Games\MKvsDC\` (not Program Files).
2. Run **MKvsDC Launcher.exe**.
3. **Setup:** choose your game `.iso`, then the title update package (a file named `TU_16LE1V9_...` or similar). The launcher copies
   the game files into `assets\` and builds the shader cache from them. This happens once and takes a few minutes.
4. Pick your settings, then press **Play**.

Needs 64-bit Windows 10 or 11 and a Direct3D 12 graphics card (feature level 12_0).

## Updates

The launcher looks for a new release when it starts, checks the download against the release's SHA-256 and installs it.
Your game files, saves, settings and mod packs are not touched.

## Mod packs

Mod packs are zips. Add them on the launcher's **Mods** page with **Add mod pack...**; don't unzip them yourself. A zip can hold
one mod or several, and every mod has its own switch there. They are separate downloads and not part of this repository.

## Known issues

- Xbox Live features do not work.
- Antivirus programs sometimes remove `XenosRecomp.exe`, the tool that translates the game's shaders. Setup and the first start
  need it. If the launcher says it is missing, check your antivirus history and unzip the file again from the download.

When reporting an issue, include the version, the mode, the fighters, the arena and the steps to repeat it.
Remove personal paths from logs before sharing them.

## Building

See [BUILDING.md](BUILDING.md).

## Licence

GNU General Public License v3.0 ([LICENSE](LICENSE)). Third-party work keeps its own licences, listed in [CREDITS.md](CREDITS.md).
No game files or game shaders are in this repository or the releases. All trademarks belong to their owners. This project is not
affiliated with or endorsed by them.
