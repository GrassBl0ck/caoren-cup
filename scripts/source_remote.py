"""Receive a source offer over OpenSSH. Also runnable on a local test directory."""
import hashlib
import json
import os
from pathlib import Path
import re
import sys
from zipfile import ZipFile


def digest(path):
    h = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def atomic(path, data):
    tmp = path.with_name("." + path.name + ".next")
    with tmp.open("xb") as stream:
        stream.write(data)
        stream.flush()
        os.fsync(stream.fileno())
    os.replace(tmp, path)


def regular(path):
    if path.is_symlink() or not path.is_file():
        raise ValueError("Expected a regular file: " + path.name)
    return path


def receive(root, run, action, manifest=None):
    root = Path(root)
    if not root.is_absolute() or root.resolve() != root or not root.is_dir() or root.parent == root:
        raise ValueError("Use the existing dedicated source directory")
    if not re.fullmatch("[0-9a-f]{32}", run):
        raise ValueError("Invalid transaction")
    tx = root / (".ccsource-" + run)
    lock = root / ".ccsource-lock"
    if action == "begin":
        if not manifest or not set(manifest) <= {"cs", "mc", "web"}:
            raise ValueError("Invalid components")
        for item in manifest.values():
            if (not re.fullmatch("[0-9a-f]{40}", item["commit"]) or item["mode"] != "archive"
                    or not re.fullmatch("[0-9a-f]{64}", item["sha256"])
                    or not re.fullmatch(r"\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.-]{1,40})?", item["version"])):
                raise ValueError("Invalid source metadata")
        tx.mkdir(mode=0o700)
        (tx / "manifest.json").write_text(json.dumps(manifest), encoding="utf8")
        try:
            stream = lock.open("x", encoding="ascii")
        except FileExistsError:
            (tx / "manifest.json").unlink()
            tx.rmdir()
            raise
        with stream:
            stream.write(run)
        return
    if regular(lock).read_text(encoding="ascii") != run or tx.is_symlink():
        raise ValueError("Another source deployment owns the lock")
    manifest = json.loads(regular(tx / "manifest.json").read_bytes())
    if action == "inspect":
        if not (tx / "switching").exists():
            raise ValueError("Not activated")
        for area, item in manifest.items():
            if json.loads(regular(root / (area + ".json")).read_bytes()) != item:
                raise ValueError("Source record mismatch: " + area)
        print(json.dumps(manifest))
        return
    if action == "activate":
        if (tx / "switching").exists():
            raise ValueError("Transaction has already switched")
        # Verify the whole batch and save all previous pointers before changing any.
        for area, item in manifest.items():
            name = area + "-" + item["commit"] + ".zip"
            staged = regular(tx / name)
            if staged.stat().st_size != item["bytes"] or digest(staged) != item["sha256"]:
                raise ValueError("Upload mismatch: " + name)
            with ZipFile(staged) as archive:
                if archive.testzip() is not None:
                    raise ValueError("ZIP CRC mismatch")
            target = root / name
            if target.is_symlink() or (target.exists() and digest(regular(target)) != item["sha256"]):
                raise ValueError("Refusing to overwrite a different archive: " + name)
            old = root / (area + ".json")
            if old.exists() or old.is_symlink():
                (tx / (area + ".before")).write_bytes(regular(old).read_bytes())
        for area, item in manifest.items():
            name = area + "-" + item["commit"] + ".zip"
            if not (root / name).exists():
                os.replace(tx / name, root / name)
            else:
                (tx / name).unlink()
        (tx / "switching").touch(exist_ok=False)
        for area, item in manifest.items():
            atomic(root / (area + ".json"), json.dumps(item).encode() + b"\n")
        return
    if action not in ("restore", "finish"):
        raise ValueError("Invalid action")
    if action == "finish" and not (tx / "switching").exists():
        raise ValueError("Not activated")
    if action == "restore" and (tx / "switching").exists():
        for area in manifest:
            old = tx / (area + ".before")
            current = root / (area + ".json")
            if old.exists():
                atomic(current, regular(old).read_bytes())
            else:
                current.unlink(missing_ok=True)
    for area, item in manifest.items():
        (tx / (area + "-" + item["commit"] + ".zip")).unlink(missing_ok=True)
    (tx / action).touch()
    lock.unlink()


if __name__ == "__main__":
    action, directory, run, *data = sys.argv[1:]
    receive(directory, run, action, json.loads(data[0]) if data else None)
