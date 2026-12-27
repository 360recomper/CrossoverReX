#!/usr/bin/env python3
"""Build the native renderer's shader_cache.bin from the game files (NR-7; EA MMA: EN-4).

    python -I tools/nr_build_shader_cache.py [--out PATH] [--assets assets] [--used used.json]

XenosRecomp.exe and mkvsdc_prelink.exe are built with the game (build.bat native, cmake/xenosrecomp.cmake)
and looked for beside mkvsdc.exe.

1. Extracts every shader container from the UE3 packages in assets\ and update\ (mkvsdc_shader_extract.exe,
   tools/native/ue3_shader_extract.cpp) into a temporary folder, then adds the --dump folder's.
2. Translates them to DXIL into --out (default out/build/win-amd64-relwithdebinfo/shader_cache.bin)
   and lists the shaders that failed in <out>.failures.txt. Expected (EN-4): 1 POSTFX pixel shader
   whose loop count is a run-time integer constant (XenosRecomp declares only literal ones).
3. Runs mkvsdc_prelink to write <out stem>_linked.bin: every
   spec-constant variant pre-linked, so the game never runs DXC while drawing (NR-7b). The game
   reads both files (cvar mkvsdc_shader_cache).

--dump DIR adds containers the game wrote at run time (cvar mkvsdc_native_shader_dump; <xxh3>.bin each,
game data, kept outside the repo). Only 5 small depth / colour copy shaders come from there alone: UE3
compiles them while running, so they are on no disc file. --dump-only skips the extraction.
--used takes NR-3's used.json (container names the game was seen creating) and reports how many
of them made it into the cache.
"""
import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
XR_SRC = os.path.join(ROOT, "third_party", "XenosRecomp")
GAME_DIR = os.path.join(ROOT, "out", "build", "win-amd64-relwithdebinfo")


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--out", default=os.path.join(GAME_DIR, "shader_cache.bin"))
    ap.add_argument("--prelink", default=os.path.join(GAME_DIR, "mkvsdc_prelink.exe"),
                    help="mkvsdc_prelink.exe (needs dxcompiler.dll + dxil.dll beside it)")
    ap.add_argument("--xenosrecomp", default=os.path.join(GAME_DIR, "XenosRecomp.exe"),
                    help="XenosRecomp.exe (needs dxcompiler.dll + dxil.dll beside it)")
    ap.add_argument("--assets", default=os.path.join(ROOT, "assets"))
    ap.add_argument("--used", help="NR-3 used.json: report how many used shaders converted")
    ap.add_argument("--dump", default="shaderdump",
                    help="folder of <xxh3>.bin containers dumped by the game (mkvsdc_native_shader_dump)")
    ap.add_argument("--update", default=os.path.join(ROOT, "update"))
    ap.add_argument("--dump-only", action="store_true", help="use only the --dump folder")
    a = ap.parse_args()

    if not os.path.exists(a.xenosrecomp):
        sys.exit(f"{a.xenosrecomp} missing: build the game with build.bat native first")
    with tempfile.TemporaryDirectory(prefix="mkvsdc_shaders_") as tmp:
        extracted = 0
        if not a.dump_only:
            extract = os.path.join(os.path.dirname(a.xenosrecomp), "mkvsdc_shader_extract.exe")
            if not os.path.exists(extract):
                sys.exit(f"{extract} missing: build the game with build.bat native first")
            folders = [d for d in (a.assets, a.update) if os.path.isdir(d)]
            subprocess.run([extract, *folders, tmp], check=True)
            extracted = len(os.listdir(tmp))
        on_disc = set(f.lower() for f in os.listdir(tmp))
        dumped = []
        if os.path.isdir(a.dump):
            dumped = sorted(f for f in os.listdir(a.dump) if f.lower().endswith(".bin") and f.lower() not in on_disc)
        for n in dumped:
            shutil.copyfile(os.path.join(a.dump, n), os.path.join(tmp, n))
        if not extracted and not dumped:
            sys.exit("no shaders found")
        print(f"{extracted} shader containers from the game files, {len(dumped)} more from {a.dump}", flush=True)
        sources = {n: "dump" for n in dumped}
        r = subprocess.run([a.xenosrecomp, tmp, a.out, os.path.join(XR_SRC, "XenosRecomp", "shader_common.h")],
                           capture_output=True, text=True)
    if r.returncode != 0:
        sys.exit(f"XenosRecomp failed ({r.returncode}):\n{r.stdout[-2000:]}\n{r.stderr[-2000:]}")
    print(r.stdout.strip().splitlines()[-1])

    failures = re.findall(r"source=(\S+) reason=(.*)", r.stderr)
    with open(a.out + ".failures.txt", "w") as f:
        for name, reason in failures:
            f.write(f"{name} {reason} [{sources.get(name + '.bin', 'disc')}]\n")
    print(f"failed {len(failures)} (list: {a.out}.failures.txt)")
    if a.used:
        used = json.load(open(a.used))
        missed = sorted(n for n, _ in failures if n in used)
        print(f"used set: {len(used) - len(missed)}/{len(used)} converted, missing {missed}")

    stem, ext = os.path.splitext(a.out)
    if not os.path.exists(a.prelink):
        sys.exit(f"{a.prelink} missing: build the game with build.bat native first")
    subprocess.run([a.prelink, a.out, stem + "_linked" + ext], check=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
