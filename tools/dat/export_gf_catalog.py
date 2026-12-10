"""Export Gracia Final client tables -> assets/icons/*.tsv (and *.en.tsv).

Does not touch GoD/HF 3D assets. Uses L2_CLIENT (default D:/L2GF) and optional L2_SYS
(e.g. 'D:/L2GF/system - ingles'). Language file suffix defaults to 'e' (ItemName-e.dat).

Run:
  set L2_CLIENT=D:/L2GF
  python tools/dat/export_gf_catalog.py
"""
from __future__ import annotations

import glob
import os
import re
import struct
import sys

import clients
import l2dec
import ue2
from export_actions import ascf

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
OUT = os.path.join(ROOT, "assets", "icons")
APP_DATA = os.path.join(ROOT, "app", "data")
LANG = os.environ.get("L2_LANG", "e")
SYS = os.environ.get("L2_SYS", clients.SYS).replace("\\", "/")


def dat(name: str) -> str:
    """Resolve Case-insensitive .dat under SYS (GF folders use lowercase names)."""
    direct = f"{SYS}/{name}"
    if os.path.isfile(direct):
        return direct
    base, _, ext = name.partition(".")
    pattern = f"{SYS}/{base}*.{ext}" if ext else f"{SYS}/{name}*"
    # try exact case variants
    for cand in glob.glob(f"{SYS}/*"):
        if os.path.basename(cand).lower() == name.lower():
            return cand.replace("\\", "/")
    hits = [p for p in glob.glob(f"{SYS}/*") if os.path.basename(p).lower().startswith(base.lower())]
    if hits:
        return hits[0].replace("\\", "/")
    raise FileNotFoundError(f"{name} under {SYS} (tried {pattern})")


def write_tsv(path: str, rows: list[str]) -> None:
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.writelines(rows)


def dual_write(stem: str, rows: list[str]) -> None:
    """Write both stem.tsv and stem.en.tsv so EN UI and RU fallback see GF texts."""
    write_tsv(os.path.join(OUT, f"{stem}.tsv"), rows)
    write_tsv(os.path.join(OUT, f"{stem}.en.tsv"), rows)
    print(f"  {stem}: {len(rows)}")


def ustr_bytes(d: bytes, o: int):
    if o + 4 > len(d):
        return None, o
    k = struct.unpack_from("<i", d, o)[0]
    if k < 0 or k > 800 or k % 2 or o + 4 + k > len(d):
        return None, o
    t = d[o + 4 : o + 4 + k].decode("utf-16-le", "replace")
    if any(ord(c) < 32 for c in t):
        return None, o
    return t, o + 4 + k


def export_itemnames() -> None:
    path = dat(f"ItemName-{LANG}.dat")
    d = l2dec.decrypt(path)
    n = struct.unpack_from("<i", d, 0)[0]
    rows_map: dict[int, str] = {}
    o = 4

    def looks_name(s: str) -> bool:
        return any(c.isalpha() for c in s) and len(s) <= 200

    def score(s: str) -> int:
        # prefer real names over numeric junk
        return (1000 if any(c.isalpha() for c in s) else 0) + len(s)

    while o < len(d) - 8:
        i = struct.unpack_from("<i", d, o)[0]
        if not (0 < i < 2_000_000):
            o += 1
            continue
        name, p = ustr_bytes(d, o + 4)
        if not name or not looks_name(name):
            o += 1
            continue
        add, p2 = ustr_bytes(d, p)
        if add is None:
            o += 1
            continue
        if add and not looks_name(add):
            o += 1
            continue
        full = name + (f" {add}" if add else "")
        if i not in rows_map or score(full) > score(rows_map[i]):
            rows_map[i] = full
        o = p2
        if len(rows_map) >= max(n * 3, 50000):
            break
    rows = [f"{i}\t{rows_map[i].replace(chr(9), ' ')}\n" for i in sorted(rows_map)]
    dual_write("itemnames", rows)
    print(f"    (header count={n}, parsed={len(rows_map)}, src={path})")


def export_npcnames() -> None:
    path = dat(f"NpcName-{LANG}.dat")
    r = ue2.Reader(l2dec.decrypt(path))
    full = []
    for _ in range(r.i32()):
        i = r.i32()
        name = ascf(r)
        title = ascf(r)
        rgb = tuple(r.d[r.p : r.p + 4])
        r.p += 4
        full.append((i, name, title, rgb))
    dual_write("npcnames", [f"{i}\t{n.replace(chr(9), ' ')}\n" for i, n, t, c in full])
    titles = [
        f"{i}\t{t.replace(chr(9), ' ')}\t{c[0]}\t{c[1]}\t{c[2]}\n"
        for i, n, t, c in full
        if t
    ]
    dual_write("npctitles", titles)


