#!/usr/bin/env python3
"""L2 GF .dat viewer — decrypt Lineage2Ver413 and browse ItemName / SystemMsg / NpcName / SysString / SkillName.

Usage:
  python gf_dat_viewer.py
  python gf_dat_viewer.py --sys "D:/L2GF/system"

Does not rewrite original .dat (export TSV only). For L2Mobile GF87 workflow.
"""
from __future__ import annotations

import argparse
import os
import re
import struct
import sys
import tkinter as tk
from tkinter import filedialog, messagebox, ttk

HERE = os.path.dirname(os.path.abspath(__file__))
DAT_TOOLS = os.path.normpath(os.path.join(HERE, "..", "dat"))
if DAT_TOOLS not in sys.path:
    sys.path.insert(0, DAT_TOOLS)

import l2dec  # noqa: E402
import ue2  # noqa: E402
from export_actions import ascf  # noqa: E402

DEFAULT_SYS = os.environ.get("L2_SYS", r"D:\L2GF\system")


def find_dat(sys_dir: str, name: str) -> str | None:
    want = name.lower()
    if not os.path.isdir(sys_dir):
        return None
    for fn in os.listdir(sys_dir):
        if fn.lower() == want:
            return os.path.join(sys_dir, fn)
    return None


def ustr(d: bytes, o: int):
    if o + 4 > len(d):
        return None, o
    k = struct.unpack_from("<i", d, o)[0]
    if k < 0 or k > 800 or k % 2 or o + 4 + k > len(d):
        return None, o
    t = d[o + 4 : o + 4 + k].decode("utf-16-le", "replace")
    if any(ord(c) < 32 for c in t):
        return None, o
    return t, o + 4 + k


def parse_itemname(path: str) -> list[tuple]:
    d = l2dec.decrypt(path)
    n = struct.unpack_from("<i", d, 0)[0]
    rows: dict[int, str] = {}
    o = 4

    def ok(s: str) -> bool:
        return any(c.isalpha() for c in s) and len(s) <= 200

    def score(s: str) -> int:
        return (1000 if any(c.isalpha() for c in s) else 0) + len(s)

    while o < len(d) - 8:
        i = struct.unpack_from("<i", d, o)[0]
        if not (0 < i < 2_000_000):
            o += 1
            continue
        name, p = ustr(d, o + 4)
        if not name or not ok(name):
            o += 1
            continue
        add, p2 = ustr(d, p)
        if add is None or (add and not ok(add)):
            o += 1
            continue
        full = name + (f" {add}" if add else "")
        if i not in rows or score(full) > score(rows[i]):
            rows[i] = full
        o = p2
        if len(rows) >= max(n * 3, 50000):
            break
    return [(i, rows[i], "") for i in sorted(rows)]


def parse_npcname(path: str) -> list[tuple]:
    r = ue2.Reader(l2dec.decrypt(path))
    out = []
    for _ in range(r.i32()):
        i = r.i32()
        name, title = ascf(r), ascf(r)
        r.p += 4
        out.append((i, name, title))
    return out


def parse_sysmsg(path: str) -> list[tuple]:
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
        hexcol = f"{colour[2]:02x}{colour[1]:02x}{colour[0]:02x}"
        rows.append((mid, text, hexcol))
        if k == count - 1:
            break
        m = type_then_next.search(d, r.p)
        if not m:
            break
        r.p = m.end()
    return rows


def parse_sysstring(path: str) -> list[tuple]:
    r = ue2.Reader(l2dec.decrypt(path))
    return [(r.i32(), ascf(r), "") for _ in range(r.i32())]


def parse_skillname(path: str) -> list[tuple]:
    r = ue2.Reader(l2dec.decrypt(path))
    out = []
    for _ in range(r.i32()):
        sid, level = r.i32(), r.i32()
        name = ascf(r)
        desc = ascf(r)
        ascf(r)
        ascf(r)
        out.append((sid, f"Lv{level} {name}", desc[:120]))
    return out


PARSERS = {
    "ItemName-e.dat": ("ID", "Nombre", "Extra", parse_itemname),
    "NpcName-e.dat": ("ID", "Nombre", "Título", parse_npcname),
    "SystemMsg-e.dat": ("ID", "Texto", "Color", parse_sysmsg),
    "SysString-e.dat": ("ID", "Texto", "", parse_sysstring),
    "SkillName-e.dat": ("ID", "Nombre", "Desc", parse_skillname),
}


