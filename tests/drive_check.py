"""
Drives fixed routes with Assisted Driving, records every frame with `yesla trace` and turns the files into numbers.

    pwsh -File Workspace/tools/session/session.ps1 -Build <worktree> -Check <this file>
    python drive_check.py --slot mptest2 --label before --only turns,parked

Legs: turns (start to a parking space), tight (three starts beside a lamp), police (a traffic stop on the way), madmax
(turns with that profile), summon (the empty car comes to a player far away), stays (somebody who never moves aside), long (across town), parked (a car stands in the lane), person (someone stands on
the road, then leaves), juice (what the car says in all languages, its tones, its nod, the greeting), takeover (steering ends the drive, engaging without a destination is refused).
Writes tests/out/<label>-<leg>.csv, <label>.json with all numbers and screenshots. PASS or FAIL per check, exit 1 on FAIL.
`--compare before.json` prints both runs side by side. Needs a Debug build of Yesla and a loaded save.
"""
import argparse
import csv
import glob
import json
import math
import os
import re
import shutil
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "out")
for up in (HERE, os.path.dirname(HERE), os.path.dirname(os.path.dirname(HERE))):
    if os.path.isfile(os.path.join(up, "Workspace", "tools", "bridge", "s1.py")):
        sys.path.insert(0, os.path.join(up, "Workspace", "tools", "bridge"))
from s1 import Game  # noqa: E402

START = (40.0, 1.0, 5.0)
APP = "yesla"
MEDICAL = (120.0, 0.0, 57.0)
# At rest in the lane: x y z yaw. EAST is a straight of 35 m before the first bend, NORTH ends at a traffic light.
EAST = "50 0.8 9.5 90"
NORTH = "33 0.8 15 0"
ELSEWHERE = "-18 0.8 62 0"
# Off the road between three trees, a hand's breadth beside one trunk, facing away from the lane: x y z yaw.
TIGHT = "40.74 0.9 4.45 201.3"
LEGS = ["turns", "long", "parked", "wreck", "person", "stays", "tight", "police", "madmax", "summon", "takeover", "texts", "ui", "juice", "car", "clip"]
# Seams of the bridge and the road touch the underbody; they are counted apart from real collisions.
GROUND = re.compile(r"Road|Terrain|bridge|SideWalk", re.I)


def load(path):
    rows = []
    with open(path, encoding="utf-8") as handle:
        for raw in csv.DictReader(handle):
            row = {}
            for k, v in raw.items():
                try:
                    row[k] = float(v)
                except (TypeError, ValueError):
                    row[k] = v
            rows.append(row)
    return rows


