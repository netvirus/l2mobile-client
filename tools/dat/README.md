# tools/dat - from a Lineage II client to the game files of the app

These scripts read **your own** Lineage II client and write the `assets` folder that the app uses. They do not
contain or download any game content. The result is several GB: do not commit it and do not publish it.

Set the client first: `L2_CLIENT=C:/path/to/Lineage_II_GoD_Awakening` (default in `clients.py` is that GoD path; an HF
client such as `C:/Games/Lineage2_HF` also works for most steps). Put [UModel](https://www.gildor.org/en/projects/umodel)
in `tools/umodel` (it reads the client's Unreal packages). Python 3.10+ with `Pillow` and `numpy`.

## Order (as used for the GoD client)

1. UModel exports of the client packages (they write into `tools/umodel-test`, which is not in the repository):
   `export_sm.sh` (static meshes), `export_tex.sh` (every `Textures/*.utx`), `export_raw.sh` (NPC and monster
   packages), `export_chars.sh` (races, weapons, accessories), `export_sys.sh` (interface textures).
2. `rebuild_world.sh`: map objects (`scan_objects.py`), level geometry (`bsp.py`), meshes, terrain (`extract_terrain.py`),
   transparency flags, NPC models (`build_npcs.py`).
3. Effects and animations: `export_fx.py` (particle emitters of `LineageEffect.u`), `export_vertmesh.py Pkg.mesh ...`,
   `build_players.py`, `build_equipment.py`, `build_look.py` (races, armor, weapons, hair and faces).
4. Sound: `export_audio.py`. Icons: `export_icons.py`. Maps of towns and the world: `make_maps.py`.
5. Tables from the client's `.dat` files (`l2dec.py` decrypts them): `skillgrp.py`, `export_names_dat.py` (`L2_LANG=ru`),
   `export_strings.py`, `export_texts.py`, `export_npcgrp.py`, `export_actions.py`, `export_quests.py`, ...
6. Tables from the server's data files (item data, skill data, NPC spawns): `export_itemstats.py`,
   `export_itemgrades.py`, `export_skilltypes.py`, `export_recipes.py`, ... They read `L2_ITEMDATA`, `L2_SKILLDATA`,
   `L2_SCRIPT` (paths to your server's `script` folder).
7. Checks: `check_stex_refs.py assets` (every texture a model refers to exists), `audit_textures.py`.

Packet formats of the client's tables, UModel traps (mirrored Y, dropped mesh scale and rotation origin), the
decryption of `.dat` and package files are noted in the docstrings of `l2dec.py`, `ue2.py`, `actorx.py` and
`meshinfo`-style helpers in this folder.

`tools/export_names.py` and `tools/export_spec.py` rebuild `spec/npcnames.tsv`, `spec/itemnames.tsv` and
`spec/protocol414.json` from the data of the author's bot project (`<L2Bot dir>`; not in this repository). The
name tables can also be rebuilt from the client's `.dat` files with `export_names_dat.py`.
