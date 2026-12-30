"""Check the public brand independently of internal compatibility identifiers."""
from pathlib import Path
import re
import subprocess

ROOT = Path(__file__).resolve().parents[1]
OLD = re.compile(r"草人杯|caoren[ _-]?cup|caotai cup", re.I)
SURFACES = {".md", ".html", ".vxml", ".yml", ".svg", ".properties"}


def main():
    tracked = subprocess.check_output(["git", "ls-files", "-z"], cwd=ROOT).decode().split("\0")
    errors = []
    for name in filter(None, tracked):
        path = ROOT / name
        if OLD.search(name) or name.startswith(("tasks/", "handoffs/")):
            errors.append(name)
        if path.suffix.lower() not in SURFACES:
            continue
        for number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
            # Purchased domain and existing Workshop identifiers remain stable.
            line = re.sub(r"caorencup\.icu\b|caorencup\.(?:probe|ui|audio|bridge|player)\.|sounds/caorencup/", "", line)
            if OLD.search(line):
                errors.append(f"{name}:{number}")
    if errors:
        raise SystemExit("Check public names and paths:\n" + "\n".join(errors))
    print("Public brand and path checks passed")


if __name__ == "__main__":
    main()