def numbers(rows):
    """The key figures of one drive."""
    touches = [r for r in rows if r["hit"] and not GROUND.search(r["hit"])]
    # Somebody who walks against the standing car is no collision of the driver's; it is counted on its own.
    hits = [r for r in touches if abs(r["kmh"]) > 0.5 or r["hitms"] > 1]
    scrapes = sum(1 for r in rows if r["hit"] and GROUND.search(r["hit"]))
    all_frames = [r for r in rows if not r["hit"] and r["state"] in ("Driving", "Parking")]
    f = [r for r in all_frames if r["state"] == "Driving"]
    if len(f) < 10:
        return {"frames": len(f)}
    secs = sum(r["dt"] for r in f)
    metres = sum(math.dist((a["x"], a["z"]), (b["x"], b["z"])) for a, b in zip(f, f[1:]))
    # Reversals: the wheels swing back by more than 3 degrees after a turning point, while the car rolls.
    reversals, extreme, direction = 0, f[0]["wheels"], 0
    for r in f:
        w = r["wheels"]
        if direction >= 0 and w < extreme - 3:
            reversals += direction != 0
            direction, extreme = -1, w
        elif direction <= 0 and w > extreme + 3:
            reversals += direction != 0
            direction, extreme = 1, w
        elif (direction >= 0 and w > extreme) or (direction <= 0 and w < extreme):
            extreme = w
    # Longitudinal acceleration over 0.3 s windows, without the noise of single frames.
    accel, j = [], 0
    for i, r in enumerate(f):
        while r["t"] - f[j]["t"] > 0.3:
            j += 1
        if r["t"] - f[j]["t"] > 0.2:
            accel.append((r["kmh"] - f[j]["kmh"]) / 3.6 / (r["t"] - f[j]["t"]))
    pedal, last = 0, 0
    for r in f:
        now = 1 if r["throttle"] > 0.05 else -1 if r["throttle"] < -0.05 else last
        pedal += last != 0 and now != last
        last = now
    stops, stopped, since = [], 0.0, None
    for r in f:
        if abs(r["kmh"]) < 1.0:
            stopped += r["dt"]
            since = r["t"] if since is None else since
        elif since is not None:
            if r["t"] - since > 1.0:
                stops.append(r["t"] - since)
            since = None
    if since is not None and f[-1]["t"] - since > 1.0:
        stops.append(f[-1]["t"] - since)
    jumps = sum(1 for a, b in zip(f, f[1:]) if math.dist((a["x"], a["z"]), (b["x"], b["z"])) > 4.0)
    cte = [abs(r["cte"]) for r in f]
    mins = secs / 60.0
    out = {
        "seconds": secs, "metres": metres, "avg_kmh": metres / secs * 3.6, "max_kmh": max(r["kmh"] for r in f),
        "cte_rms": math.sqrt(sum(c * c for c in cte) / len(cte)), "cte_max": max(cte),
        "steer_reversals_per_min": reversals / mins, "pedal_flips_per_min": pedal / mins,
        "hardest_brake": min(accel or [0]), "hardest_accel": max(accel or [0]),
        "stops": len(stops), "longest_stop": max(stops or [0]), "stopped_s": stopped,
        "walk_s": sum(r["dt"] for r in f if r["walk"] > 0), "teleports": jumps,
        "scrapes": scrapes, "walked_into": len(touches) - len(hits), "hits": len(hits), "hardest_hit_ms": max([r["hitms"] for r in hits] or [0]),
        "hit_what": sorted({r["hit"] for r in hits})[:6],
        "longest_frame": max(r["dt"] for r in f), "park_s": sum(r["dt"] for r in all_frames if r["state"] == "Parking"), "fps": len(f) / secs,
        "manoeuvres": {}, "reasons": {},
    }
    for r in f:
        out["manoeuvres"][r["manoeuvre"]] = out["manoeuvres"].get(r["manoeuvre"], 0) + r["dt"]
        why = re.sub(r"[-\d.]+", "#", r["why"])[:40]
        out["reasons"][why] = out["reasons"].get(why, 0) + r["dt"]
    return {k: (round(v, 2) if isinstance(v, float) else {a: round(b, 1) for a, b in v.items()} if isinstance(v, dict) else v) for k, v in out.items()}


