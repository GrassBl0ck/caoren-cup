"""Check MC paths against the publication decisions in the same Git snapshot."""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import subprocess

ROOT = Path(__file__).resolve().parents[1]


def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"Duplicate publication key: {key}")
        result[key] = value
    return result


class Policy:
    def __init__(self, raw):
        data = json.loads(raw, object_pairs_hook=unique)
        self.files = set(data["rootFiles"])
        self.modules = set(data["platformModules"])
        self.common = {"templates", "third-party", "platform"}
        self.public = set()
        self.allowed_ids = set()
        self.blocked = set()
        for game, item in data["games"].items():
            names = [game, *item.get("aliases", [])]
            for key in names:
                if (not re.fullmatch(r"[a-z0-9][a-z0-9_-]*", key)
                        or key in self.common | self.allowed_ids | self.blocked):
                    raise ValueError(f"Invalid or ambiguous game id: {key}")
                if item["status"] == "public" and item.get("license") == "AGPL-3.0-only":
                    self.public.add(game)
                    self.allowed_ids.add(key)
                elif item["status"] in {"private", "pending"} and not item.get("license"):
                    self.blocked.add(key)
                else:
                    raise ValueError(f"Review publication status and license: {game}")

    def restricted(self, path):
        return any(part.lower().split(".")[0] in self.blocked
                   or part.lower().startswith(tuple("caotaicupgamemode_" + k + "." for k in self.blocked))
                   for part in PurePosixPath(path).parts)

    def allows(self, path):
        p = PurePosixPath(path)
        if not p.parts or p.is_absolute() or ".." in p.parts or "\\" in str(p) or self.restricted(p):
            return False
        if len(p.parts) == 1:
            return p.name in self.files
        root, child = p.parts[:2]
        if root == "platform":
            if len(p.parts) == 2:
                return child in {"LICENSE", "README.md"}
            if p.parts[:3] == ("platform", "pack", "chat"):
                return len(p.parts) == 4 and p.name in {k + ".png" for k in self.allowed_ids | {"cup", "partyhub"}}
            return child in self.modules
        return root in self.public | (self.common - {"platform"})

    def ignore_block(self):
        lines = ["# MC publication allowlist (scripts/mc_public.py)", "/*/"]
        lines.extend(f"!/{key}/" for key in sorted(self.public | self.common))
        lines.extend(["/platform/pack/chat/*.png"])
        lines.extend(f"!/platform/pack/chat/{key}.png" for key in sorted(self.allowed_ids | {"cup", "partyhub"}))
        return "\n".join(lines) + "\n"

    def check_bundle(self, name):
        p = PurePosixPath(name)
        if p.parts[:2] == ("optional", "modes") and len(p.parts) > 2 and p.parts[2] not in self.allowed_ids:
            raise ValueError(f"Unapproved optional mode: {name}")
        if self.restricted(p) or (p.parts[0] == "source" and not self.allows(p.relative_to("source"))):
            raise ValueError(f"Unapproved MC package path: {name}")
        match = re.fullmatch(r"CaotaiCupGamemode_(.+)\.jar", p.name, re.I)
        if match and match[1].lower() not in self.allowed_ids:
            raise ValueError(f"Unapproved game plugin: {name}")


def check_index(root, worktree=False):
    def git(*args):
        return subprocess.check_output(["git", *args], cwd=root)

    def read(name):
        return (root / "mc" / name).read_bytes() if worktree else git("show", ":mc/" + name)

    policy = Policy(read("publication.json"))
    options = ["--others", "--exclude-standard"] if worktree else []
    paths = set(git("ls-files", "-z", "--cached", *options, "--", "mc/").decode().split("\0")) - {""}
    rejected = sorted(path for path in paths if not policy.allows(path[3:]))
    if rejected:
        raise ValueError("Private or unregistered MC paths: " + ", ".join(rejected[:10]))
    if not read(".gitignore").decode().replace("\r\n", "\n").endswith(policy.ignore_block()):
        raise ValueError("Update mc/.gitignore to end with:\n" + policy.ignore_block())
    for game in sorted(policy.public):
        if hashlib.sha256(read(game + "/LICENSE")).hexdigest() != "d8a6cc31abc16b6748c7a21f21611f5a1ec33f67d22ca23d7da1c19b95496bee":
            raise ValueError(f"Missing AGPL-3.0-only license: {game}")
    if hashlib.sha256(read("platform/LICENSE")).hexdigest() != "1f256ecad192880510e84ad60474eab7589218784b9a50bc7ceee34c2b91f1d5":
        raise ValueError("Missing MPL-2.0 license")
    return len(paths)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--worktree", action="store_true", help="Preview tracked and non-ignored files before staging")
    args = parser.parse_args()
    print("MC publication check passed:", check_index(ROOT, args.worktree), "files")
