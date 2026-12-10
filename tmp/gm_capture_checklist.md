# PC capture checklist — GM // vs mobile

Capture with PC client on the **same GF87 / Vanganth** server while GM (builder > 0).

## Must-have actions (each as separate clear moments)

1. **Visible** → type `//hide on` in chat → confirm you become invisible.
2. Still invisible → type `//hide off` → confirm you become visible.
3. Type a known-good builder cmd from GF list, e.g. `//gmspeed 1` then `//gmspeed 0`.
4. Type `//admin` (expect: may do nothing on L2OFF — no L2J HTML panel).
5. Open **Alt+G** GM UI if the PC client has it; click one button.
6. Run macro `.menu` (already works on mobile) for comparison.
7. Click an NPC HTML link that uses `bypass -h …` (non-GM) for 0x23 baseline.

## What we need from the capture

For each C→S game packet around those moments:

| Field | Why |
|-------|-----|
| Opcode (after decrypt) | Confirm `0x74` SendBypassBuildCmd vs `0x23` Bypass vs `0x49` Say2 |
| UTF-16LE string payload | Exact text: `hide off` vs `//hide off` vs `admin_hide off` vs `-h …` |
| Whether opcode obfuscation is on | Compare raw first byte vs logical opcode |

One `.pcapng` of login→enter world→those actions is enough.

## Current mobile behavior (after fix)

- `//hide off` → **0x74** `SendBypassBuildCmd` with payload `hide off`
- `.menu` / voiced → **0x49** Say2 (unchanged)
- NPC/community `bypass` → **0x23** RequestBypassToServer
