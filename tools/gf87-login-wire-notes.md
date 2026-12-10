# GF87 game login wire (Vanganth + hAuthD) — 2026-12-09i

## Accept :7777 → charlist

| Step | Who | Wire | Kick if |
|---|---|---|---|
| 1 | C→S | `0x0E` ProtocolVersion: `d` rev(=87) + `b[256]` ClientKey + `d` crc | rev ≠ ProtocolVersion & !AcceptLower → `[VersionPacket] Reject…`. ClientKey ≠ server key → UTF-16 `invalid nkey` inside stock `0x93344C` |
| 2 | S→C | `0x2E` VersionCheck: `c` ok + `q` xor key (8) + … | — |
| 3 | C→S | `0x2B` RequestLogin (first **encrypted** packet) | stock `0x940098` **return true** → kick/RST. CliExt checksum only if CliExt Enabled (Diego: OFF). |
| 4 | S→C | `0x09` CharacterSelectionInfo or `0x0A` LoginFail | — |

Handler convention in `UserPacketHandler::Handle`: **`return true` = kick/close**, `false` = drop/continue.

## RequestLogin body (stock `SdddddQ` — 09i)

L2Server.exe LoginPacket `@0x940098` Disassemble **`SdddddQ`**, and OfflineShopRestore:

`Assemble("SdddddQ", account, accountId, playKey, accountId, rnd, 1, 0)` =

1. Account name UTF-16LE + NUL  
2. **uid** = accountId (LoginOk)  
3. **playKey** = PlayOk first dword (GS Key)  
4. Account ID again  
5. **sid** = hAuthD session (`LoginOk` 2nd / Init sid)  
6. Localization (1=en)  
7. Q unknown (0)  

**No** trailing `d` on GF87. GoD 414 keeps NetPro `SdddddQd` (uid-first + trailing `d=0`).

09h AuthProbe “play-first” was a false lead vs stock. `DummyPacket C[14]` = decimal opcode **0x0E** when CliExt ON strips checksum — not field-order.

## ClientKey

XOR-`00000035` 256-byte blob is **identical** in GF `Engine.dll`, `l2.exe`, `L2Server.exe`, and `GameClient.ClientKey`. No GF-specific replacement needed.

## CliExt

OFF by default. PC pcap AuthLogin uses **XOR 0xA6** after GameCipher (not CliExt staticKey4/6).  
Diego diagnostic: if CliExt is ON, **Version=6** works on PC, Version=4 does not — `L2_CLIEXT=1` + `CliExtVersion=6`.

## «no time server» / LoginFail 19

Retail reason **19** = `TIME_LEFT_EXPIRED` → «no time left on this account». Not AuthLogin key order.
