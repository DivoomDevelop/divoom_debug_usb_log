"""Collect license texts only for the target's compiled Rust dependencies."""
import json
import pathlib
import subprocess
import sys

root = pathlib.Path(__file__).resolve().parents[1]
triple = subprocess.check_output(["rustc", "-vV"], text=True).split("host: ")[1].split()[0]
data = json.loads(subprocess.check_output(
    ["cargo", "metadata", "--locked", "--offline", "--format-version=1", "--filter-platform", triple],
    cwd=root / "bridge"))
texts = ["Divoom USB Log – third-party notices", "USB transport: https://github.com/kevinmehall/nusb"]
for pkg in data["packages"]:
    if not pkg["source"]:
        continue
    d = pathlib.Path(pkg["manifest_path"]).parent
    files = sorted(p for p in d.iterdir() if p.is_file() and p.name.lower().startswith(
        ("license", "copying", "notice", "copyright")))
    if not files:
        raise SystemExit("Missing license text for " + pkg["name"])
    texts.append(f"\n{pkg['name']} {pkg['version']} ({pkg['license']})")
    texts.extend(p.read_text(encoding="utf-8") for p in files)
pathlib.Path(sys.argv[1]).write_text("\n\n".join(texts), encoding="utf-8")
