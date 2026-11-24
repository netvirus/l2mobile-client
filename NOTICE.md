# Notice

## What this repository is

The source code (MIT License, see `LICENSE`) of an unofficial, non-commercial fan client for Lineage II private servers: the network library
(`src/L2Net`), the Godot app (`app`) and the converters (`tools`). It is meant for people who own a Lineage II
client and want to play on a private server from an Android phone.

## What it does not contain

- No textures, models, maps, sounds, music, voices, fonts, icons or any other content of Lineage II. They are the
  property of NCSoft Corporation. The app needs them converted from a client you own (`tools/dat`); the converted
  files must not be published or shared with people who have no right to them.
- No server files and no accounts, passwords or keys. A server address is a project setting (`app/project.godot`,
  `[l2] server_host`).
- No NCSoft code: the client is written from scratch. The packet layouts (`spec/protocol414.json`) were exported from
  the author's own bot project (`tools/export_spec.py` needs that project; it is not part of this repository).

## Data tables in `spec`

`spec/protocol414.json` is a description of packet layouts (names and field types). `spec/npcnames.tsv` and
`spec/itemnames.tsv` map NPC and item numbers to names; they come from the data of the author's bot project
(`tools/export_names.py`; the names are game text) and are included only because the library embeds them. If you do not want them in a
fork, delete them and run the exporter against your own client.

## Trademarks

"Lineage" and "Lineage II" are trademarks of NCSoft Corporation. This project is not affiliated with, authorized or
endorsed by NCSoft.

## Using private servers

Connect only to servers whose operators allow this client. The author takes no responsibility for what you do with
the software.
