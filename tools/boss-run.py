"""Goes through bosses one after the other in one started test game and records each with the ZenithFocus features off and on.

  python -X utf8 boss-run.py --profile near --tag BA --order on,off,off,on --list bosses.txt --out result.jsonl

--list has one name per line, as /stl bosses prints them (Mod/Name), and after it the updates before the first recording when
--warm is too short for it. Farm/fight, Farm/pile and Farm/loot are no bosses but a blood moon with LuiAFK's Ultimate Battler
(/stl farm), with the player on the ground. Mod/Name@place calls the boss
where it belongs (/stl spot), the row then has the place and what the game says about it.
A line "!subworld Mod/Name" or "!subworld exit" changes the world first, it holds for the lines after it;
a third word is where the player goes at once after the arrival (/stl move). Bosses that are in --out already are left out, so the same
line goes on after a crash. Every boss is called with the same difficulty, gear and flight, its life is held at --life percent.
Parts are counted in updates of the world, like in ab-run.ps1. After the recordings the features that can check themselves do
that for --verify updates in the same fight. A boss that does not stay at night is tried again at noon.
Exit codes: 0 done, 5 a subworld could not be entered or left, 3 the game does not answer any more, 4 --count bosses are done and more are left. After 3 and 4 start the game
again and run the same line. A boss that was running when the game went away is written down as that and not called again.
"""
import argparse, json, os, re, sys, time

# hit-opt-in belongs to hit-filter and changes no code, but without it hit-filter has to ask more often. "on" has it, as in a normal game.
FEATURES = ("hit-filter hit-opt-in hit-jump section-spread idle-outline arena-cull shadow-scan music-scan lumenyl-scan hidden-player hidden-player-hunt goozma-check "
            "old-duke-check boss-numbers map-icons dash-cooldowns colosseum-check entropy-shots segment-sprites clear-rain "
            "no-buffs fight-first fight-first-calamity fight-first-music fight-first-quests").split()
CHECKED = ("hit-filter hit-jump shadow-scan music-scan goozma-check old-duke-check boss-numbers map-icons dash-cooldowns colosseum-check entropy-shots no-buffs").split()
ap = argparse.ArgumentParser()
for name, default in dict(profile="near", tag="BA", order="on,off,off,on", list=None, out=None, difficulty="infernum", loadout="dog-magic", log=None, switch=None).items():
    ap.add_argument("--" + name, default=default)
for name, default in dict(warm=900, part=240, gap=200, verify=240, life=60, count=28).items():
    ap.add_argument("--" + name, type=int, default=default)
A = ap.parse_args()
# --switch a,b,c: only these change between off and on, everything else stays on. That shows what they add to the rest.
SWITCHED = A.switch.split(",") if A.switch else FEATURES
if not set(SWITCHED) <= set(FEATURES): sys.exit("unknown in --switch: " + ", ".join(set(SWITCHED) - set(FEATURES)))
ROOT = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), ".dev-save", A.profile)
CMD, REPLY = os.path.join(ROOT, "control", "cmd.txt"), os.path.join(ROOT, "control", "reply.json")


def send(commands, updates=0):
    """Runs the commands in the game, returns one result per command. updates: how long the waits in it take, in updates."""
    if os.path.exists(REPLY): os.remove(REPLY)
    with open(CMD + ".tmp", "w", encoding="utf-8") as f: f.write("\n".join(commands))
    os.replace(CMD + ".tmp", CMD)
    end = time.time() + 40 + updates / 60 * 8
    while time.time() < end:
        if os.path.exists(REPLY) and not os.path.exists(CMD):
            try: return json.load(open(REPLY, encoding="utf-8"))["results"]
            except (ValueError, PermissionError): pass
        time.sleep(0.1)
    print("** no answer from the game **", flush=True)
    sys.exit(3)


def text(result): return result.get("error") or " / ".join(result["replies"])


