"""Searches export names of all client packages by a regular expression: python find_names.py <regex>."""
import glob
import clients
from clients import SYS
import os
import re
import sys
from concurrent.futures import ProcessPoolExecutor

import ue2

PATTERN = re.compile(sys.argv[1] if len(sys.argv) > 1 else 'x', re.I)


def scan(f):
    out = []
    try:
        p = ue2.Package(f)
    except Exception:
        return out
    for e in p.exports:
        if PATTERN.search(e.name):
            out.append((os.path.basename(f), e.name, p.class_name(e)))
    return out


if __name__ == '__main__':
    files = [f for d in ('SysTextures', 'Textures', 'StaticMeshes', 'Animations', os.path.basename(SYS)) for f in glob.glob(f'{clients.CLIENT}/{d}/*.u*')]
    with ProcessPoolExecutor(10) as ex:
        for r in ex.map(scan, files):
            for x in r:
                print(*x, sep='\t')
