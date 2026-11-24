"""Scaleform GFx UI of the GoD client (SysTextures/ui1.ugx): a window's SWF and its image atlases.

A GFxFlash export is a (zlib compressed) SWF with GFx extension tags (1008 DefineSubImage: a rectangle of an atlas
image); the atlases are the `<name>_I<n>` exports (24 byte header, then RGBA 2048x1024). Gives the layout (named
placements), bitmap fills of shapes and the frames of sprites, enough to cut out the buttons and thumbnails.
"""
import struct
import zlib

from PIL import Image

import clients
import ue2

PKG = clients.CLIENT + '/SysTextures/ui1.ugx'


class _R:
    def __init__(self, b, p=0):
        self.b, self.p, self.bit = b, p, 0

    def u8(self):
        self.align()
        v = self.b[self.p]
        self.p += 1
        return v

    def u16(self):
        self.align()
        v = struct.unpack_from('<H', self.b, self.p)[0]
        self.p += 2
        return v

    def align(self):
        if self.bit:
            self.bit = 0
            self.p += 1

    def bits(self, n):
        v = 0
        for _ in range(n):
            v = (v << 1) | ((self.b[self.p] >> (7 - self.bit)) & 1)
            self.bit += 1
            if self.bit == 8:
                self.bit = 0
                self.p += 1
        return v

    def sbits(self, n):
        v = self.bits(n)
        return v - (1 << n) if n and v >> (n - 1) else v

    def rect(self):
        n = self.bits(5)
        for _ in range(4):
            self.sbits(n)
        self.align()

    def matrix(self):
        """(x, y) translation in pixels; scale and rotation are skipped."""
        if self.bits(1):
            n = self.bits(5)
            self.sbits(n), self.sbits(n)
        if self.bits(1):
            n = self.bits(5)
            self.sbits(n), self.sbits(n)
        n = self.bits(5)
        tx, ty = self.sbits(n) / 20, self.sbits(n) / 20
        self.align()
        return tx, ty


