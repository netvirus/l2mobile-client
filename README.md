# L2 Mobile - an Android client for Lineage II private servers

A from-scratch Android game client for Lineage II private servers (Interlude / Gracia-era protocol 414, tested
against HF/GoD-compatible servers). It is not an emulator and not a copy of the official client: the network layer,
the game world, the interface and the game logic are written here (C#, Godot 4 .NET). The game *content* (maps,
models, textures, sounds) is converted from a Lineage II client that **you must own legally** (see "Game files").

> Unofficial fan project. Not affiliated with or endorsed by NCSoft. "Lineage" is a trademark of NCSoft. See `NOTICE.md`.

## What it does

- Login, character selection hall (3D), character creation, entering the world.
- The world from client data: terrain, buildings and objects, NPCs and monsters with animations, player models with
  armor, weapons and accessories, skill and state effects (a particle player for the client's emitters), day/night.
- Controls for a touch screen: joystick, tap to move/select, shortcut bar (4 rows), camera by finger, pinch zoom.
- Combat and skills, buffs/debuffs, soulshots (auto use), auto-buffs, auto-potions, auto-hunt (with obstacle detour and a
  line-of-sight check on server geodata), follow mode for party members.
- Chat with tabs and private-message sound, party, clan, friends, mail, trade, shops, private stores, quests (journal,
  radar, map marker, NPC markers), world map, inventory, skills, system menu, options (video/sound/game/controls).
- Several characters in one client (up to 3 windows) with fast switching, auto-accepting party/trade/resurrection from
  your own windows, background auto-hunt of the windows that are out of the screen.
- Graphics quality profiles (low / medium / high), a memory governor for phones with little RAM, ETC2 texture baking.
- Russian and English interface.

## Repository layout

| Path | What |
|---|---|
| `src/L2Net` | Network library: login and game protocol, encryption, packet decoder driven by `spec/protocol414.json`, world state, geodata reader |
| `src/L2Check` | Console checks of the library (crypto vectors, replay of captured traffic, a live login) |
| `app` | The Godot 4.7 .NET project (`app/scripts` - the game, `app/main.tscn`, export presets, icons) |
| `tools/dat` | Converters: client files -> game files (`assets`) for the app (Python) |
| `tools/assetsync` | Optional: serve the converted files from your own web server; the app downloads them at the first start |
| `tools/fullbuild` | Optional: a single big APK with the files inside |
| `tools/*.ps1` | Build and install scripts for Windows (PC window, phone over USB, release APK) |
| `spec` | Packet schema and name tables built into the library |

## Requirements

- Windows 10/11 (the scripts are PowerShell; the code itself is portable).
- [Godot 4.7.2 stable, .NET build](https://godotengine.org/) and the .NET 9 SDK.
- JDK 17 and the Android SDK (platform-tools, build-tools 35.0.1, platform 35) for APKs. Godot's editor settings must
  point to them (Editor -> Editor Settings -> Export -> Android) for exports done in the editor.
- Python 3.10+ with `Pillow`, `numpy` and `scipy` for the converters; [UModel](https://www.gildor.org/en/projects/umodel)
  to read the client's Unreal packages.

The scripts in `tools` look for the toolchains under `tools/` (`tools/godot`, `tools/dotnet`, `tools/jdk17`,
`tools/android-sdk`); those folders are not in the repository - put the tools there or edit the paths at the top of
each script.

## Game files (you provide them)

The repository contains no game content. The app needs a folder `assets` (on the phone:
`/sdcard/Android/data/org.l2mobile.client/files/assets`) with the models, textures, tables and sounds converted from
a Lineage II client **that you own**, and (for the ground under the characters) the server's `*_conv.dat` geodata
in `.../files/geo`.

1. Install a Lineage II client (the project was developed against the GoD / Awakening client; the HF client works for most of it).
2. Put UModel in `tools/umodel`. Set `L2_CLIENT` to the client folder (see `tools/dat/clients.py`).
3. Run the exporters of `tools/dat` in the order described in `tools/dat/README.md` (UModel exports, then
   `rebuild_world.sh`, `export_fx.py`, `build_players.py`, `export_audio.py`, `export_icons.py` and the table
   exporters). The result is the `assets` folder (several GB).
4. Some tables come from the server's own data files (items, skills, NPC spawns); the exporters read them from the
   paths in `L2_ITEMDATA`, `L2_SKILLDATA`, `L2_SCRIPT` (see the scripts).

You can share the converted files only with people who have the right to them; do not publish them.

## Build and run

Set the server address in `app/project.godot` (`[l2]` -> `server_host="..."`; the login port is the usual 2106).
The login screen takes the account and password.

```powershell
# PC window (keyboard and mouse), needs assets in the folder named by L2_ASSETS
powershell -File tools\pc.ps1 -Assets D:\path\to\assets

# phone over USB (USB debugging on): build, install, start
powershell -File tools\phone.ps1

# push the converted files to the phone once
powershell -File tools\push-assets.ps1
powershell -File tools\push-geo.ps1

# release APK (code only, the files come from your asset server at the first start)
powershell -File tools\build-apk.ps1 -AssetsUrl http://your-server:8090
```

`tools/assetsync/README.md` describes the asset server (a plain nginx with a manifest). Without `assets_url` the app
expects the files already on the phone.

Quick desktop checks without a server are in the comments of `app/scripts/Main.cs` and `GameView.cs`
(`L2_REPLAY`, `L2_MODEL`, `L2_FX`, `L2_OPEN`, `L2_POS`, ...). The library checks: `dotnet run --project src/L2Check -- vectors spec/vectors.json`.

## Server compatibility

Written against a Lineage II server speaking protocol 414 (revision 4140 for this client; it falls back to the GoD
revision when the server refuses). Packet layouts come from `spec/protocol414.json`. Other servers may need changes
in `src/L2Net/GameClient.cs` and `World.cs`.

## Status and known gaps

Actively used on a private server. Known gaps: cloth simulation of cloaks, the workshop (crafting on demand),
some effects of states are matched by order and not verified against the client, tabs of the world map beyond the
main continent. Memory on weak phones is the main limit: use the "Low" quality profile (Options -> Video).

## License

No license is chosen yet: until the author adds a `LICENSE` file, all rights are reserved. See `NOTICE.md` for what
is and is not part of this repository.
