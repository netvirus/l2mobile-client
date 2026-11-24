"""Names for the client: NPC (NetPro2 npc.txt, else the server npcdata name) with the level, items (NetPro2 item.txt).

Usage: python -I export_names.py <L2Bot dir> <spec dir>
"""

import json
import os
import sys

bot_dir, out_dir = sys.argv[1], sys.argv[2]
interp = os.path.join(bot_dir, '..', 'NetPro2', 'config', 'scripts', 'interpreter')


def load(name):
    result = {}
    for line in open(os.path.join(interp, name), encoding='utf-8', errors='replace'):
        parts = line.rstrip('\r\n').split('\t')
        if len(parts) > 1 and parts[0].isdigit():
            result[int(parts[0])] = parts[1]
    return result


npcs = {int(k): v for k, v in json.load(open(os.path.join(bot_dir, 'l2bot', 'data', 'npcs.json'), encoding='utf-8')).items()}
names = load('npc.txt')
with open(os.path.join(out_dir, 'npcnames.tsv'), 'w', encoding='utf-8', newline='\n') as out:
    for npc_id in sorted(set(names) | set(npcs)):
        name = names.get(npc_id)
        if not name or name == 'not named in client':
            name = npcs.get(npc_id, {}).get('name', '')
        out.write('%d\t%s\t%d\n' % (npc_id, name.replace('\t', ' '), npcs.get(npc_id, {}).get('level', 0) or 0))
items = load('item.txt')
with open(os.path.join(out_dir, 'itemnames.tsv'), 'w', encoding='utf-8', newline='\n') as out:
    for item_id in sorted(items):
        out.write('%d\t%s\n' % (item_id, items[item_id].replace('\t', ' ')))
print('npcs', len(set(names) | set(npcs)), 'items', len(items))