class App(tk.Tk):
    def __init__(self, sys_dir: str):
        super().__init__()
        self.title("L2 GF .dat Viewer")
        self.geometry("980x640")
        self.sys_dir = tk.StringVar(value=sys_dir)
        self.rows: list[tuple] = []
        self._build()
        self.refresh_files()

    def _build(self):
        top = ttk.Frame(self, padding=6)
        top.pack(fill="x")
        ttk.Label(top, text="Carpeta system:").pack(side="left")
        ttk.Entry(top, textvariable=self.sys_dir, width=70).pack(side="left", padx=4)
        ttk.Button(top, text="…", width=3, command=self.pick_dir).pack(side="left")
        ttk.Button(top, text="Recargar lista", command=self.refresh_files).pack(side="left", padx=4)

        mid = ttk.Frame(self, padding=6)
        mid.pack(fill="x")
        ttk.Label(mid, text="Archivo:").pack(side="left")
        self.file_var = tk.StringVar()
        self.file_combo = ttk.Combobox(mid, textvariable=self.file_var, width=40, state="readonly")
        self.file_combo.pack(side="left", padx=4)
        ttk.Button(mid, text="Abrir / parsear", command=self.load_file).pack(side="left")
        ttk.Button(mid, text="Exportar TSV", command=self.export_tsv).pack(side="left", padx=4)
        ttk.Label(mid, text="Buscar:").pack(side="left", padx=(12, 0))
        self.search = tk.StringVar()
        ent = ttk.Entry(mid, textvariable=self.search, width=28)
        ent.pack(side="left", padx=4)
        ent.bind("<Return>", lambda e: self.apply_filter())
        ttk.Button(mid, text="Filtrar", command=self.apply_filter).pack(side="left")

        self.status = tk.StringVar(value="Elegí un .dat y Abrir.")
        ttk.Label(self, textvariable=self.status, padding=4).pack(fill="x")

        cols = ("c0", "c1", "c2")
        self.tree = ttk.Treeview(self, columns=cols, show="headings", selectmode="browse")
        for c, w in zip(cols, (80, 360, 420)):
            self.tree.heading(c, text=c)
            self.tree.column(c, width=w, anchor="w")
        sy = ttk.Scrollbar(self, orient="vertical", command=self.tree.yview)
        self.tree.configure(yscrollcommand=sy.set)
        self.tree.pack(side="left", fill="both", expand=True, padx=(6, 0), pady=6)
        sy.pack(side="right", fill="y", pady=6, padx=(0, 6))

        tip = ttk.Label(
            self,
            text="Solo lectura del .dat cifrado (Ver413). Para editar producción usá L2FileEdit CT2.3 sobre una copia.",
            padding=4,
        )
        tip.pack(fill="x")

    def pick_dir(self):
        d = filedialog.askdirectory(initialdir=self.sys_dir.get() or DEFAULT_SYS)
        if d:
            self.sys_dir.set(d)
            self.refresh_files()

    def refresh_files(self):
        sys_dir = self.sys_dir.get()
        found = []
        for name in PARSERS:
            if find_dat(sys_dir, name):
                found.append(name)
            # lowercase GF names
            low = name.lower()
            if low != name and find_dat(sys_dir, low) and name not in found:
                found.append(name)
        self.file_combo["values"] = found
        if found and not self.file_var.get():
            self.file_var.set(found[0])
        self.status.set(f"{len(found)} tablas reconocidas en {sys_dir}")

    def load_file(self):
        name = self.file_var.get()
        if not name or name not in PARSERS:
            messagebox.showwarning("GF Viewer", "Elegí un archivo de la lista.")
            return
        path = find_dat(self.sys_dir.get(), name) or find_dat(self.sys_dir.get(), name.lower())
        if not path:
            messagebox.showerror("GF Viewer", f"No está {name} en {self.sys_dir.get()}")
            return
        h0, h1, h2, parser = PARSERS[name]
        self.tree.heading("c0", text=h0 or "ID")
        self.tree.heading("c1", text=h1 or "Col1")
        self.tree.heading("c2", text=h2 or "Col2")
        try:
            head = open(path, "rb").read(28).decode("utf-16-le", "replace").strip("\0")
            self.rows = parser(path)
        except Exception as e:
            messagebox.showerror("GF Viewer", f"Error parseando:\n{e}")
            return
        self.status.set(f"{os.path.basename(path)} | header={head!r} | filas={len(self.rows)}")
        self.apply_filter()

    def apply_filter(self):
        q = self.search.get().strip().lower()
        self.tree.delete(*self.tree.get_children())
        n = 0
        for row in self.rows:
            a, b, c = (str(row[0]), str(row[1]) if len(row) > 1 else "", str(row[2]) if len(row) > 2 else "")
            if q and q not in a.lower() and q not in b.lower() and q not in c.lower():
                continue
            self.tree.insert("", "end", values=(a, b[:200], c[:200]))
            n += 1
            if n >= 20000:
                break
        self.status.set(self.status.get().split(" | mostrar")[0] + f" | mostrando {n}")

    def export_tsv(self):
        if not self.rows:
            messagebox.showinfo("GF Viewer", "No hay filas cargadas.")
            return
        path = filedialog.asksaveasfilename(defaultextension=".tsv", filetypes=[("TSV", "*.tsv")])
        if not path:
            return
        with open(path, "w", encoding="utf-8", newline="\n") as f:
            for row in self.rows:
                f.write("\t".join(str(x).replace("\t", " ").replace("\n", " ") for x in row) + "\n")
        messagebox.showinfo("GF Viewer", f"Exportado {len(self.rows)} filas → {path}")


def main():
    ap = argparse.ArgumentParser(description="L2 GF .dat viewer")
    ap.add_argument("--sys", default=DEFAULT_SYS, help="Carpeta system del cliente GF")
    args = ap.parse_args()
    app = App(args.sys)
    app.mainloop()


if __name__ == "__main__":
    main()