def states(result):
    """Feature -> True when it runs."""
    found = {}
    for line in result["replies"]:
        m = re.match(r"([a-z][a-z-]+)(?:: |：)(.+)$", line)
        if m and m[1] not in found: found[m[1]] = m[2] in ("Active", "啟用")
    return found


def switch(on, everything=False): return [f"/zenithfocus {'on' if on else 'off'} {f}" for f in (FEATURES if everything else SWITCHED)]


def log_size(): return os.path.getsize(A.log) if A.log else 0


def log_since(start):
    if not A.log: return []
    with open(A.log, "rb") as f:
        f.seek(start)
        return f.read().decode("utf-8", "replace").splitlines()


def present(status):
    if "血月農場" in status: return True, 0
    m = re.search(r"重叫 (\d+) 次|(\d+) (?:respawns|times)", status); return m and "不在場" not in status and "已停止" not in status, int(m[1] or m[2]) if m else -1


def call(boss, when, warm):
    farm = boss.startswith("Farm/")
    boss, _, spot = boss.partition("@")
    r = send(["/stl clear", "wait:20u", "/stl time " + when, "/stl difficulty " + A.difficulty, f"/stl set fly {0 if farm else 40}", "/stl loadout " + A.loadout] + ([f"/stl spot {spot}", "wait:120u"] if spot else []) + [
              f"/stl farm {boss[5:]}" if farm else f"/stl boss {boss} {A.life}", "mark", "/stlab threads on", f"wait:@{warm}u", "/stlab threads", "/stlab threads off", "/stl status", "status"], warm)
    here, again = present(text(r[-2]))
    return dict(here=bool(here), again=again, threads=text(r[-4])[:200], started=text(next(x for x in r if x["command"].startswith(("/stl boss", "/stl farm"))))[:120], place=next((l for x in r[-2:-1] for l in x["replies"] if l.startswith("地點")), ""), status=text(r[-2])[:900], npcs=r[-1]["status"]["npcs"])


def run(boss, warm):
    begin, size, row = time.time(), log_size(), dict(boss=boss.split("@")[0], spot=boss.partition("@")[2], tag=A.tag)
    for when in ("night", "noon"):
        row.update(call(boss, when, warm), when=when)
        if row["here"] and row["again"] == 0: break
    if not row["here"]:
        row["problem"] = "not here"
    elif not row["threads"].startswith("threads OK"):
        row["problem"] = "threads"
    else:
        order, commands, checks = A.order.split(","), [], []
        name = row["boss"].split("/")[1]
        for i, mode in enumerate(order):
            at = warm + A.gap + i * (A.part + A.gap)
            commands += switch(mode == "on") + ["wait:20u", "/zenithfocus status", f"wait:@{at}u", f"/stb start {A.tag}-{name}-{mode}{i + 1} {A.part}u", f"wait:@{at + A.part // 2}u", "status", f"wait:@{at + A.part + 5}u"]
        total = A.gap + len(order) * (A.part + A.gap) + A.verify
        commands += switch(True, True) + [f"/zenithfocus verify {f} on" for f in CHECKED] + ["wait:20u", "/zenithfocus status", f"wait:{A.verify}u", "/zenithfocus status"] + [f"/zenithfocus verify {f} off" for f in CHECKED] + ["wait:20u", "/zenithfocus status", "/stl status"]
        r = send(commands, total)
        asked = [x for x in r if x["command"] == "/zenithfocus status"]
        middle = [x["status"] for x in r if x["command"] == "status"]
        row["wrong"] = [f"part {i + 1} {mode}: {f}" for i, mode in enumerate(order) for f, active in states(asked[i]).items() if active != (mode == "on" if f in SWITCHED else f in FEATURES) and f != "null-probe"]
        row["wrong"] += [f"after: {f}" for f, active in states(asked[-1]).items() if f in FEATURES and not active]
        row["errors"] = [f"{x['command']}: {x['error']}" for x in r if x.get("error")]
        row["parts"] = [dict(mode=m, npcs=s["npcs"], projectiles=s["projectiles"], focused=s["focused"], paused=s["paused"]) for m, s in zip(order, middle)]
        row["disturbed"] = [i + 1 for i, s in enumerate(middle) if not s["focused"] or s["paused"]]
        # What the features did in this fight, in their own words.
        row["counters"] = [[l for l in x["replies"] if "累計" in l] for x in (asked[0], asked[-1])]
        # Numbers of the checks: what was compared in this fight, and what did not fit.
        def counts(x): return {m[1]: [int(n) for n in re.findall(r"驗證\D*(\d+)|(?:、驗證範圍|不符) (\d+)", l) for n in n if n] for l in x["replies"] if (m := re.match(r"([a-z-]+) 累計", l)) and "不符" in l}
        a, b = counts(asked[-3]), counts(asked[-2])
        row["checked"] = {f: [y - x for x, y in zip(a[f], b[f])] for f in b if f in a}
        row["misfit"] = {f: v[-1] for f, v in counts(asked[-1]).items() if v and v[-1]}
        row["again"], row["after"] = present(text(r[-1]))[1], text(r[-1])[:300]
    new = log_since(size)
    row["exceptions"] = [l[:220] for l in new if re.search(r"Exception|/ERROR\]|/FATAL\]|ZenithFocus\].*(turned off|mismatch)", l)][:6]
    row["seconds"] = round(time.time() - begin)
    return row


