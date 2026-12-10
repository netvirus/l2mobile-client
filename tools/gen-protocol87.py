"""Build spec/protocol87.json from NetPro GF87 opcodes + overlapping bodies from protocol414."""
import json
from pathlib import Path

opcodes_path = Path(r"F:\L2MOBILE\_project-library\internal\gf87-opcodes-extracted.json")
p414_path = Path(r"D:\L2-MOBILE-CLIENT\spec\protocol414.json")
out_path = Path(r"D:\L2-MOBILE-CLIENT\spec\protocol87.json")

ops = json.loads(opcodes_path.read_text(encoding="utf-8"))
p414 = json.loads(p414_path.read_text(encoding="utf-8"))


def norm_key(k: str) -> str:
    k = k.strip().upper().replace(":", " ")
    return " ".join(k.split())


def gf_keys(side):
    return {norm_key(opcode): name for opcode, name in side}


def is_dangerous(prefix_key: str, side: str) -> bool:
    parts = prefix_key.split()
    if not parts:
        return False
    b0 = int(parts[0], 16)
    if side == "client" and b0 == 0xD0 and len(parts) >= 2:
        sub = int(parts[1], 16)
        return sub >= 0x65 or sub == 0x54
    if side == "server" and b0 == 0xFE and len(parts) >= 2:
        sub = int(parts[1], 16)
        return sub >= 0xA7 or sub == 0x0B
    return False


def find_414(gf_key: str, src: dict):
    """Return (original_key, value) from protocol414 best matching gf_key."""
    by_norm = {norm_key(k): (k, v) for k, v in src.items()}
    if gf_key in by_norm:
        return by_norm[gf_key]
    parts = gf_key.split()
    if len(parts) == 2:
        cand = gf_key + " 00"
        if cand in by_norm:
            return by_norm[cand]
    # longest prefix match among 414 keys that start with gf bytes
    best = None
    best_len = -1
    gf_parts = parts
    for nk, (ok, ov) in by_norm.items():
        kp = nk.split()
        n = min(len(kp), len(gf_parts))
        if kp[:n] == gf_parts[:n] and n > best_len:
            best = (ok, ov)
            best_len = n
    return best


gf_client = gf_keys(ops["client"])
gf_server = gf_keys(ops["server"])

out = {
    "meta": {
        "id": 87,
        "name": "Gracia Final Update 1 (NetPro)",
        "source": "NetPro gracia_final_update_1 + bodies from protocol414 for safe overlaps; dangerous D0/FE remaps name-only",
        "revision": 87,
    },
    "conditions": p414.get("conditions", {}),
    "server": {},
    "client": {},
}

stats = {
    "server_with_body": 0,
    "server_name_only": 0,
    "client_with_body": 0,
    "client_name_only": 0,
    "dangerous_stripped": 0,
}

for side_name, gf_map in (("server", gf_server), ("client", gf_client)):
    src = p414[side_name]
    out_side = out[side_name]
    for gf_key, gf_name in sorted(gf_map.items(), key=lambda x: [int(p, 16) for p in x[0].split()]):
        found = find_414(gf_key, src)
        json_key = found[0] if found else gf_key
        entry = {"name": gf_name, "id": gf_name}
        dangerous = is_dangerous(gf_key, side_name)
        if found and not dangerous:
            val = found[1]
            if isinstance(val, dict) and "body" in val:
                entry["body"] = val["body"]
                # keep 414 display name only as hint when different
                n414 = val.get("name") or val.get("id")
                if n414 and n414 != gf_name:
                    entry["name414"] = n414
                stats[f"{side_name}_with_body"] += 1
            else:
                stats[f"{side_name}_name_only"] += 1
        else:
            if dangerous:
                stats["dangerous_stripped"] += 1
                entry["note"] = "GF remap vs 414 — body omitted"
            stats[f"{side_name}_name_only"] += 1
        out_side[json_key] = entry

out_path.write_text(json.dumps(out, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
print("wrote", out_path, "bytes", out_path.stat().st_size)
print(stats)
print("server", len(out["server"]), "client", len(out["client"]))
