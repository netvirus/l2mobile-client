"""Minimal reader for Lineage 2 (Unreal Engine 2, Lineage2Ver121) packages: names, imports, exports, properties."""
import os
import struct


def load_bytes(path):
    data = open(path, 'rb').read()
    head = data[:28].decode('utf-16le', 'replace')
    if head == 'Lineage2Ver121':
        key = sum(map(ord, os.path.basename(path).lower())) & 0xFF
        return bytes(b ^ key for b in data[28:])
    if head == 'Lineage2Ver111':
        return bytes(b ^ 0xAC for b in data[28:])
    return data


class Reader:
    def __init__(self, data, pos=0):
        self.d = data
        self.p = pos

    def u8(self):
        v = self.d[self.p]
        self.p += 1
        return v

    def i32(self):
        v = struct.unpack_from('<i', self.d, self.p)[0]
        self.p += 4
        return v

    def u16(self):
        v = struct.unpack_from('<H', self.d, self.p)[0]
        self.p += 2
        return v

    def f32(self):
        v = struct.unpack_from('<f', self.d, self.p)[0]
        self.p += 4
        return v

    def idx(self):
        b = self.u8()
        neg = b & 0x80
        v = b & 0x3F
        if b & 0x40:
            shift = 6
            while True:
                b = self.u8()
                v |= (b & 0x7F) << shift
                shift += 7
                if not b & 0x80:
                    break
        return -v if neg else v

    def fstring(self):
        n = self.idx()
        if n == 0:
            return ''
        if n < 0:
            s = self.d[self.p:self.p - n * 2].decode('utf-16le')
            self.p += -n * 2
        else:
            s = self.d[self.p:self.p + n].decode('latin-1')
            self.p += n
        return s.rstrip('\0')

    def take(self, n):
        v = self.d[self.p:self.p + n]
        self.p += n
        return v


class Export:
    __slots__ = ('index', 'cls', 'super', 'outer', 'name', 'flags', 'size', 'offset')


class Package:
    def __init__(self, path):
        self.path = path
        self.name = os.path.splitext(os.path.basename(path))[0]
        self.d = load_bytes(path)
        r = Reader(self.d)
        assert r.i32() & 0xFFFFFFFF == 0x9E2A83C1, path
        self.version = r.u16()
        self.licensee = r.u16()
        r.i32()  # package flags
        name_count, name_off = r.i32(), r.i32()
        export_count, export_off = r.i32(), r.i32()
        import_count, import_off = r.i32(), r.i32()
        r.p = name_off
        self.names = []
        for _ in range(name_count):
            self.names.append(r.fstring())
            r.i32()
        r.p = import_off
        self.imports = []
        for _ in range(import_count):
            cls_pkg = self.names[r.idx()]
            cls = self.names[r.idx()]
            outer = r.i32()
            name = self.names[r.idx()]
            self.imports.append((cls_pkg, cls, outer, name))
        r.p = export_off
        self.exports = []
        for i in range(export_count):
            e = Export()
            e.index = i
            e.cls = r.idx()
            e.super = r.idx()
            e.outer = r.i32()
            e.name = self.names[r.idx()]
            e.flags = r.i32()
            e.size = r.idx()
            e.offset = r.idx() if e.size > 0 else 0
            self.exports.append(e)

    def obj_name(self, ref):
        if ref == 0:
            return None
        if ref > 0:
            return self.exports[ref - 1].name
        return self.imports[-ref - 1][3]

    def obj_path(self, ref):
        """Full dotted path of an object reference: Package.Group.Name."""
        parts = []
        while ref:
            if ref > 0:
                e = self.exports[ref - 1]
                parts.append(e.name)
                ref = e.outer
                if not ref:
                    parts.append(self.name)
            else:
                imp = self.imports[-ref - 1]
                parts.append(imp[3])
                ref = imp[2]
        return '.'.join(reversed(parts))

    def class_name(self, e):
        return self.obj_name(e.cls) or 'Class'

    def of_class(self, cls):
        return [e for e in self.exports if self.class_name(e) == cls]

    def find(self, name, cls=None):
        for e in self.exports:
            if e.name == name and (cls is None or self.class_name(e) == cls):
                return e
        return None

    def props(self, e, start=None):
        """Parses the tagged property list of an export; returns (dict, reader positioned after it)."""
        r = Reader(self.d, e.offset if start is None else start)
        if start is None and e.flags & 0x02000000:  # RF_HasStack
            r.idx(); r.idx(); r.take(12); r.idx()
        return self._props(r), r

    STRUCT_SIZES = {'Vector': 12, 'Rotator': 12, 'Color': 4, 'Plane': 16, 'Coords': 48, 'Box': 25,
                    'Scale': 17, 'Range': 8, 'RangeVector': 24, 'Sphere': 16, 'Matrix': 64, 'Quat': 16}

    def _props(self, r):
        out = {}
        while True:
            name = self.names[r.idx()]
            if name == 'None':
                return out
            info = r.u8()
            ptype = info & 0x0F
            size_code = (info >> 4) & 7
            is_array = info & 0x80
            struct_name = None
            if ptype == 10:
                struct_name = self.names[r.idx()]
            size = {0: 1, 1: 2, 2: 4, 3: 12, 4: 16}.get(size_code)
            if size is None:
                size = {5: r.u8, 6: r.u16, 7: r.i32}[size_code]()
            array_index = 0
            if is_array and ptype != 3:
                b = r.u8()
                if b & 0x80:
                    if b & 0x40:
                        array_index = ((b & 0x3F) << 24) | (r.u8() << 16) | (r.u8() << 8) | r.u8()
                    else:
                        array_index = ((b & 0x7F) << 8) | r.u8()
                else:
                    array_index = b
            end = r.p + size
            value = self._value(r, ptype, size, struct_name, is_array)
            r.p = end
            key = name if array_index == 0 else f'{name}[{array_index}]'
            out[key] = value

    def _value(self, r, ptype, size, struct_name, is_array):
        if ptype == 1:
            return r.u8()
        if ptype == 2:
            return r.i32()
        if ptype == 3:
            return bool(is_array)
        if ptype == 4:
            return r.f32()
        if ptype == 5:
            return self.obj_path(r.idx())
        if ptype == 6:
            return self.names[r.idx()]
        if ptype == 10:
            native = self.STRUCT_SIZES.get(struct_name)
            if native is not None and size != native:
                return self._props(r)          # this package stores the struct as nested tagged properties
            if struct_name == 'Vector':
                return struct.unpack_from('<3f', r.d, r.p)
            if struct_name == 'Rotator':
                return struct.unpack_from('<3i', r.d, r.p)
            if struct_name == 'Color':
                return tuple(r.d[r.p:r.p + 4])
            if struct_name == 'Range':
                return {'Min': struct.unpack_from('<f', r.d, r.p)[0], 'Max': struct.unpack_from('<f', r.d, r.p + 4)[0]}
            if native is not None:
                return r.d[r.p:r.p + size]
            return self._props(r)
        if ptype == 13:
            return r.fstring()
        return r.d[r.p:r.p + size]


def struct_array(package, raw):
    """A dynamic array of structs stored as tagged properties: [dict, ...]."""
    r = Reader(raw)
    out = []
    try:
        for _ in range(r.idx()):
            out.append(package._props(r))
    except Exception:
        pass
    return out
