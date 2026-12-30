"""manifest.json: the catalogue Jellyfin servers install from, and what may change in it.

- `check VERSION [BASE]`: versions strictly decreasing and none newer than VERSION (meta.json); each entry points to the
  zip of its own release in this repository, with a checksum and a date; compared with the BASE commit, an entry may only
  go away (a withdrawal): the release workflow alone adds one, once its zip is published.
- `entry ZIP`: the entry of the version of meta.json, for this published zip (its name, its checksum), on the output.
- `add ENTRY`: puts the entry of this file on top, in place of one of the same version.
- `listed VERSION`: `true` when the version is or was in the catalogue (withdrawn: it is not put back), else `false`.
"""
from __future__ import annotations

import datetime
import hashlib
import json
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
MANIFEST = ROOT / "manifest.json"
RELEASES = "https://github.com/crocodile13/jellyfin-plugin-recoplus/releases/download"
VERSION = re.compile(r"1\.[0-9]{1,4}\.[0-9]{1,4}\.0")


def url(version: str) -> str:
    """The zip the release workflow publishes for a version."""
    return f"{RELEASES}/v{version}/RecoPlus_{version}.zip"


def key(version: str) -> tuple[int, ...]:
    return tuple(int(p) for p in version.split("."))


def check(versions: list[dict], meta: str, base: list[dict] | None = None) -> list[str]:
    """What is wrong with the catalogue (empty: nothing)."""
    bad = [f"unexpected version: {e.get('version')}" for e in versions if not VERSION.fullmatch(str(e.get("version")))]
    if bad:
        return bad
    if any(key(a["version"]) <= key(b["version"]) for a, b in zip(versions, versions[1:])):
        bad.append("versions not strictly decreasing")
    if versions and key(versions[0]["version"]) > key(meta):
        bad.append(f"{versions[0]['version']} is newer than meta.json ({meta})")
    for e in versions:
        v = e["version"]
        if e.get("sourceUrl") != url(v):
            bad.append(f"{v}: sourceUrl is not the zip of its release ({url(v)})")
        if not re.fullmatch(r"[0-9a-f]{32}", str(e.get("checksum"))) or not e.get("timestamp"):
            bad.append(f"{v}: no checksum or no date")
    if base is not None:
        before = {e["version"]: e for e in base}
        bad += [f"{e['version']}: added or changed by hand (only the release workflow adds an entry; a withdrawal removes one)"
                for e in versions if before.get(e["version"]) != e]
    return bad


def entry(meta: dict, zip_path: Path, now: datetime.datetime) -> dict:
    v = meta["version"]
    if zip_path.name != f"RecoPlus_{v}.zip":
        raise SystemExit(f"{zip_path.name} is not the zip of {v}")
    # the catalogue's checksum is an MD5: the only one Jellyfin checks
    md5 = hashlib.md5(zip_path.read_bytes(), usedforsecurity=False).hexdigest()
    return {"version": v, "changelog": meta["changelog"], "targetAbi": meta["targetAbi"], "sourceUrl": url(v),
            "checksum": md5, "timestamp": now.strftime("%Y-%m-%dT%H:%M:%SZ")}


def add(manifest: list[dict], new: dict) -> list[dict]:
    rest = [e for e in manifest[0]["versions"] if e["version"] != new["version"]]
    manifest[0]["versions"] = sorted([new, *rest], key=lambda e: key(e["version"]), reverse=True)
    return manifest


def dump(manifest: list[dict]) -> str:
    return json.dumps(manifest, indent=2, ensure_ascii=False) + "\n"


def git(*args: str) -> str:
    return subprocess.run(["git", *args], cwd=ROOT, capture_output=True, text=True, check=True).stdout


def main(argv: list[str]) -> int:
    match argv:
        case ["check", meta, *base]:
            old = json.loads(git("show", f"{base[0]}:manifest.json"))[0]["versions"] if base and base[0] else None
            bad = check(json.loads(MANIFEST.read_text(encoding="utf-8"))[0]["versions"], meta, old)
            for b in bad:
                print(f"::error::manifest.json: {b}")
            return 1 if bad else 0
        case ["entry", path]:
            meta = json.loads((ROOT / "meta.json").read_text(encoding="utf-8"))
            print(json.dumps(entry(meta, Path(path), datetime.datetime.now(datetime.timezone.utc)), ensure_ascii=False))
        case ["add", path]:
            manifest = json.loads(MANIFEST.read_text(encoding="utf-8"))
            MANIFEST.write_text(dump(add(manifest, json.loads(Path(path).read_text(encoding="utf-8")))), encoding="utf-8")
        case ["listed", version]:
            print("true" if git("log", "--format=%h", f'-S"version": "{version}"', "--", "manifest.json").strip() else "false")
        case _:
            print(__doc__)
            return 2
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
