"""Decodes a capture of the Python bot (time, size, body per server packet) with the bot's decoder and writes one
canonical line per packet, for the C# decoder to compare against. Nothing of the content is printed.

Usage: python -I decode_capture.py <L2Bot dir> <capture.bin> <output.txt> [max packets]
"""

import struct
import sys

bot_dir, capture, out_path = sys.argv[1], sys.argv[2], sys.argv[3]
limit = int(sys.argv[4]) if len(sys.argv) > 4 else 20000
sys.path.insert(0, bot_dir)
from l2bot import protocol  # noqa: E402


def canon(v):
    if isinstance(v, dict):
        return '{' + ';'.join('%s=%s' % (k, canon(x)) for k, x in v.items()) + '}'
    if isinstance(v, list):
        return '[' + ','.join(canon(x) for x in v) + ']'
    if isinstance(v, (bytes, bytearray)):
        return v.hex()
    if isinstance(v, float):
        return '%.6f' % v
    return str(v).replace('\\', '\\\\').replace('\n', '\\n').replace('\r', '\\r')


data = open(capture, 'rb').read()
pos = n = 0
with open(out_path, 'w', encoding='utf-8', newline='\n') as out:
    while pos + 10 <= len(data) and n < limit:
        size = struct.unpack_from('<H', data, pos + 8)[0]
        body = data[pos + 10:pos + 10 + size]
        pos += 10 + size
        if len(body) < size:
            break
        p = protocol.decode(body)
        out.write('%s|%s|%d|%d|%s\n' % (p.name, int(p.ok), p.consumed, len(body), canon(p.fields) if p.ok else ''))
        n += 1
print('packets', n)
