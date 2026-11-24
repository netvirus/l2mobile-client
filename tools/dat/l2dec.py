"""Decrypts Lineage2Ver413 client .dat files (RSA blocks + zlib) to raw bytes."""
import sys, zlib
N = int('75b4d6de5c016544068a1acf125869f43d2e09fc55b8b1e289556daf9b8757635593446288b3653da1ce91c87bb1a5c18f16323495c55d7d72c0890a83f69bfd1fd9434eb1c02f3e4679edfa43309319070129c267c85604d87bb65bae205de3707af1d2108881abb567c3b3d069ae67c3a4c6a3aa93d26413d4c66094ae2039', 16)  # from l2.exe
E = 0x1d

def decrypt(path):
    data = open(path, 'rb').read()
    head = data[:28].decode('utf-16le')
    assert head == 'Lineage2Ver413', head
    body = data[28:]
    body = body[:len(body) - len(body) % 128]
    out = bytearray()
    for i in range(0, len(body), 128):
        m = pow(int.from_bytes(body[i:i + 128], 'big'), E, N).to_bytes(128, 'big')
        size = m[3]
        start = 128 - size - ((124 - size) % 4)
        out += m[start:start + size]
    total = int.from_bytes(out[:4], 'little')
    raw = zlib.decompress(bytes(out[4:]))
    assert len(raw) == total, (len(raw), total)
    return raw

if __name__ == '__main__':
    raw = decrypt(sys.argv[1])
    open(sys.argv[2], 'wb').write(raw)
    print(len(raw), 'bytes')
