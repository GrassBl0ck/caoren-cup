"""Prepare reviewed, committed source offers locally. Never publish or change the repository."""
import argparse
import json
from pathlib import Path
import re
import subprocess
from zipfile import ZipFile
from source_remote import digest

from mc_public import check_index

ROOT = Path(__file__).resolve().parents[1]
AREAS = {"cs": "cs", "mc": "mc", "web": "web-command-center"}


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT)


def archive_area(area, commit, archive):
    paths = ["LICENSE", "LICENSES", "README.md", "Directory.Build.props", "scripts", "docs", AREAS[area]]
    if area == "cs":
        # The ability plugin embeds both files at build time, even without the web service.
        paths += ["web-command-center/src/ability-catalog-contract.json",
                  "web-command-center/src/released-ability-roles.json"]
    elif area == "web":
        # The stats check reads the bridge producer; the gallery uses the weapon paint data.
        paths += [
            "desktop-client",
            "cs/game-plugin/PluginSplit/CaorenCupQOLs/CaorenWeaponPaints",
            "cs/web-bridge/CaorenCupPlugin/CaorenCupPlugin.cs",
        ]
    git("archive", "--format=zip", "--output=" + str(archive), commit, "--", *paths)


def prepare(areas, output, github=False, expected_commit=None):
    if output.exists():
        raise ValueError("请使用新的输出目录，已有源码包保持不变")
    commit = git("rev-parse", "HEAD").decode().strip()
    if expected_commit is not None and commit != expected_commit:
        raise ValueError("构建提交与当前 HEAD 不一致")
    if git("status", "--porcelain", "-uall"):
        raise ValueError("请从已审核的干净候选提交构建，避免与运行版本不符")
    check_index(ROOT)
    version = json.loads(git("show", commit + ":web-command-center/package.json"))["version"]
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:[-+][0-9A-Za-z.-]{1,40})?", version):
        raise ValueError("版本号无效")
    if github:
        # A local commit or unpublished tag alone is not evidence of public availability.
        if git("remote", "get-url", "origin").decode().strip().removesuffix(".git") not in (
                "https://github.com/GrassBl0ck/caoren-cup", "git@github.com:GrassBl0ck/caoren-cup"):
            raise ValueError("请确认公开仓库来源")
        subprocess.run(["git", "merge-base", "--is-ancestor", commit, "origin/main"], cwd=ROOT, check=True)
    output.mkdir(parents=True)
    for area in areas:
        record = dict(commit=commit, version=version, mode="github" if github else "archive")
        if not github:
            archive = output / f"{area}-{commit}.zip"
            archive_area(area, commit, archive)
            with ZipFile(archive) as bundle:
                names = bundle.namelist()
                if bundle.testzip() or not any(p.startswith(AREAS[area] + "/") for p in names):
                    raise ValueError("源码包缺少组件或压缩包损坏")
                for name in names:
                    p = Path(name.lower())
                    if (p.is_absolute() or ".." in p.parts or "\\" in name or ":" in name
                            or (bundle.getinfo(name).external_attr >> 16) & 0o170000 == 0o120000
                            or (p.name.startswith(".env.") and p.name != ".env.example")
                            or p.name in {"ecosystem.config.cjs", "whitelist.txt", "identity-store.json"}
                            or p.suffix in {".sqlite3", ".p12", ".bak", ".ppk", ".zip", ".7z"}):
                        raise ValueError(f"不可公开的归档路径 {name}")
                    if (p.name in {".env", "caoren_config.json", "server.properties", "forwarding.secret"}
                            or p.suffix.lower() in {".pem", ".key", ".pfx", ".db", ".sqlite", ".log"}
                            or {"private", "runtime", "node_modules", "playerdata"} & set(p.parts)):
                        raise ValueError(f"请核对不应公开的文件 {name}")
            record["sha256"] = digest(archive)
            record["bytes"] = archive.stat().st_size
        (output / (area + ".json")).write_text(json.dumps(record) + "\n", encoding="utf8")
        print(area, version, commit, record["mode"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("areas", nargs="+", choices=AREAS)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--github", action="store_true", help="仅为已同步到公开主线的提交生成 GitHub 下载入口")
    args = parser.parse_args()
    prepare(list(dict.fromkeys(args.areas)), args.output.resolve(), args.github)