def export_sysmsg() -> None:
    path = dat(f"SystemMsg-{LANG}.dat")
    d = l2dec.decrypt(path)
    r = ue2.Reader(d)
    count = r.i32()
    type_then_next = re.compile(rb"[\x02-\x14][a-z_]{1,19}\x00(?=.{4}\x01\x00\x00\x00)", re.S)
    rows = []
    for k in range(count):
        mid = r.i32()
        r.i32()
        text = ascf(r)
        r.i32()
        colour = d[r.p : r.p + 4]
        r.p += 4
        rows.append((mid, text, colour))
        if k == count - 1:
            break
        m = type_then_next.search(d, r.p)
        if not m:
            print(f"    sysmsg stopped at {k + 1}/{count}")
            break
        r.p = m.end()
    lines = []
    for mid, text, c in rows:
        t = text.replace("\t", " ").replace("\r", "").replace("\n", "\\n")
        lines.append(f"{mid}\t{t}\t{c[2]:02x}{c[1]:02x}{c[0]:02x}\n")
    dual_write("sysmsg", lines)
    # APK bundle fallback
    os.makedirs(APP_DATA, exist_ok=True)
    write_tsv(os.path.join(APP_DATA, "sysmsg.en.tsv"), lines)
    print(f"    also app/data/sysmsg.en.tsv ({len(lines)})")


def export_sysstrings() -> None:
    path = dat(f"SysString-{LANG}.dat")
    r = ue2.Reader(l2dec.decrypt(path))
    rows = []
    for _ in range(r.i32()):
        i = r.i32()
        rows.append((i, ascf(r).replace("\t", " ").replace("\n", " ")))
    dual_write("sysstrings", [f"{i}\t{t}\n" for i, t in rows])


def export_skillnames() -> None:
    path = dat(f"SkillName-{LANG}.dat")
    r = ue2.Reader(l2dec.decrypt(path))
    rows = []
    for _ in range(r.i32()):
        sid, level = r.i32(), r.i32()
        name, desc, add1, add2 = ascf(r), ascf(r), ascf(r), ascf(r)
        text = " ".join(t for t in (desc, add1, add2) if t and t != "none")
        text = text.replace("\t", " ").replace("\n", " ")
        rows.append(f"{sid}\t{level}\t{name}\t{text}\n")
    dual_write("skillnames", rows)


def export_itemicons() -> None:
    """Icon paths from Etc/Armor/Weapon grp (same shape finder as export_icons; works on GF CT2.3)."""
    import export_icons as ei

    merged: dict[int, str] = {}
    for fname in ("EtcItemgrp.dat", "Armorgrp.dat", "Weapongrp.dat"):
        try:
            path = dat(fname)
        except FileNotFoundError:
            print(f"  itemicons: missing {fname}")
            continue
        part = ei.item_icons(path)
        for iid, icon in part.items():
            merged.setdefault(iid, icon)
        print(f"    {fname}: {len(part)}")
    rows = [f"{i}\t{merged[i]}\n" for i in sorted(merged)]
    dual_write("itemicons", rows)


def export_skillicons() -> None:
    import export_icons as ei

    try:
        path = dat("Skillgrp.dat")
    except FileNotFoundError as e:
        print(f"  skillicons: SKIP ({e})")
        return
    # export_icons.skill_icons expects path
    try:
        m = ei.skill_icons(path)
    except Exception as e:
        print(f"  skillicons: FAIL {e}")
        return
    rows = [f"{sid}\t{icon}\n" for sid, icon in sorted(m.items())]
    dual_write("skillicons", rows)


def export_actions() -> None:
    try:
        path = dat(f"ActionName-{LANG}.dat")
    except FileNotFoundError as e:
        print(f"  actions: SKIP ({e})")
        return
    d = l2dec.decrypt(path)
    r = ue2.Reader(d)
    count = r.i32()
    rows = []
    try:
        for _ in range(count):
            _tag, action, _type, _cat = r.i32(), r.i32(), r.i32(), r.i32()
            for _ in range(r.idx()):
                r.i32()
            name, icon, _desc = ascf(r), ascf(r), ascf(r)
            n = r.i32()
            r.take(n)
            rows.append(f"{action}\t{name}\t{icon}\t{_cat}\n")
    except Exception as e:
        print(f"  actions: partial {len(rows)}/{count} ({e})")
    if rows:
        dual_write("actions", rows)


def main() -> int:
    print(f"GF catalog export")
    print(f"  SYS={SYS}")
    print(f"  LANG={LANG}")
    print(f"  OUT={OUT}")
    if not os.path.isdir(SYS):
        print(f"ERROR: system folder missing: {SYS}", file=sys.stderr)
        return 1
    export_itemnames()
    export_npcnames()
    export_sysmsg()
    export_sysstrings()
    export_skillnames()
    export_itemicons()
    export_skillicons()
    export_actions()
    print("done")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
