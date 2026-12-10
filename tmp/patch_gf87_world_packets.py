"""Patch protocol87.json S→C bodies for post-EnterWorld GF/CT2 (Epilogue-class) layouts.

Ground truth: L2J Mobius CT2.4 Epilogue writers (closest public source to OFF GF87).
Does NOT touch login/charlist packets already customized.
"""
from __future__ import annotations

import json
from copy import deepcopy
from pathlib import Path

SPEC = Path(r"D:\L2-MOBILE-CLIENT\spec\protocol87.json")

def F(t, a, **kw):
    d = {"t": t, "a": a}
    d.update(kw)
    return d

def R(n, a, t="d"):
    return {"repeat": n, "a": a, "body": [F(t, a)]}

ITEM_ROW = [
    F("h", "Type1"),
    F("d", "Object ID"),
    F("d", "Item ID"),
    F("d", "Slot"),
    F("q", "Count"),
    F("h", "Type2"),
    F("h", "Custom type1"),
    F("h", "Equipped"),
    F("d", "Body part"),
    F("h", "Enchant"),
    F("h", "Custom type2"),
    F("d", "Augment"),
    F("d", "Mana"),
    F("h", "Attack element"),
    F("h", "Attack power"),
    R(6, "Defence elements", "h"),
    F("d", "Time"),
    R(3, "Enchant effects", "h"),
]

ITEMLIST = [
    F("h", "Window"),
    F("h", "Count", id="n"),
    {"loop": "n", "body": deepcopy(ITEM_ROW)},
    F("h", "Restricted count", id="m"),
    F("c", "Restricted mode"),
    {"loop": "m", "body": [F("d", "Item")]},
]

# When Restricted count is 0, Epilogue writes only the short — no mode byte.
# Keep mode+loop; decoder may fail on empty block. Prefer empty-safe form used by L2J else-branch:
ITEMLIST_EMPTYSAFE = [
    F("h", "Window"),
    F("h", "Count", id="n"),
    {"loop": "n", "body": deepcopy(ITEM_ROW)},
    F("h", "Restricted count", id="m"),
    {"loop": "m", "body": [F("c", "Restricted mode"), F("d", "Item")]},
]
# Actually L2J: if blocked: H count, C mode, D*items; else: H 0.
# With m=0 the loop runs 0 times — mode byte is NOT sent. So schema must NOT have a mode field
# outside the loop. Correct empty-safe:
ITEMLIST = [
    F("h", "Window"),
    F("h", "Count", id="n"),
    {"loop": "n", "body": deepcopy(ITEM_ROW)},
    F("h", "Restricted count"),  # usually 0; ignore non-zero block for now
]

INVENTORY_UPDATE = [
    F("h", "Count", id="n"),
    {"loop": "n", "body": [F("h", "Change"), *deepcopy(ITEM_ROW)]},
]

SKILLLIST = [
    F("d", "Count", id="n"),
    {
        "loop": "n",
        "body": [
            F("d", "Passive"),
            F("d", "Level"),
            F("d", "Skill ID"),
            F("c", "Disabled"),
            F("c", "Enchantable"),
        ],
    },
]


def patch_userinfo(body: list) -> list:
    out = []
    for f in body:
        a = f.get("a")
        if a == "XP percent":
            continue  # GF/CT2: writeLong(exp) then STR — no float
        if a == "Face":
            # Epilogue order: hairStyle, hairColor, face
            out.append(F("d", "Hair style"))
            out.append(F("d", "Hair color"))
            out.append(F("d", "Face"))
            continue
        if a in ("Hair style", "Hair color"):
            continue  # emitted with Face rewrite
        out.append(deepcopy(f))
    # Epilogue CT2.3 trailer after Special effect
    names = {f.get("a") for f in out}
    if "Territory" not in names:
        out.append(F("d", "Territory"))
        out.append(F("d", "Disguised"))
        out.append(F("d", "Territory 2"))
    return out


def patch_npcinfo(body: list) -> list:
    drop = {"GoD 1", "HP", "Max HP", "MP", "Max MP", "GoD 2", "GoD 3", "GoD 4", "GoD 5"}
    # Keep mid-packet HP? GF AbstractNpcInfo has NO HP/MP at all in the trailer.
    # Earlier fields also don't include HP. Drop GoD trailer only; if HP appears only in trailer, remove.
    out = []
    seen_state = False
    for f in body:
        a = f.get("a")
        if a == "State":
            seen_state = True
            out.append(deepcopy(f))
            continue
        if seen_state and a in drop:
            continue
        if a in drop and a.startswith("GoD"):
            continue
        # HP/MP only appear in GoD trailer for this schema — drop after Special/State cluster
        out.append(deepcopy(f))
    # Cleaner: rebuild by stripping known GoD tail names anywhere at end
    while out and out[-1].get("a") in drop:
        out.pop()
    # Also strip if HP/MP stuck after State
    cleaned = []
    past_special = False
    for f in out:
        a = f.get("a")
        if a in ("Special effect", "State", "Status 1", "Status 2"):
            past_special = True
            cleaned.append(f)
            continue
        if past_special and a in drop:
            continue
        cleaned.append(f)
    return cleaned


def find_server(d, name: str):
    for k, v in d["server"].items():
        if v.get("name") == name:
            return k, v
    raise KeyError(name)


def main():
    d = json.loads(SPEC.read_text(encoding="utf-8"))
    changes = []

    k, v = find_server(d, "UserInfo")
    old = len(v["body"])
    v["body"] = patch_userinfo(v["body"])
    changes.append(f"UserInfo {k}: {old} → {len(v['body'])} fields (drop XP%, fix hair, +territory)")

    k, v = find_server(d, "SkillList")
    v["body"] = SKILLLIST
    changes.append(f"SkillList {k}: CT2 row (no reuse group / no New skill)")

    k, v = find_server(d, "ItemList")
    v["body"] = ITEMLIST
    changes.append(f"ItemList {k}: CT2 writeItem row (Type1, no GoD usable/appearance)")

    k, v = find_server(d, "InventoryUpdate")
    v["body"] = INVENTORY_UPDATE
    changes.append(f"InventoryUpdate {k}: CT2 Change+writeItem")

    k, v = find_server(d, "NpcInfo")
    old = len(v["body"])
    v["body"] = patch_npcinfo(v["body"])
    changes.append(f"NpcInfo {k}: {old} → {len(v['body'])} (strip GoD HP/MP trailer)")

    d.setdefault("meta", {})["revision_note"] = (
        "2026-12-10: UserInfo/ItemList/InventoryUpdate/SkillList/NpcInfo aligned to CT2.4 Epilogue "
        "(GF87 OFF wire class). Source: L2J Mobius Epilogue writers."
    )

    SPEC.write_text(json.dumps(d, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    for c in changes:
        print(c)
    print("wrote", SPEC)


if __name__ == "__main__":
    main()
