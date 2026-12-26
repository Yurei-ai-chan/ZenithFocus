"""Results of boss-run.py: boss-report.py <bench folder> <result.jsonl> [more.jsonl ...]  -> one line per boss, slowest first.

Parts of the same boss are first averaged per launch and place of the fight, so that off and on weigh the same in every part of it.
"""
import csv, json, os, re, statistics as st, sys
from collections import defaultdict
sys.stdout.reconfigure(encoding="utf-8")
folder, rows = sys.argv[1], defaultdict(list)
for path in sys.argv[2:]:
    for line in open(path, encoding="utf-8"):
        r = json.loads(line)
        rows[r["boss"]].append(r)
names, found = os.listdir(folder), defaultdict(dict)
for n in names:
    m = re.search(r"-manual-(.+?)-(.+)-(off|on)(\d+)$", n)
    if m: found[m[1], m[2]][int(m[4])] = (m[3], n)


def read(name):
    R = list(csv.DictReader(open(os.path.join(folder, name, "frames.csv"), encoding="utf-8-sig")))
    g = lambda r, c: float(r.get(c) or 0)
    total, updates = sum(g(r, "interval_ms") for r in R), sum(g(r, "updates") for r in R)
    slices, t, n = [], 0, 0
    for r in R:
        t += g(r, "interval_ms"); n += 1
        if t >= 500: slices.append(1000 * n / t); t = n = 0
    return dict(fps=1000 * len(R) / total, update=sum(g(r, "update_ms") for r in R) / updates, draw=sum(g(r, "draw_ms") for r in R) / len(R), speed=updates / total * 1000 / 60, slices=slices, projectiles=st.mean(g(r, "projectiles") for r in R))


out, bad = [], []
for boss, runs in rows.items():
    side = dict(off=[], on=[])
    for r in runs:
        if r.get("problem"): bad.append((boss, r["problem"], r["status"][:160])); continue
        for part, (mode, name) in sorted(found.get((r["tag"], boss.split("/")[1]), {}).items()):
            side[mode].append(read(name))
    if not side["off"] or not side["on"]: continue
    mean = lambda k, c: st.mean(x[c] for x in side[k])
    low = lambda k: min(s for x in side[k] for s in x["slices"])
    share = lambda k: (lambda q: 100 * sum(v >= 59.5 for v in q) / len(q))([s for x in side[k] for s in x["slices"]])
    out.append(dict(boss=boss, n=len(runs), off=mean("off", "fps"), on=mean("on", "fps"), uo=mean("off", "update"), un=mean("on", "update"), do=mean("off", "draw"), dn=mean("on", "draw"), lo=low("off"), ln=low("on"),
                    so=share("off"), sn=share("on"), p=mean("on", "projectiles"), po=mean("off", "projectiles"), parts="/".join(f"{x['fps']:.0f}" for x in side["off"]) + " -> " + "/".join(f"{x['fps']:.0f}" for x in side["on"]),
                    again=max(r["again"] for r in runs), misfit=[r["misfit"] for r in runs if r.get("misfit")], wrong=[w for r in runs for w in r.get("wrong", [])], exceptions=sum(len(r.get("exceptions", [])) for r in runs)))
print(f"{'boss':42} runs  fps off -> on          update ms       drawing ms      lowest half s  >=60 %      projectiles  parts")
for r in sorted(out, key=lambda r: r["off"]):
    print(f"{r['boss']:42} {r['n']}  {r['off']:5.1f} -> {r['on']:5.1f} {100 * (r['on'] / r['off'] - 1):+4.0f}%  {r['uo']:5.2f} -> {r['un']:5.2f}  {r['do']:5.2f} -> {r['dn']:5.2f}  {r['lo']:3.0f} -> {r['ln']:3.0f}  {r['so']:3.0f} -> {r['sn']:3.0f}  {r['po']:4.0f}/{r['p']:4.0f}  {r['parts']}"
          + (f"  again {r['again']}" if r["again"] else "") + "".join(f"  ** {k} {r[k]} **" for k in ("misfit", "wrong", "exceptions") if r[k]))
if out:
    print(f"\n{len(out)} bosses. Below 60 fps off: {sum(r['off'] < 59.5 for r in out)}, on: {sum(r['on'] < 59.5 for r in out)}. Gain, middle of all: {st.median(100 * (r['on'] / r['off'] - 1) for r in out):+.0f} %; of those below 60 off: "
          + (f"{st.median(100 * (r['on'] / r['off'] - 1) for r in out if r['off'] < 59.5):+.0f} %" if any(r["off"] < 59.5 for r in out) else "-"))
total = defaultdict(int)
for runs in rows.values():
    for r in runs:
        for f, v in r.get("checked", {}).items(): total[f] += sum(v[:-1])
print("compared:", ", ".join(f"{f} {n:,}" for f, n in total.items()))
for b in bad: print("not measured:", *b)
