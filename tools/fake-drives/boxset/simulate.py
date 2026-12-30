#!/usr/bin/env python3
"""Runs the real REWIND against several fake USB DVD drives and a fake TV box set, with auto-rip on.

    tools/fake-drives/boxset/simulate.py [--drives 3] [--scenario NAME] [--hold]

It needs the Debug build (dotnet build src/Rewind.App), Xvfb and api.tvmaze.com. Nothing outside a temp
folder is touched. Discs are "inserted" into whichever drive is ejected first. Each fake rip writes which
episode it really is into its file, so at the end every file in the library, or name waiting on the
review list, can be compared with what is in it.

The same file stands in for makemkvcon, udevadm and eject, which REWIND finds first on its PATH.
"""
import argparse, json, os, re, signal, subprocess, sys, tempfile, time
from pathlib import Path

LABEL = "DR_WHO_COMPLETE_SERIES_2018_D{}"
# What each disc holds, in order. A length other than about 45 minutes is given after "=".
DISCS = {
    1: ["S01E%02d" % e for e in range(1, 7)],
    2: ["S01E%02d" % e for e in range(7, 13)],
    3: ["S01E13", "The Christmas Invasion=60", "S02E01", "S02E02", "S02E03"],
    4: ["S02E%02d" % e for e in range(4, 9)],
    5: ["S02E%02d" % e for e in range(9, 14)],
    6: ["The Runaway Bride=60"] + ["S03E%02d" % e for e in range(1, 5)],
    7: ["S03E%02d" % e for e in range(5, 10)],
    # TVmaze lists a 45-minute special, The Infinite Quest, between S03E12 and S03E13.
    8: ["S03E10", "S03E11", "S03E12", "S03E13", "Voyage of the Damned=70"],
    9: ["S04E%02d" % e for e in range(1, 6)],
}

# Scan seconds per disc, when each of the first discs goes in, and discs whose first read fails.
SCENARIOS = {
    # All loaded before REWIND starts, and the first disc is the slowest to scan.
    "loaded": dict(scan={1: 6, 2: 3, 3: 1}, order=[1, 2, 3, 4, 5, 6, 7]),
    # The person loads the trays out of order, seconds apart.
    "shuffled": dict(scan={}, order=[2, 3, 1, 5, 4, 6, 7], gap=4),
    # Disc 2 fails half way, is cleaned and goes back in after disc 4.
    "retry": dict(scan={}, order=[1, 2, 3, 4, 2, 5, 6, 7], fail=[2]),
    # Series 3 into 4, past a special as long as an episode.
    "long-special": dict(scan={6: 4, 8: 1}, order=[6, 7, 8, 9]),
    # The first disc can't be read until it goes in again after the others: they must not take its numbers unseen.
    "late": dict(scan={}, order=[2, 3, 4, 1, 5], gap=2.5),
    # The same as "retry", with labels that don't have a disc number.
    "unnumbered-retry": dict(scan={}, order=[1, 2, 3, 4, 2, 5], gap=2.5, fail=[2], label="DOCTOR_WHO"),
    # Labels without a disc number, loaded one after another; scans finish in the opposite order.
    "unnumbered": dict(scan={1: 9, 2: 5, 3: 1}, order=[1, 2, 3, 4, 5], gap=2.5, label="DOCTOR_WHO"),
    # One drive, disc 3 before disc 2: it is put a disc further on than disc 1, then disc 2 goes in before it.
    "skip-ahead": dict(scan={}, order=[1, 3, 2, 4]),
    # The same, stopping before disc 2, to look at the guess for disc 3.
    "skip-ahead-wait": dict(scan={}, order=[1, 3]),
    # Disc 2's files are deleted and it goes in again after disc 4, without disc numbers: it gets its old episodes.
    "rerip": dict(scan={}, order=[1, 2, 3, 4, 2, 5], rerip=[2], label="DOCTOR_WHO"),
}


def lengths(disc):
    result = []
    for i, item in enumerate(DISCS[disc]):
        minutes = float(item.split("=")[1]) if "=" in item else 44.2
        result.append(int(minutes * 60) + (disc * 7 + i * 11) % 60)
    return result