class Swf:
    def __init__(self, name='CharacterCreateMenuWnd', pkg=PKG):
        p = ue2.Package(pkg)
        ex = {e.name.lower(): e for e in p.exports}
        e = ex[name.lower()]
        raw = p.d[e.offset:e.offset + e.size]
        i = raw.find(b'CFX')
        body = zlib.decompress(raw[i + 8:])
        nbits = body[0] >> 3
        pos = (5 + 4 * nbits + 7) // 8 + 4
        self.tags = []
        while pos < len(body):
            h = struct.unpack_from('<H', body, pos)[0]
            pos += 2
            code, ln = h >> 6, h & 63
            if ln == 63:
                ln = struct.unpack_from('<I', body, pos)[0]
                pos += 4
            self.tags.append((code, body[pos:pos + ln]))
            pos += ln
        self.sub, self.shapes, self.names = {}, {}, {}
        for c, b in self.tags:
            if c == 1008:
                i_, base, x1, y1, x2, y2 = struct.unpack('<6H', b)
                self.sub[i_] = (base, x1, y1, x2, y2)
            elif c in (2, 22, 32, 83):
                self._shape(c, b)
            elif c == 56:
                n = struct.unpack_from('<H', b, 0)[0]
                q = 2
                for _ in range(n):
                    cid = struct.unpack_from('<H', b, q)[0]
                    q += 2
                    z = b.index(0, q)
                    self.names[cid] = b[q:z].decode('latin-1')
                    q = z + 1
        # the atlases: <name>_I1 (base 0) and <name>_I5 (base 1) in this window
        self.atlas = {}
        atlases = sorted((n for n in ex if n.startswith(name.lower() + '_i')), key=lambda n: int(n.rsplit('_i', 1)[1], 16))
        for k, n in enumerate(atlases):
            e = ex[n]
            data = p.d[e.offset + 24:e.offset + 24 + 8388608]
            self.atlas[k] = Image.frombytes('RGBA', (2048, 1024), data, 'raw', 'RGBA')
        self._frames = {}

    def _shape(self, code, b):
        """The bitmap fills of a shape: [(image id, x, y)]."""
        r = _R(b, 0)
        sid = r.u16()
        r.rect()
        if code == 83:
            r.rect()
            r.u8()
        cnt = r.u8()
        if cnt == 255:
            cnt = r.u16()
        bm = []
        for _ in range(cnt):
            t = r.u8()
            if t == 0:
                r.p += 4 if code >= 32 else 3
            elif t in (0x40, 0x41, 0x42, 0x43):
                bid = r.u16()
                x, y = r.matrix()
                bm.append((bid, x, y))
            else:
                break
        self.shapes[sid] = bm

    def crop(self, bid):
        base, x1, y1, x2, y2 = self.sub[bid]
        return self.atlas[base].crop((x1, y1, x2, y2))

    def frames(self, sid):
        """Display lists per frame of a sprite: [{depth: (char id, x, y)}]."""
        if sid in self._frames:
            return self._frames[sid]
        b = next((bb for c, bb in self.tags if c == 39 and struct.unpack_from('<H', bb, 0)[0] == sid), None)
        out = []
        if b is not None:
            p, dl = 4, {}
            while p < len(b):
                h = struct.unpack_from('<H', b, p)[0]
                p += 2
                code, ln = h >> 6, h & 63
                if ln == 63:
                    ln = struct.unpack_from('<I', b, p)[0]
                    p += 4
                body = b[p:p + ln]
                p += ln
                if code == 26:
                    fl = body[0]
                    q = 1
                    depth = struct.unpack_from('<H', body, q)[0]
                    q += 2
                    cid = None
                    if fl & 2:
                        cid = struct.unpack_from('<H', body, q)[0]
                        q += 2
                    m = _R(body, q).matrix() if fl & 4 else None
                    if cid is not None:
                        dl[depth] = [cid, m[0] if m else 0, m[1] if m else 0]
                    elif depth in dl and m:
                        dl[depth][1], dl[depth][2] = m
                elif code == 28:
                    dl.pop(struct.unpack_from('<H', body, 0)[0], None)
                elif code == 1:
                    out.append({d: tuple(v) for d, v in dl.items()})
                elif code == 0:
                    break
            if not out:
                out.append({d: tuple(v) for d, v in dl.items()})
        self._frames[sid] = out
        return out

    def render(self, cid, frame=0, depth=0):
        """(image id, x, y) of a character at a frame, back to front."""
        if cid in self.shapes:
            return [(bid, x, y) for bid, x, y in self.shapes[cid] if bid in self.sub]
        fr = self.frames(cid) if depth < 5 else []
        if not fr:
            return []
        out = []
        f = fr[min(frame, len(fr) - 1)]
        for d in sorted(f):
            ch, tx, ty = f[d]
            for bid, x, y in self.render(ch, 0, depth + 1):
                out.append((bid, x + tx, y + ty))
        return out

    def compose(self, items):
        if not items:
            return None
        box = []
        for bid, x, y in items:
            _, x1, y1, x2, y2 = self.sub[bid]
            box.append((x, y, x + x2 - x1, y + y2 - y1))
        minx, miny = min(a for a, _, _, _ in box), min(b for _, b, _, _ in box)
        maxx, maxy = max(c for _, _, c, _ in box), max(d for _, _, _, d in box)
        im = Image.new('RGBA', (max(1, int(round(maxx - minx))), max(1, int(round(maxy - miny)))), (0, 0, 0, 0))
        for bid, x, y in items:
            im.alpha_composite(self.crop(bid), (int(round(x - minx)), int(round(y - miny))))
        return im

    def symbol(self, name):
        return next(c for c, n in self.names.items() if n == name)

    def frame_image(self, name, frame):
        return self.compose(self.render(self.symbol(name), frame))

    def frame_count(self, name):
        return len(self.frames(self.symbol(name)))
