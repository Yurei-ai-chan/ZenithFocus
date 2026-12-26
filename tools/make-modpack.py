"""Puts the mods of the test profile into one frozen tModLoader mod pack: make-modpack.py <name> --log <client.log> --workshop <content/1281930> --out <folder>

The log says which version of each mod the last test really loaded. The pack gets exactly those files, so importing it does not
depend on what the Workshop has now. The mods that only measure are left out. Next to the pack: a list of versions, and a zip.
A name may only have a-z, A-Z, 0-9, _ . and -, or tModLoader does not show the pack.
"""
import argparse, hashlib, json, os, re, shutil, struct, sys, zipfile
sys.stdout.reconfigure(encoding="utf-8")
ap = argparse.ArgumentParser()
ap.add_argument("name"); ap.add_argument("--log", required=True); ap.add_argument("--workshop", required=True); ap.add_argument("--out", required=True)
ap.add_argument("--enabled", required=True, help="enabled.json of the test profile"); ap.add_argument("--dist", required=True); ap.add_argument("--tml", required=True)
A = ap.parse_args()
if not re.fullmatch(r"[A-Za-z0-9_.-]+", A.name): sys.exit("tModLoader does not accept this name")
ONLY_MEASURE = {"ZenithFocusBench", "ZenithFocusLab", "ZenithFocusLoad"}


def head(path):
    """Name, version and tModLoader version, as they stand in the file."""
    with open(path, "rb") as f:
        def text():
            n = shift = 0
            while True:
                b = f.read(1)[0]; n |= (b & 127) << shift; shift += 7
                if b < 128: return f.read(n).decode("utf-8")
        if f.read(4) != b"TMOD": raise ValueError(path)
        tml = text(); f.read(20 + 256 + 4)
        return text(), text(), tml


log = open(A.log, encoding="utf-8", errors="replace").read()
chosen = {m[1]: (m[2], m[3], m[4]) for m in re.finditer(r"Selected (\S+) (\S+) for tML (\S+) from (\w+)\.", log)}
wanted = [m for m in json.load(open(A.enabled, encoding="utf-8-sig")) if m not in ONLY_MEASURE]
files = {}
for item in os.listdir(A.workshop):
    for folder, _, names in os.walk(os.path.join(A.workshop, item)):
        for n in names:
            if n.endswith(".tmod"):
                path = os.path.join(folder, n); files.setdefault(head(path), (path, item))
pack = os.path.join(A.out, A.name); mods = os.path.join(pack, "Mods")
if os.path.exists(pack): sys.exit("there already: " + pack)
os.makedirs(mods); os.makedirs(os.path.join(pack, "ModConfigs"))
rows, ids = [], []
for name in sorted(wanted, key=str.lower):
    if name not in chosen: sys.exit("the log does not have " + name)
    version, tml, where = chosen[name]
    source, item = (os.path.join(A.dist, name + ".tmod"), "") if where == "Local" else files[name, version, tml]
    if head(source) != (name, version, tml): sys.exit(f"{name}: the file is {head(source)}, the test had {version} for {tml}")
    target = os.path.join(mods, name + ".tmod"); shutil.copyfile(source, target)
    sha = hashlib.sha256(open(target, "rb").read()).hexdigest()
    if sha != hashlib.sha256(open(source, "rb").read()).hexdigest(): sys.exit(name + ": copy differs")
    rows.append((name, version, tml, item, os.path.getsize(target), sha)); ids += [item] if item else []
json.dump([r[0] for r in rows], open(os.path.join(mods, "enabled.json"), "w", encoding="utf-8"), ensure_ascii=False, indent=2)
open(os.path.join(mods, "tmlversion.txt"), "w").write(A.tml)
open(os.path.join(mods, "install.txt"), "w").write("\n".join(ids) + "\n")
lines = [f"# {A.name}", "", f"tModLoader {A.tml}，{len(rows)} 個模組，{sum(r[4] for r in rows) / 2**20:,.0f} MB。版本和最後一次測試實際載入的相同。", "", "| 模組 | 版本 | 為哪個 tModLoader 建置 | 工作坊編號 | SHA-256 開頭 |", "|---|---|---|---|---|"]
lines += [f"| {n} | {v} | {t} | {i or '（本專案）'} | `{s[:12]}` |" for n, v, t, i, _, s in rows]
text = "\n".join(lines) + "\n"
for p in (os.path.join(pack, "VERSIONS.md"), os.path.join(A.out, A.name + "-VERSIONS.md")): open(p, "w", encoding="utf-8", newline="\n").write(text)
with zipfile.ZipFile(os.path.join(A.out, A.name + ".zip"), "w", zipfile.ZIP_STORED, allowZip64=True) as z:
    z.write(os.path.join(pack, "ModConfigs"), A.name + "/ModConfigs/")
    for folder, _, names in os.walk(pack):
        for n in names: p = os.path.join(folder, n); z.write(p, os.path.relpath(p, A.out).replace("\\", "/"))
print(len(rows), "mods,", f"{sum(r[4] for r in rows) / 2**20:,.0f} MB"); print("not in the pack, though subscribed:", ", ".join(sorted(set(chosen) - set(wanted) - ONLY_MEASURE)))
