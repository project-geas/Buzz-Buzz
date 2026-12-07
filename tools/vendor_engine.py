# SPDX-License-Identifier: AGPL-3.0-only
"""Vendor a published wol-engine runtime SDK release into addons/wol_engine.

Maintainer operation only. Download the three desktop SDK archives and their adjacent
``.zip.sha256`` files from one public ``RakuenSoftware/wol-engine-release`` release, move any
existing addon out of the checkout, then run:

    python tools/vendor_engine.py LINUX.zip WINDOWS.zip MACOS.zip

Every archive and member is checked against its published SHA-256. Implementation source is
refused; C# resource files are kept as one-line stubs. Per-target assemblies go under
``platforms/<target>``; shared resources must be identical across targets. ``VENDOR.json``
records the release, commit, archives and a hash of every vendored file.
"""
import argparse
import hashlib
import json
import sys
from pathlib import Path
import shutil
import tempfile
import zipfile

GODOT = "4.7.2"
TARGETS = ("linux-x64", "windows-x64", "macos-universal", "android-arm64", "ios-arm64")
RELEASE = "https://github.com/RakuenSoftware/wol-engine-release/releases/tag/runtime-"
SOURCE_SUFFIXES = {".c", ".cc", ".cpp", ".cxx", ".h", ".hpp", ".hxx", ".pdb", ".snupkg", ".csproj", ".sln", ".gd",
                   ".gdshader", ".gdshaderinc", ".glsl", ".hlsl", ".shader", ".py", ".sh", ".ps1", ".js", ".ts", ".rs",
                   ".map", ".log"}
TEXT_SUFFIXES = {".txt", ".md", ".svg", ".uid", ".tscn", ".gdextension", ".props", ".json"}
PER_TARGET = ("managed/", "portable/", ".dependencies/")


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def vendor(archives: list[Path], addon: Path) -> None:
    if addon.exists():
        sys.exit(f"{addon} exists; move it out of the checkout before vendoring a new release.")
    record = {"schema": 1, "godot": GODOT, "targets": {}}
    with tempfile.TemporaryDirectory(prefix="wild2-vendor-") as temp:
        stage = Path(temp)
        for archive in archives:
            digest = sha256(archive.read_bytes())
            if archive.with_suffix(".zip.sha256").read_text().split()[0] != digest:
                sys.exit(f"{archive.name}: archive checksum mismatch")
            with zipfile.ZipFile(archive) as packed:
                manifest = json.loads(packed.read("RUNTIME.json"))
                target, commit = manifest["target"], manifest["commit"]
                if target not in TARGETS or target in record["targets"] or manifest["godot"] != GODOT:
                    sys.exit("Provide each platform SDK for Godot " + GODOT + " exactly once.")
                if record.setdefault("commit", commit) != commit:
                    sys.exit("The SDK archives come from different engine commits.")
                release = manifest.get("release", RELEASE + commit)
                if release != RELEASE + commit or record.setdefault("release", release) != release:
                    sys.exit(f"{archive.name}: unexpected release provenance {release}")
                binary = manifest.get("binary_commit", commit)
                if record.setdefault("binary_commit", binary) != binary:
                    sys.exit("The SDK archives come from different binary revisions.")
                members = {i.filename for i in packed.infolist() if not i.is_dir()}
                if members != set(manifest["files"]) | {"RUNTIME.json"}:
                    sys.exit(f"{archive.name}: member list differs from RUNTIME.json")
                for name, checksum in manifest["files"].items():
                    path = Path(name)
                    if path.is_absolute() or ".." in path.parts:
                        sys.exit(f"{archive.name}: unsafe path {name}")
                    data = packed.read(name)
                    if sha256(data) != checksum:
                        sys.exit(f"{archive.name}: checksum mismatch for {name}")
                    if name.startswith("editor/"):
                        continue
                    if path.suffix.lower() in SOURCE_SUFFIXES:
                        sys.exit(f"{archive.name}: implementation or development file {name}")
                    if path.suffix == ".cs":
                        if data.strip():
                            sys.exit(f"{archive.name}: engine implementation source {name}")
                        data = b"\n"
                    if path.suffix in TEXT_SUFFIXES:
                        data = data.replace(b"\r\n", b"\n")
                    per_target = name.startswith(PER_TARGET) or name in ("GodotApi.props", "WolEngine.props")
                    out = stage / "platforms" / target / path if per_target else stage / path
                    if out.exists() and out.read_bytes() != data:
                        sys.exit(f"Shared resource {name} differs between targets.")
                    out.parent.mkdir(parents=True, exist_ok=True)
                    out.write_bytes(data)
                (stage / "platforms" / target / "RUNTIME.json").write_bytes(packed.read("RUNTIME.json").replace(b"\r\n", b"\n"))
                record["targets"][target] = {"asset": archive.name, "sha256": digest}
        if set(record["targets"]) != set(TARGETS):
            sys.exit("All five platform SDKs are required: " + ", ".join(TARGETS))
        record["files"] = {p.relative_to(stage).as_posix(): sha256(p.read_bytes())
                           for p in sorted(stage.rglob("*")) if p.is_file()}
        (stage / "VENDOR.json").write_text(json.dumps(record, indent=2) + "\n")
        shutil.copytree(stage, addon)
    print("Vendored", record["release"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("archives", nargs=len(TARGETS), type=Path, metavar="SDK_ZIP")
    args = parser.parse_args()
    vendor([a.resolve() for a in args.archives], Path(__file__).resolve().parent.parent / "addons" / "wol_engine")
