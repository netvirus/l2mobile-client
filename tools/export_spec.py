"""Exports the packet schema of the Python bot (protocol_god.json + protocol_fix.py) for the C# decoder.

The bot evaluates NetPro2 condition expressions with Python eval; C# gets them as interval sets instead. Every
expression is a comparison of `value` with integer constants, so it is exact to evaluate it at every constant and
between them. An expression that does not evaluate (it names other packets' fields) is never true, as in the bot.

Usage: python -I export_spec.py <L2Bot dir> <output json>
"""

import json
import re
import sys

bot_dir, out_path = sys.argv[1], sys.argv[2]
sys.path.insert(0, bot_dir)
from l2bot import protocol, protocol_fix  # noqa: E402  (protocol applies protocol_fix on import)

spec = protocol._SPEC
conditions = {}
expressions = dict(spec['conditions'])
expressions.update(protocol.BUILTIN_CONDITIONS)
for name, expr in expressions.items():
    function = protocol._CONDITIONS.get(name)
    numbers = sorted({int(n) for n in re.findall(r'-?\d+', expr)} | {0})
    points = []
    for n in numbers:
        points += [n - 1, n, n + 1]
    points = sorted(set(points))
    if function is None:
        conditions[name] = []
        continue
    try:
        function(0)
    except Exception:
        conditions[name] = []
        continue
    # Intervals [low, high] (inclusive, None = unbounded) where the condition holds.
    intervals = []
    # Every constant (and its neighbours) alone, and every gap between them as one interval: the comparisons are
    # constant inside a gap.
    probes = [(None, points[0] - 1)]
    for i, p in enumerate(points):
        probes.append((p, p))
        if i + 1 < len(points) and points[i + 1] > p + 1:
            probes.append((p + 1, points[i + 1] - 1))
    probes.append((points[-1] + 1, None))
    for low, high in probes:
        sample = low if low is not None else high
        if function(sample):
            if intervals and intervals[-1][1] is not None and low is not None and intervals[-1][1] + 1 >= low:
                intervals[-1][1] = high
            else:
                intervals.append([low, high])
    conditions[name] = intervals

out = {'conditions': conditions, 'server': spec['server'], 'client': spec['client']}
with open(out_path, 'w', encoding='utf-8') as f:
    json.dump(out, f, ensure_ascii=False, separators=(',', ':'))
print('server', len(spec['server']), 'client', len(spec['client']), 'conditions', len(conditions))
