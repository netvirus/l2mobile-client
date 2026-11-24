"""Test vectors from the Python bot's crypto for the C# port (no secrets: fixed sample keys and data).

Usage: python -I make_vectors.py <L2Bot dir> <output json>
"""

import json
import sys

bot_dir, out_path = sys.argv[1], sys.argv[2]
sys.path.insert(0, bot_dir)
from l2bot import crypto, game  # noqa: E402

h = bytes.hex
sample = bytes(range(64))
key16 = bytes((i * 37 + 11) & 0xFF for i in range(16))

v = {}
v['initial_login_key'] = h(crypto.initial_login_key())
bf = crypto.Blowfish(crypto.initial_login_key())
v['bf_static_encrypt'] = h(bf.encrypt(sample))
bf2 = crypto.Blowfish(key16)
v['bf_key16'] = h(key16)
v['bf_dynamic_encrypt'] = h(bf2.encrypt(sample))
v['bf_dynamic_decrypt'] = h(bf2.decrypt(sample))
body = bytes((i * 7) & 0xFF for i in range(29))
v['checksum_body'] = h(body)
v['checksum_out'] = h(crypto.add_checksum(body))
v['init_plain'] = h(sample[:48])
v['init_decoded'] = h(crypto.decode_init(sample[:48]))
scrambled = bytes((i * 13 + 5) & 0xFF for i in range(128))
v['modulus_scrambled'] = h(scrambled)
modulus = crypto.unscramble_modulus(scrambled) | (1 << 1023) | 1
v['modulus'] = '%x' % crypto.unscramble_modulus(scrambled)
v['rsa_modulus'] = '%x' % modulus
block = bytearray(128)
block[0x5B] = 0x24
block[0x5E:0x5E + 4] = b'test'
v['rsa_block'] = h(bytes(block))
v['rsa_out'] = h(crypto.rsa_encrypt_raw(bytes(block), modulus))
gkey = bytes((0x10 + i) for i in range(8))
v['game_key'] = h(gkey)
c1, c2 = crypto.GameCipher(gkey), crypto.GameCipher(gkey)
packets = [bytes((i * 3 + j) & 0xFF for j in range(n)) for i, n in enumerate((5, 17, 1, 40))]
v['game_plain'] = [h(p) for p in packets]
v['game_encrypted'] = [h(c1.encrypt(p)) for p in packets]
v['game_decrypted'] = [h(c2.decrypt(bytes.fromhex(x))) for x in v['game_encrypted']]
v['client_key'] = h(game.CLIENT_KEY)
v['client_revision'] = game.CLIENT_REVISION
with open(out_path, 'w') as f:
    json.dump(v, f, indent=1)
print('vectors', len(v))
