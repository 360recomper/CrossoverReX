CrossoverReX
============

A native Windows PC port of a 2008 Xbox 360 crossover fighting game (title ID
4D5707E9), made by static recompilation, with a native Direct3D 12 renderer. It
is not an emulator.

No game files are included. You need your own copy of the game: a disc image
(.iso) for Xbox 360, and the game's title update 1 from your own console.


Getting started
---------------
1. Unzip this folder somewhere you can write to (not inside Program Files).
2. Run "MKvsDC Launcher.exe".
3. Setup tab: choose your .iso. The launcher copies the game files into assets\.
4. Setup tab: choose the title update package (a file named TU_16LE1V9_... or
   similar). The launcher applies it and builds the shader cache from your game
   files. This happens once. It keeps the processor busy for several minutes on a
   fast PC and much longer on a slow one.
5. Settings tab: pick the internal resolution and, if you have more than one,
   the graphics card.
6. Play tab: Play.

Needs Windows 10 or 11 (64-bit) and a DirectX 12 graphics card.

In game, F4 (or Back + Start on the controller) opens the settings menu. It
changes the same settings as the launcher's Settings tab.


Extras
------
- Play as the hidden boss: on the character select screen press RB to open the
  extra fighters.
- Uncut fatalities: the two that were cut in North America play as in the
  European release. F4, Fighters turns this off.
- Mod packs: the launcher's Mods page adds extra fighters and costumes from a
  .zip. With a costume pack, LB on the character select screen changes the
  costume.


Folders
-------
assets\       the game files from your disc (made by Setup)
update\       the title update's files (made by Setup)
userdata\     your saves
mods\         for mods
mkvsdc.toml   your settings
logs\         the game's logs (the highest number is the newest)


Known issues
------------
- Xbox Live features do not work.
- Antivirus programs sometimes remove XenosRecomp.exe, the tool that translates
  the game's shaders. It is needed during Setup and the first start. If the launcher says it
  is missing, check your antivirus history and unzip the file again from the
  download.


Licence
-------
GPL-3.0 (LICENSE.txt). Third-party credits are in CREDITS.md.
All trademarks belong to their owners. This project is not affiliated with or
endorsed by them.