def change_world(name, move=None):
    said = text(send(["/stl clear", "/stl subworld " + name])[-1])
    print(name, "->", said[:120], flush=True)
    if not said.startswith("正在"): return False
    time.sleep(1)
    end = time.time() + 240
    while time.time() < end:
        r = send(["status"], 1800)
        if r[0].get("status", {}).get("in_world"):
            if move: print("  ", text(send(["/stl move " + move])[0]), flush=True)
            time.sleep(5)
            r = send(["/stl set fly 0", "wait:60u", "/stl status", "/stl clear"], 60)
            place = next((l for l in r[2]["replies"] if l.startswith("地點")), "")
            move = None if name == "exit" else move
            if (name.split("/")[-1] in place) != (name == "exit"): print("  now:", place, flush=True); return True
        time.sleep(0.5)
    print("** the world did not change **", flush=True)
    return False


NOW = A.out + ".now"
if os.path.exists(NOW):
    with open(A.out, "a", encoding="utf-8") as f: f.write(json.dumps(dict(boss=open(NOW, encoding="utf-8").read().split("@")[0], tag=A.tag, problem="the game went away", status="", again=0), ensure_ascii=False) + "\n")
    os.remove(NOW)
done = {json.loads(l)["boss"] for l in open(A.out, encoding="utf-8")} if os.path.exists(A.out) else set()
todo = [b for b in (l.split("#")[0].split() for l in open(A.list, encoding="utf-8")) if b and (b[0][0] == "!" or b[0].split("@")[0] not in done)]
for i, (boss, *warm) in enumerate(todo[:A.count]):
    if boss[0] == "!":
        if not change_world(*warm): sys.exit(5)
        continue
    # Written down first: a boss that takes the game with it must not be called again after the restart.
    with open(NOW, "w", encoding="utf-8") as f: f.write(boss)
    row = run(boss, int(warm[0]) if warm else A.warm)
    with open(A.out, "a", encoding="utf-8") as f: f.write(json.dumps(row, ensure_ascii=False) + "\n")
    os.remove(NOW)
    print(f"{i + 1}/{len(todo)} {time.strftime('%H:%M:%S')} {boss}: {row['seconds']} s, {row['when']}, called again {row['again']}, npcs {row['npcs']}, projectiles {[p['projectiles'] for p in row.get('parts', [])]}"
          + "".join(f" ** {k}: {str(row[k])[:200]} **" for k in ("problem", "wrong", "errors", "misfit", "disturbed", "exceptions") if row.get(k)), flush=True)
send(["/stl clear"])
sys.exit(4 if len(todo) > A.count else 0)
