# GF87 game login wire (Vanganth + hAuthD) — 2026-12-09h

## Accept :7777 → charlist

| Step | Who | Wire | Kick if |
|---|---|---|---|
| 1 | C→S | `0x0E` ProtocolVersion: `d` rev(=87) + `b[256]` ClientKey + optional `d` | rev ≠ ProtocolVersion & !AcceptLower → `[VersionPacket] Reject…` **return true=kick**. ClientKey ≠ `g_nClientFileDecryptionKey` → UTF-16 log `invalid nkey` inside stock `0x93344C` |
| 2 | S→C | `0x2E` VersionCheck: `c` ok + `q` xor key (8) + … | — |
| 3 | C→S | `0x2B` RequestLogin (first **encrypted** packet) | stock `0x940098` **return true** → kick/RST. CliExt checksum only if CliExt Enabled (Diego: OFF). |
| 4 | S→C | `0x09` CharacterSelectionInfo or `0x0A` LoginFail | — |

Handler convention in `UserPacketHandler::Handle`: **`return true` = kick/close**, `false` = drop/continue.

CharSelect HWID kicks (`shortHWID=0`) are **later** (0x12), not at charlist.

## RequestLogin body (GF87 OFF / hAuthD — 09h)

Accepted on Diego's dedicated (left account «already in game / En Uso»):

`S d d d d d Q` =

1. Account name UTF-16LE + NUL  
2. **playKey** = PlayOk first dword (GS Key from hAuthD `ProcessPlayOk`)  
3. Account ID (uid / LoginOk)  
4. Account ID again  
5. Auth key = **sid** = hAuthD session (`LoginOk` 2nd / Init sid)  
6. Localization (1=en)  
7. Q unknown (0)  

**No** trailing `d` on this wire (AuthProbe). uid-first NetPro/`09g` did **not** get past stock AuthLogin on this GS.

GoD 414 keeps NetPro `SdddddQd` (uid-first + trailing `d=0`).

## «no time server» / LoginFail 19

Retail LoginFail/PlayFail reason **19** (`0x13`) = `REASON_TIME_LEFT_EXPIRED` → client text «There is no time left on this account» (often abbreviated «no time server»).

- Mobile `LoginClient` previously mislabeled 19 as «account banned» — fixed to «no time left on this account».
- hAuthD AboutToPlay sends `Total Time = 0` with `PayStat` from DB (forced ≥1). With PayStat free/flat this is OK on the VPS; a true reason-19 is account time / PayStat, not AuthLogin key order.

## hAuthD session

- AboutToPlay `#0` → GS; GS replies Key; `ProcessPlayOk` sends `#7` Key, uid.  
- Mobile must open **same** public host:port as ServerList/world (force `135.148.136.157:7777`).  
- Keys are single-use; connect immediately after PlayOk.
- hAuthD «Exito» spam = probes + retries; do **not** spam AuthProbe (max 2–3 smoke logins with pause).

## Logs to watch on dedicated (at phone reset)

**L2Server** (same second as reset):

- `invalid nkey (ClientKey != …)` — would be at Version, not charlist  
- `[VersionPacket] Reject revision[…]`  
- `[CliExt] … checksum` — only if CliExt on  
- AuthLogin / session / key mismatch (stock may not print a clear string; look for disconnect right after a `0x2B`)  
- `[CharSelect] Kick:` — only if already past charlist  

**hAuthD**: PlayOk / AboutToPlay lines for that account (confirms Key issued before GS connect).