class Drive:
    def __init__(self, slot, label):
        for stream in (sys.stdout, sys.stderr):
            stream.reconfigure(encoding="utf-8", errors="replace")
        self.g, self.label, self.results, self.data, self.pose = Game(slot), label, [], {}, EAST
        os.makedirs(OUT, exist_ok=True)

    def check(self, name, ok, detail=""):
        self.results.append((name, bool(ok), detail))
        print("%s  %s  - %s" % ("PASS" if ok else "FAIL", name, detail), flush=True)
        return ok

    def say(self, command, settle=700):
        answer = self.g.run("yesla " + command, settle_ms=settle, max_wait_ms=9000)
        body = (answer.get("result") or answer) if isinstance(answer, dict) else {}
        text = [l.get("text", "") for l in body.get("lines", [])]
        text = [l for l in text if re.match(r"\[(Yesla|Autopilot|Driver|Chassis|Summon)\]", l)]
        print("  > yesla %s\n%s" % (command, "\n".join("      " + l[:260] for l in text[-6:])), flush=True)
        return "\n".join(text)

    def on_route(self, command, done):
        """The route is searched over a few frames after engaging; repeats the command until it is there."""
        for _ in range(6):
            if done in self.say(command, 300):
                return True
        return self.check(command + " took effect", False, "no route within 6 tries")

    def panel(self, name):
        """The visualisation's own picture at the size it is drawn in."""
        path = os.path.abspath(os.path.join(OUT, "%s-%s-panel.png" % (self.label, name)))
        said = self.say("viz save " + path, 400)
        if not os.path.isfile(path):
            print("  no panel picture for %s: %s" % (name, said[-200:]), flush=True)

    def viz(self, mark):
        """What the visualisation cost since `mark`, from the line it logs every 30 s."""
        print("\n== viz", flush=True)
        found = re.findall(r"\[Viz\] (\d+) picture\(s\), (\d+) a second, average ([\d.]+) ms, most ([\d.]+) ms.*", self.tail(mark))
        rows = sorted((float(ms), int(rate), float(most)) for n, rate, ms, most in found if int(n) > 100)
        if not self.check("viz: reports its cost", rows, "%d line(s)" % len(rows)):
            return
        ms, rate = rows[len(rows) // 2][0], sorted(r[1] for r in rows)[len(rows) // 2]
        self.data["viz"] = {"ms": ms, "ms_worst_window": rows[-1][0], "per_second": rate}
        self.check("viz: costs at most 3 ms a picture", ms <= 3, "median %.2f ms, worst half minute %.2f ms" % (ms, rows[-1][0]))
        self.check("viz: at least 28 pictures a second in a game held to 30", rate >= 28, "%d a second" % rate)
        said = self.tail(mark)
        self.check("viz: logs no failure", not re.search(r"\[Viz\].*(failed|could not|missing)", said), "")

    def closeups(self):
        """The car beside a vanilla one, close and from the middle distance, by day and by night."""
        print("\n== car", flush=True)
        self.say("place " + ELSEWHERE, 1500)
        self.say("put shitbox at -18 0.8 54.5 0", 1500)
        # From the driver's seat the game holds the camera behind the car, whatever the camera tool asks for.
        self.say("exit", 1500)
        views = {"front": (-15.2, 1.5, 67.2), "side": (-13.2, 1.5, 62.5), "rear": (-15.4, 1.9, 56.8), "top": (-15.6, 4.6, 59.5),
                 "middle": (-11, 2.4, 76), "far": (-9, 3, 88)}
        for hour in ("1200", "2300"):
            self.cam(["time", hour])
            time.sleep(2)
            for name, eye in views.items():
                self.cam(["cam", "shot", "--eye"] + [str(v) for v in eye] + ["--target", "-18", "0.7", "62", "--sight", "off", "--hud", "hide", "--settle", "12"], "car-%s-%s" % (hour, name))
        self.say("enter", 2500)
        self.say("put off", 200)

    def clip(self, dest):
        """Saves the frames of one drive around the first corner; they become a film outside of the game."""
        print("\n== clip", flush=True)
        self.say("place " + EAST, 1500)
        self.say(dest)
        self.say("trace start clip", 200)
        self.say("engage", 5000)
        self.say("frames 120", 500)
        time.sleep(30)
        self.stop_trace("clip")
        frames = os.path.join(self.g.root, "UserData", "YeslaFrames")
        kept = os.path.join(OUT, self.label + "-frames")
        self.check("clip: saves its frames", os.path.isdir(frames), frames)
        if os.path.isdir(frames):
            shutil.copytree(frames, kept, dirs_exist_ok=True)

    def cam(self, args, name=None):
        """One call of the workspace's camera tools; with a name the picture is kept under it."""
        done = subprocess.run([sys.executable, sys.modules["s1"].__file__, "--slot", os.environ.get("S1_SLOT", "")] + args, capture_output=True, text=True, encoding="utf-8", errors="replace")
        found = re.search(r'"path": "([^"]+\.png)"', done.stdout)
        if done.returncode or (name and not found):
            self.check("car: takes the picture %s" % (name or " ".join(args)), False, (done.stderr or done.stdout)[-200:])
        elif name:
            shutil.copyfile(found.group(1).replace("\\\\", "\\"), os.path.join(OUT, "%s-%s.png" % (self.label, name)))
            self.check("car: takes the picture " + name, True, "")

    def shot(self, name):
        # A lean game loads its full textures for the picture, which can hold it up for many seconds.
        begun = time.time()
        try:
            path = self.g.world("screenshot", timeout_ms=60000).get("result", {}).get("path") or self.g.newest_shot()
        except TimeoutError as e:
            print("  no screenshot for %s: %s" % (name, e), flush=True)
            return
        if time.time() - begun > 3:
            print("  the picture %s took %.0f s" % (name, time.time() - begun), flush=True)
        if path and os.path.isfile(path):
            shutil.copyfile(path, os.path.join(OUT, "%s-%s.png" % (self.label, name)))
        else:
            print("  no screenshot for " + name, flush=True)

    def seat(self):
        self.say("phone close", 1500)
        self.say("tp %s %s %s" % START, 2500)
        self.say("spawn yesla_model3 5", 3500)
        self.say("enter", 2500)
        self.say("place " + EAST, 2000)
        m = re.search(r"pos=\((-?[\d.]+), (-?[\d.]+), (-?[\d.]+)\)", self.say("diag"))
        self.shot("start")
        self.check("sits in a Yesla on the road", m, m.group(0) if m else "no pose")
        return bool(m)

    def stop_trace(self, leg):
        m = re.search(r"wrote .* to (.+\.csv)", self.say("trace stop", 700))
        if not m:
            raise RuntimeError("trace did not write a file")
        dest = os.path.join(OUT, "%s-%s.csv" % (self.label, leg))
        shutil.copyfile(m.group(1).strip(), dest)
        return dest

    def calm(self):
        """Waits until the game runs evenly: right after loading it stutters, and that measures the machine."""
        for _ in range(20):
            self.say("trace start calm", 200)
            time.sleep(4)
            dts = sorted(r["dt"] for r in load(self.stop_trace("calm")) if not r["hit"])
            if dts and dts[len(dts) // 2] < 0.045 and dts[int(len(dts) * 0.95)] < 0.09:
                print("  the game runs evenly: median %.0f ms" % (dts[len(dts) // 2] * 1000), flush=True)
                return
        self.check("the game runs evenly", False, "still stutters")

    def drive(self, leg, place, dest, limit, after=None, shots=()):
        """One drive to `dest`; `after` runs once the route is known, `shots` are the seconds to take pictures at."""
        print("\n== " + leg, flush=True)
        if place:
            self.say("place " + place, 1500)
        self.say(dest)
        if leg == "tight1":
            self.say("map", 400)
        mark = self.mark()
        self.say("trace start " + leg, 200)
        engaged = self.say("engage", 1200)
        if not self.check(leg + ": engages", "engaged." in engaged, engaged[-200:]):
            self.stop_trace(leg)
            return None
        if after:
            after(self)
        begun, shots, end = time.time(), list(shots), "still driving after %d s" % limit
        while time.time() - begun < limit:
            time.sleep(2)
            if shots and time.time() - begun > shots[0]:
                name = "%s-%ds" % (leg, shots.pop(0))
                self.panel(name)
                self.shot(name)
                continue
            state = self.g.run("yesla state", settle_ms=150, max_wait_ms=5000)
            m = re.search(r"state=(\w+).*?last=(.*?)(?: driver=|\"|$)", json.dumps(state))
            now = m and m.group(1)
            if now not in ("Driving", "Parking", None):
                end = "%s: %s" % (now, m.group(2) or "")
                break
        else:
            self.say("stop")
        self.shot(leg + "-end")
        n = numbers(load(self.stop_trace(leg)))
        n["end"] = end
        self.data[leg] = n
        print("  " + json.dumps(n, ensure_ascii=False), flush=True)
        self.check(leg + ": arrives", end.startswith("Arrived"), end)
        if n.get("frames") is None:
            self.check(leg + ": hits nothing", n["hits"] == 0, "%d hits, hardest %.1f m/s, %s" % (n["hits"], n["hardest_hit_ms"], n["hit_what"]))
            self.check(leg + ": keeps to its line", n["cte_max"] <= 0.6 and n["cte_rms"] <= 0.25, "rms %.2f m, worst %.2f m" % (n["cte_rms"], n["cte_max"]))
            self.check(leg + ": steers calmly", n["steer_reversals_per_min"] <= 10, "%.0f reversals a minute" % n["steer_reversals_per_min"])
            self.check(leg + ": pedal is calm", n["pedal_flips_per_min"] <= 8, "%.0f changes between power and brake a minute" % n["pedal_flips_per_min"])
            self.check(leg + ": brakes softly", n["hardest_brake"] > -3.5 or leg == "madmax", "%.1f m/s2" % n["hardest_brake"])
            self.check(leg + ": stays off the pavement", n["walk_s"] < 0.5, "%.1f s" % n["walk_s"])
            self.check(leg + ": keeps to red lights", "over a red light" not in self.tail(mark), "")
            self.check(leg + ": parks quickly", n["park_s"] < 25, "%.0f s" % n["park_s"])
            self.check(leg + ": is never teleported", n["teleports"] == 0, n["teleports"])
        return n

    def mark(self):
        return os.path.getsize(self.g.log_path())

    def tail(self, mark):
        with open(self.g.log_path(), "rb") as handle:
            handle.seek(mark)
            return handle.read().decode("utf-8", "replace")

    def police(self, rig):
        """An officer wants to search the car while it drives at full speed."""
        begun = time.time()
        while time.time() - begun < 60:
            m = re.search(r"driver=\[Road cruising, (\d+) of", json.dumps(self.g.run("yesla state", settle_ms=150, max_wait_ms=5000)))
            if m and int(m.group(1)) >= 15:
                break
            time.sleep(0.5)
        said = str(self.g.run("chassis stop start", settle_ms=500, max_wait_ms=6000))
        print("  " + said[:600], flush=True)
        time.sleep(5)
        self.shot("police-stopped")

    def summon(self):
        """The empty car drives a long way to a player who stands far off; it must stay awake and arrive."""
        print("\n== summon", flush=True)
        self.say("place " + ELSEWHERE, 1500)
        mark = self.mark()
        self.say("trace start summon", 200)
        self.say("exit", 1500)
        self.say("tp 105 1 50", 2500)
        self.say("summon", 1500)
        begun = time.time()
        while time.time() - begun < 200:
            time.sleep(3)
            m = re.search(r"\[Summon\] my .*: (Arrived|Failed|Off)(.*)", self.tail(mark))
            if m:
                break
        self.shot("summon-end")
        n = numbers(load(self.stop_trace("summon")))
        self.data["summon"] = n
        print("  " + json.dumps(n, ensure_ascii=False), flush=True)
        said = self.tail(mark)
        self.check("summon: comes with its lights on", "headlights on" in said, "")
        self.check("summon: hums with nobody inside", "hums with nobody inside" in said, "")
        self.check("summon: arrives", m and m.group(1) == "Arrived", m.group(0) if m else "still coming after 200 s")
        self.check("summon: hits nothing", n.get("hits", 1) == 0, n.get("hit_what"))
        self.say("enter", 2500)

    def takeover(self):
        print("\n== takeover", flush=True)
        self.say("place " + self.pose, 1500)
        self.say("clear")
        said = self.say("engage", 1000)
        self.shot("takeover-refused")
        self.check("takeover: refused without a destination", "cannot engage" in said, said[-160:])
        for name, on, off in (("steering", "steer 1", "steer 0"), ("brake", "throttle -1", "throttle 0")):
            self.say("place " + self.pose, 1500)
            self.say("go %s %s %s" % MEDICAL)
            self.say("engage", 5000)
            self.say(on, 700)
            state = self.say("state", 300)
            self.say(off, 300)
            self.check("takeover: %s hands the car back" % name, "state=Driving" not in state, state[-200:])
            self.say("stop", 1500)


    def texts(self):
        """Refusals reach the player in their language: from the phone page and from the host of a summon."""
        print("\n== texts", flush=True)
        self.say("lang de", 2500)
        self.say("clear")
        for call, arg, want in (("yesla.engage", "", "Kein Ziel."), ("yesla.goto", "", "Sende zuerst ein Ziel."),
                                ("yesla.send.place", "nowhere", "Diesen Ort gibt es nicht mehr."), ("yesla.lid", "roof", "Unbekannte Klappe.")):
            got = self.g.eval(APP, "s1.call('%s', '%s')" % (call, arg))
            self.check("texts: %s refuses in German" % call, got == "error:" + want, got)
        self.say("summon", 1500)
        # The status is cleared at once while someone sits in the car, so the log is the place to look.
        line = str(self.g.log("[Summon] my ", 5))
        self.check("texts: the host's refusal arrives in German", "Jemand sitzt im Auto." in line, line[-200:])
        self.shot("texts-hud-de")
        self.say("lang en", 1500)

    def juice(self):
        """What the car says, plays and shows on its own."""
        print("\n== juice", flush=True)
        self.say("place " + EAST, 1500)
        self.say("viz hud", 1000)
        for code in ("en", "de", "es", "fr", "it", "ja", "pt", "zh"):
            self.say("lang " + code, 1500)
            m = re.search(r"(\d+) lines, (\d+) as in English, (\d+) too long(.*)", self.say("say check", 500))
            self.check("juice: all lines fit in " + code, m and m.group(3) == "0", m.group(0)[:300] if m else "no answer")
            if m and code != "en":
                self.check("juice: all lines are translated to " + code, m.group(2) == "0", m.group(0)[:80])
            self.say("say cruise 3", 600)
            self.shot("juice-line-" + code)
        self.say("say rating 1", 600)
        self.shot("juice-stars-zh")
        self.say("lang de", 1500)
        self.say("say rating 1", 600)
        self.shot("juice-stars-de")
        self.say("lang en", 1500)
        for tone in ("tone_engage", "tone_arrive", "tone_handback"):
            self.check("juice: plays " + tone, tone + " played" in self.say("sound play " + tone, 900), "")
        mark = self.mark()
        self.say("go %s %s %s" % MEDICAL)
        self.say("engage", 300)
        self.shot("juice-engage")
        nods = []
        for _ in range(16):
            m = re.search(r"nod (-?[\d.,]+) deg", self.say("parts", 150))
            if m:
                nods.append(float(m.group(1).replace(",", ".")))
        self.check("juice: the body nods with the pedals", nods and max(nods) - min(nods) > 0.3, "%s degrees" % nods)
        self.say("steer 1", 500)
        self.say("steer 0", 300)
        self.shot("juice-takeover")
        said = self.tail(mark)
        self.check("juice: speaks when it takes over", "[Banter] Engage" in said, "")
        self.check("juice: speaks when it hands back", "[Banter] Takeover" in said, "")
        self.say("stop", 1500)
        self.say("exit", 2000)
        mark = self.mark()
        self.say("lock", 1500)
        self.say("lock", 250)
        self.shot("juice-hello")
        said = self.tail(mark)
        self.check("juice: greets when it is unlocked", "says hello" in said and "says goodbye" in said, "")
        self.say("enter", 2500)

    def ui(self):
        """Pictures only: the phone app, the full-screen visualisation and the cabin, to be looked at."""
        print("\n== ui", flush=True)
        self.say("place " + NORTH, 1500)
        self.say("go %s %s %s" % MEDICAL)
        for tab in ("phone app",):
            self.say(tab, 3000)
            self.shot("ui-app")
            self.say("phone close", 1500)
        # The car moves while the phone is away; the map has to be on it when the phone comes back.
        self.say("place " + ELSEWHERE, 1500)
        old = self.g.eval(APP, "tx + ' ' + ty")
        self.say("phone app", 3000)
        self.shot("ui-app-moved")
        far = "(function (a, b) { var v = view(), c = state.car; return Math.round(Math.max(Math.abs(c.x * WORLD * zoom + a - v.w / 2), Math.abs(c.y * WORLD * zoom + b - v.h / 2))); })"
        off = self.g.eval(APP, far + "(tx, ty)")
        kept = self.g.eval(APP, far + "(%s)" % ", ".join(str(old).split()))
        self.check("ui: the map opens on the moved car", float(off) < 120 < float(kept), "%s px from the middle, %s px with the view kept" % (off, kept))
        self.say("phone close", 1500)
        self.say("place " + NORTH, 1500)
        self.say("viz full", 2000)
        self.shot("ui-viz-full")
        self.say("viz hud", 1000)
        self.g.run("chassis view 0", settle_ms=1500, max_wait_ms=5000)
        self.shot("ui-cabin")
        self.g.run("chassis view", settle_ms=500, max_wait_ms=5000)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--slot", default=os.environ.get("S1_SLOT"))
    ap.add_argument("--label", default=os.environ.get("YESLA_LABEL", "run"))
    ap.add_argument("--only", default=os.environ.get("YESLA_LEGS", ",".join(LEGS)))
    ap.add_argument("--far", default=os.environ.get("YESLA_FAR", "go prop bungalow"), help="destination command of the long leg")
    ap.add_argument("--compare", help="json of an earlier run")
    a = ap.parse_args()
    if not a.slot:
        ap.error("--slot or $S1_SLOT is needed")
    legs = a.only.split(",")
    d = Drive(a.slot, a.label)
    d.g.world("set_time", {"time": 1200}, timeout_ms=8000)
    d.say("props")
    # The slot keeps the profile somebody chose last; every leg but madmax is judged by the rules of Standard.
    d.say("profile standard")
    if d.seat():
        d.calm()
        start = d.mark()
        medical = "go %s %s %s" % MEDICAL
        if "turns" in legs:
            d.drive("turns", EAST, medical, 150, shots=(4, 12))
        if "long" in legs:
            d.drive("long", NORTH, a.far, 300, shots=(20, 50))
        if "parked" in legs:
            d.drive("parked", EAST, medical, 180, after=lambda r: r.on_route("put shitbox 35", "facing"), shots=(4, 8))
            d.say("put off")
        if "wreck" in legs:
            # A car across the road leaves no lane free; the way past leads over the pavement.
            d.drive("wreck", EAST, medical, 200, after=lambda r: r.on_route("put shitbox 25 -1 90", "facing"), shots=(20,))
            d.say("put off")
        if "person" in legs:
            def person(r):
                r.on_route("person 30", "stands at")
                time.sleep(12)
                r.shot("person-waiting")
                r.say("diag")
                r.say("person off", 200)
            n = d.drive("person", EAST, medical, 150, after=person)
            if n:
                d.check("person: is not run over", not any("npc" in h.lower() or "player" in h.lower() for h in n.get("hit_what", [])), n.get("hit_what"))
        if "stays" in legs:
            n = d.drive("stays", EAST, medical, 150, after=lambda r: r.on_route("person 30", "stands at"), shots=(12, 18, 22))
            d.say("person off", 200)
        if "tight" in legs:
            for i in range(3):
                d.drive("tight%d" % (i + 1), TIGHT, medical, 150, shots=(3,) if i == 0 else ())
        if "police" in legs:
            mark = d.mark()
            d.drive("police", EAST, "go prop bungalow", 240, after=d.police)
            said = d.tail(mark)
            d.check("police: stops for the officer", "wants to search the car" in said, "")
            rows = [r for r in load(os.path.join(OUT, d.label + "-police.csv")) if not r["hit"]]
            held = [r for r in rows if r["why"] == "police"]
            still = next((r for r in held if abs(r["kmh"]) < 1), None)
            if d.check("police: stands within 6 s", still and still["t"] - held[0]["t"] < 6, "%.1f s" % (still["t"] - held[0]["t"]) if still else "never stood"):
                rolled = max(math.dist((r["x"], r["z"]), (still["x"], still["z"])) for r in held if r["t"] >= still["t"])
                d.check("police: does not roll on", rolled < 1, "%.2f m" % rolled)
        if "madmax" in legs:
            d.say("profile madmax")
            d.drive("madmax", EAST, medical, 120, shots=(4,))
            d.say("profile standard")
        if "summon" in legs:
            d.summon()
        if "takeover" in legs:
            d.takeover()
        if "texts" in legs:
            d.texts()
        if "ui" in legs:
            d.ui()
        if "juice" in legs:
            d.juice()
        if "car" in legs:
            d.closeups()
        if "clip" in legs:
            d.clip(medical)
        d.viz(start)
    shutil.copyfile(d.g.log_path(), os.path.join(OUT, a.label + ".log"))
    with open(os.path.join(OUT, a.label + ".json"), "w", encoding="utf-8") as handle:
        json.dump(d.data, handle, indent=1, ensure_ascii=False)
    if a.compare:
        with open(a.compare, encoding="utf-8") as handle:
            old = json.load(handle)
        for leg, n in d.data.items():
            for k, v in n.items():
                if isinstance(v, (int, float)):
                    print("%-8s %-26s %10s -> %10s" % (leg, k, old.get(leg, {}).get(k, "-"), v))
    bad = [r for r in d.results if not r[1]]
    print("\n===== %d PASS, %d FAIL" % (len(d.results) - len(bad), len(bad)))
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