def tool(name, args):
    state = Path(os.environ["REWIND_SIM"])
    with open(state / "calls.log", "a") as log:
        log.write(f"{time.time():.2f} {os.getpid()} {name} {' '.join(args)}\n")
    device = next((re.search(r"sr\d+", a).group() for a in args if re.search(r"sr\d+", a)), None)
    slot = state / "drives" / device if device else None

    if name == "eject":
        slot.unlink(missing_ok=True)
        return 0
    if name == "udevadm":
        if args[0] == "monitor":
            time.sleep(1e6)
        print(f"DEVNAME=/dev/{device}\nID_CDROM=1\nID_CDROM_DVD=1\nID_BUS=usb\nID_MODEL=DVDRW_{device}\nID_VENDOR=FAKE")
        if slot.exists():
            label = json.loads(slot.read_text())["label"]
            print(f"ID_CDROM_MEDIA=1\nID_CDROM_MEDIA_DVD=1\nID_CDROM_MEDIA_STATE=complete\nID_FS_LABEL={label}")
        return 0

    # makemkvcon
    print('MSG:1005,0,1,"MakeMKV v1.18.2 linux(x64-release) started","%1 started","x"', flush=True)
    if slot is None:
        return 0
    # Two processes on one drive make the second fail, as with a real one.
    lock = state / f"{device}.lock"
    try:
        os.close(os.open(lock, os.O_CREAT | os.O_EXCL))
    except FileExistsError:
        with open(state / "overlaps.log", "a") as log:
            log.write(f"{device} {args}\n")
        print('MSG:5010,0,0,"Failed to open disc","Failed to open disc"')
        return 1
    signal.signal(signal.SIGTERM, lambda *_: sys.exit(1))
    try:
        disc = json.loads(slot.read_text())
        titles = lengths(disc["number"])
        if "info" in args:
            time.sleep(disc["scan"])
            print(f"TCOUNT:{len(titles) + 1}")
            print(f'CINFO:1,6206,"DVD disc"\nCINFO:2,0,"{disc["label"]}"\nCINFO:32,0,"{disc["label"]}"')
            for i, seconds in enumerate([sum(titles)] + titles):  # title 0 is "play all"
                length = f"{seconds // 3600}:{seconds // 60 % 60:02}:{seconds % 60:02}"
                print(f'TINFO:{i},8,0,"6"\nTINFO:{i},9,0,"{length}"\nTINFO:{i},11,0,"{seconds * 550000}"')
                print(f'TINFO:{i},27,0,"t{i:02}.mkv"\nSINFO:{i},0,1,6201,"Video"')
            return 0
        title, folder = int(args[-2]), Path(args[-1])
        print('PRGT:5017,0,"Saving to MKV file"\nPRGC:5017,0,"Saving to MKV file"')
        for i in range(5):
            print(f"PRGV:{i * 16384},{i * 16384},65536", flush=True)
            time.sleep(0.3)
        if disc["fails"] and title == 3:
            print('MSG:5003,0,2,"Failed to save title 3 to file","Failed to save title %1 to file","3"')
            return 1
        (folder / f"t{title:02}.mkv").write_text(DISCS[disc["number"]][title - 1].split("=")[0])
        print('MSG:5036,0,1,"Copy complete. 1 titles saved.","Copy complete. %1 titles saved.","1"')
        return 0
    finally:
        lock.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--drives", type=int, default=3)
    parser.add_argument("--scenario", choices=SCENARIOS, default="loaded")
    parser.add_argument("--hold", action="store_true", help="leave every disc on the review list instead of saving clear matches")
    parser.add_argument("--timeout", type=int, default=240)
    parser.add_argument("--keep", action="store_true", help="leave REWIND running at the end, to look at it")
    options = parser.parse_args()
    scenario = SCENARIOS[options.scenario]

    root = Path(tempfile.mkdtemp(prefix="rewind-sim-"))
    for folder in ("bin", "drives", "config/rewind", "Shows", "Movies"):
        (root / folder).mkdir(parents=True)
    for i in range(options.drives):
        (root / f"sys/sr{i}/device/scsi_generic/sg{i}").mkdir(parents=True)
    for name in ("makemkvcon", "udevadm", "eject"):
        (root / "bin" / name).symlink_to(Path(__file__).resolve())
    (root / "config/rewind/settings.json").write_text(json.dumps({
        "ShowsRoot": str(root / "Shows"), "MoviesRoot": str(root / "Movies"), "BatchRipOnInsert": True,
        "BatchTv": True, "BatchSeriesTitle": "Doctor Who", "BatchSeriesYear": 2005, "BatchSeriesImdbId": "tt0436992",
        "BatchSeason": 3 if scenario["order"][0] == 6 else 1, "BatchLastDisc": LABEL.format(5) if scenario["order"][0] == 6 else "",
        "AutoSaveClearMatches": not options.hold, "AutoUpdateBetaKey": False, "AutoUpdateKeyDb": False,
        "AutoCheckDependencyUpdates": False, "NotifyOnEject": False}))

    waiting, failed = list(scenario["order"]), set()

    seen = set()

    def insert(device):
        number = waiting.pop(0)
        if number in seen and number in scenario.get("rerip", []):
            # Ripped again because its files were deleted.
            for file in (root / "Shows").rglob("*.mkv"):
                if file.read_text() in [d.split("=")[0] for d in DISCS[number]]:
                    file.unlink()
                    print(f"  deleted {file.name}")
        seen.add(number)
        fails = number in scenario.get("fail", []) and number not in failed
        failed.add(number)
        slot = root / "drives" / device
        temp = slot.with_suffix(".tmp")
        temp.write_text(json.dumps(dict(number=number, label=scenario.get("label") or LABEL.format(number),
                                        scan=scenario["scan"].get(number, 1), fails=fails)))
        temp.rename(slot)
        print(f"  disc {number} into /dev/{device}")

    devices = [f"sr{i}" for i in range(options.drives)]
    gap = scenario.get("gap", 0)
    if not gap:
        for device in devices:
            insert(device)

    display = f":{100 + os.getpid() % 500}"
    screen = subprocess.Popen(["Xvfb", display, "-screen", "0", "1400x900x24"], stderr=subprocess.DEVNULL)
    time.sleep(1)
    env = dict(os.environ, PATH=f"{root / 'bin'}:{os.environ['PATH']}", REWIND_SIM=str(root), DISPLAY=display,
               REWIND_SYSFS_BLOCK=str(root / "sys"), XDG_CONFIG_HOME=str(root / "config"),
               XDG_STATE_HOME=str(root / "state"), XDG_DATA_HOME=str(root / "data"), XDG_CACHE_HOME=str(root / "cache"))
    app = Path(__file__).resolve().parents[3] / "src/Rewind.App/bin/Debug/net10.0/rewind"
    rewind = subprocess.Popen([str(app)], env=env, stdout=open(root / "app.log", "w"), stderr=subprocess.STDOUT)
    try:
        if gap:
            time.sleep(4)
            for device in devices:
                insert(device)
                time.sleep(gap)
        started, done = time.time(), False
        while time.time() - started < options.timeout and rewind.poll() is None:
            for device in devices:
                if waiting and not (root / "drives" / device).exists():
                    time.sleep(1.5 if not gap else 2.5)  # long enough for REWIND to see the tray empty
                    insert(device)
            states = progress(root)
            total = len(scenario["order"])
            done = not waiting and len(states) >= total and not any(s["State"] in ("Reading", "Saving", "Encoding") for s in states)
            if done:
                break
            time.sleep(0.5)
        time.sleep(1)
        if rewind.poll() is not None:
            print("REWIND stopped by itself:", (root / "app.log").read_text()[-2000:])
        ok = report(root) and done
        print("PASS" if ok else "FAIL" + ("" if done else " (not finished in time)"), "- files in", root)
        if options.keep:
            print(f"DISPLAY={display}; press Enter to stop")
            input()
        return 0 if ok else 1
    finally:
        rewind.terminate()
        rewind.wait(20)
        screen.terminate()


