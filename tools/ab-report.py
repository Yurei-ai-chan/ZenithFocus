"""Compares recordings of ab-run.ps1 part by part.

    python tools/ab-report.py [--base off] <recording folders ...>

Only the same part of the same fight is compared, because a fight gets lighter and heavier: part 1 with part 1 of the
other starts and so on, by the number at the end of the names. "cost" is the time of one update plus the time to draw one
frame. Enemies and projectiles are the mean of all frames. When a part has a different number of projectiles off and on,
the two did not record the same stretch of the fight, or the fight went another way.

Recordings with the empty global classes of ZenithFocusLoad are refused, because nobody has these when playing and they
make hit-filter look better than it is. Those made before ZenithFocusBench wrote this down only get a warning.
"""
import argparse
import csv
import json
import os
import re
import sys

MODES = 'none', 'off', 'on'
# A few more or less of them mean nothing in a quiet scene.
DIFFERENT_PERCENT, DIFFERENT_COUNT = 15, 5


def read(folder):
    with open(os.path.join(folder, 'frames.csv'), encoding='utf-8-sig') as file:
        rows = [{k: float(v or 0) for k, v in row.items() if k in ('updates', 'update_ms', 'draw_ms', 'total_ms', 'npcs', 'projectiles')} for row in csv.DictReader(file)]
    updates, times = sum(r['updates'] for r in rows), sorted(r['total_ms'] for r in rows)
    slowest = times[-max(1, len(times) // 100):]
    return {'cost': sum(r['update_ms'] for r in rows) / updates + sum(r['draw_ms'] for r in rows) / len(rows),
            'fps': 1000 * len(rows) / sum(times), 'low': 1000 * len(slowest) / sum(slowest),
            'speed': 100 * updates / 60 / (sum(times) / 1000), 'npcs': sum(r['npcs'] for r in rows) / len(rows),
            'projectiles': sum(r['projectiles'] for r in rows) / len(rows)}


def mean(items):
    return {key: sum(item[key] for item in items) / len(items) for key in items[0]}


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('folders', nargs='+')
    parser.add_argument('--base', choices=MODES, default='off')
    parser.add_argument('--load-globals', action='store_true', help='for the synthetic scenes, which are recorded with these classes on purpose')
    args = parser.parse_args()
    sys.stdout.reconfigure(encoding='utf-8')

    starts, mods, others, registered, silent, slow = {}, set(), set(), [], 0, []
    for folder in sorted(args.folders):
        match = re.search(r'-H([A-Z]+\d+)-([\w-]+?)-(none|off|on)(\d+)$', folder.rstrip('/\\'))
        if not match:
            continue
        starts.setdefault((match[2], match[1]), []).append((int(match[4]), match[3], folder))
        with open(os.path.join(folder, 'meta.json'), encoding='utf-8-sig') as file:
            meta = json.load(file)
        names = sorted(str(m.get('name') if isinstance(m, dict) else m) for m in meta['mods'])
        mods.add(', '.join(names))
        added = meta.get('added_by_our_test_mods')
        if added:
            others.add(tuple(meta['global_types_of_all_other_mods'].values()))
            if added['load_globals_registered']:
                registered.append(os.path.basename(folder.rstrip('/\\')))
        elif 'ZenithFocusLoad' in names:
            silent += 1
        load = meta.get('computer_load')
        if load and load['clock_mhz_base'] and min(load['clock_mhz_start'], load['clock_mhz_end']) < load['clock_mhz_base']:
            slow.append(100 * min(load['clock_mhz_start'], load['clock_mhz_end']) / load['clock_mhz_base'])
    if registered and not args.load_globals:
        sys.exit(f'STOPPED: {len(registered)} recordings were made with the empty global classes of ZenithFocusLoad, for example {registered[0]}. '
                 'They make hit-filter look better than it is. Record again without them, or use --load-globals if that was on purpose.')
    if silent:
        print(f'WARNING: {silent} recordings do not say whether ZenithFocusLoad had its 32 empty global classes registered. It did by default until '
              '2026-12-25, unless STL_GLOBALS=0 was set for the game, and then hit-filter looks better here than it is.')
    if slow:
        print(f'WARNING: the processor was held back in {len(slow)} of {sum(map(len, starts.values()))} recordings, down to {min(slow):.0f} % of its base clock. '
              'Look for a power saving mode, or heat. Times from these cannot be compared with others.')
    if len(mods) > 1:
        print(f'WARNING: recorded with {len(mods)} different mod lists, do not compare these')
    if len(others) > 1:
        print('WARNING: the other mods registered different numbers of global classes (NPC, projectile): ' + ', '.join(map(str, sorted(others))))

    for scene in sorted({scene for scene, _ in starts}):
        parts, different = {}, set()
        for (name, _), recordings in starts.items():
            if name == scene:
                for number, mode, folder in recordings:
                    parts.setdefault(number, {}).setdefault(mode, []).append(read(folder))
        print(f'\n{scene}, {sum(name == scene for name, _ in starts)} starts')
        for number, found in sorted(parts.items()):
            print(f'  part {number} | ' + ' | '.join('{} {cost:5.1f} ms {fps:3.0f} fps, lowest 1% {low:3.0f}, {npcs:3.0f} npcs, {projectiles:3.0f} proj (n={})'.format(
                mode, len(found[mode]), **mean(found[mode])) for mode in MODES if mode in found))
            for mode in MODES:
                if mode == args.base or mode not in found or args.base not in found:
                    continue
                old, new = (mean(found[m])['projectiles'] for m in (args.base, mode))
                if abs(new - old) > max(DIFFERENT_COUNT, old * DIFFERENT_PERCENT / 100):
                    different.add((number, mode))
                    print(f'  WARNING: part {number} has {old:.0f} projectiles {args.base} and {new:.0f} {mode}'
                          f'{f" ({100 * new / old - 100:+.0f} %)" if old else ""}. Do not compare this part')
        for mode in MODES:
            both = [number for number, found in sorted(parts.items()) if mode in found and args.base in found]
            if mode == args.base:
                continue
            alike = [number for number in both if (number, mode) not in different]
            for title, numbers in ('', both), (' with as many projectiles', alike if alike != both else []):
                if numbers:
                    compare(args.base, mode, title, [parts[number] for number in numbers])


def compare(base, mode, title, parts):
    old, new = (mean([mean(part[m]) for part in parts]) for m in (base, mode))
    print('  {} -> {}, {} parts{}: cost {:.1f} -> {:.1f} ms ({:+.0f}%), fps {:.0f} -> {:.0f} ({:+.0f}%), lowest 1% {:.0f} -> {:.0f}, speed {:.0f}% -> {:.0f}%'.format(
        base, mode, len(parts), title, old['cost'], new['cost'], 100 * new['cost'] / old['cost'] - 100,
        old['fps'], new['fps'], 100 * new['fps'] / old['fps'] - 100, old['low'], new['low'], old['speed'], new['speed']))


if __name__ == '__main__':
    main()