def progress(root):
    try:
        return json.loads((root / "state/rewind/progress.json").read_text())
    except (OSError, ValueError):
        return []


def report(root):
    """Compares every saved file, and every name waiting on the review list, with the episode it holds."""
    wrong = held_wrong = saved = 0
    contents = []

    def matches(name, code, truth):
        return code == truth if truth.startswith("S0") else re.sub(r"\W", "", truth).lower() in re.sub(r"\W", "", name).lower()

    for file in sorted((root / "Shows").rglob("*.mkv")):
        if ".rewind-partial" in file.parts:
            continue
        saved += 1
        truth = file.read_text()
        contents.append(truth)
        code = re.search(r"S\d\dE\d\d", file.name).group()
        if not matches(file.stem, code, truth):
            wrong += 1
            print(f"  WRONG  {file.name} holds {truth}")
    for review in sorted(root.rglob("review.json")):
        if (review.parent / "resume.json").exists():
            continue
        manifest = json.loads(review.read_text())
        notes = json.loads(manifest["ReviewData"])
        for title, slot in zip(notes["EpisodeTitleIds"], notes["Episodes"]):
            truth = Path(manifest["Files"][str(title)]).read_text()
            contents.append(truth)
            if not matches(slot["Title"] or "", f"S{slot['Season']:02}E{slot['Episode']:02}", truth):
                held_wrong += 1
        print(f"  held   {manifest['DiscName']}: " + (" | ".join(notes["Flags"]) or "no flags"))
    for state in progress(root):
        print(f"  {state['Disc']}: {state['Covers']} {state['State']} {state['Detail'] or ''}")
    overlaps = (root / "overlaps.log").exists()
    twice = len(contents) - len(set(contents))
    print(f"  {saved} files saved, {wrong} under the wrong episode; {len(contents) - saved} waiting for review, "
          f"{held_wrong} with a wrong suggestion; {twice} episodes twice; two makemkvcon on one drive: {'yes' if overlaps else 'no'}")
    return wrong == 0 and held_wrong == 0 and twice == 0 and not overlaps


if __name__ == "__main__":
    called = Path(sys.argv[0]).name
    sys.exit(tool(called, sys.argv[1:]) if called in ("makemkvcon", "udevadm", "eject") else main())
