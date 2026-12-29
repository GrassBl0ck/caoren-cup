"""Run one component deployment with its source offers. Local preparation by default."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import runpy
import shlex
import subprocess
import sys
import urllib.request
from urllib.parse import urlsplit
from uuid import uuid4

HERE = Path(__file__).resolve().parent
prepare = runpy.run_path(str(HERE / "prepare-source.py"))["prepare"]
SSH_OPTIONS = ["-oBatchMode=yes", "-oStrictHostKeyChecking=yes", "-oConnectTimeout=15"]


class Remote:
    def __init__(self, host, directory):
        if not re.fullmatch(r"[A-Za-z0-9_][A-Za-z0-9_.@-]*", host):
            raise ValueError("请指定 OpenSSH 配置中的主机别名")
        if not re.fullmatch(r"(?:/[A-Za-z0-9_.-]+)+", directory) or set(directory.split("/")) & {".", ".."}:
            raise ValueError("源码目录须为专用绝对路径")
        self.host = host
        self.directory = directory

    def action(self, run, action, manifest=None):
        args = ["python3", "-B", "-", action, self.directory, run]
        if manifest is not None:
            args.append(json.dumps(manifest, separators=(",", ":")))
        result = subprocess.run(["ssh", *SSH_OPTIONS, self.host, shlex.join(args)],
                       input=(HERE / "source_remote.py").read_bytes(), check=True, timeout=300,
                       stdout=subprocess.PIPE if action == "inspect" else None)
        if action == "inspect":
            return json.loads(result.stdout)

    def upload(self, run, output, names):
        batch = "".join(f"put {n} {self.directory}/.ccsource-{run}/{n}\n" for n in names)
        subprocess.run(["sftp", *SSH_OPTIONS, "-b", "-", self.host], cwd=output,
                       input=batch.encode(), check=True, timeout=900)


def files(manifest):
    return [f"{area}-{record['commit']}.zip" for area, record in manifest.items()]


def verify_public(origin, manifest):
    url = origin + "/source"
    with urllib.request.urlopen(url, timeout=30) as page:
        if page.geturl() != url:
            raise ValueError("源码入口被重定向")
        html = page.read(1024 * 1024).decode()
    for name, item in zip(files(manifest), manifest.values()):
        if f'href="/source/{name}"' not in html:
            raise ValueError("源码页未列出对应提交 " + name)
        link = url + "/" + name
        with urllib.request.urlopen(link, timeout=90) as response:
            if response.geturl() != link or hashlib.file_digest(response, "sha256").hexdigest() != item["sha256"]:
                raise ValueError("公网源码包校验失败 " + name)


def deploy(remote, output, manifest, switch, verify, bootstrap=False):
    run = uuid4().hex
    print("源码部署批次", run, flush=True)
    journal = output / "source-deploy.json"

    def state(phase):
        journal.write_text(json.dumps({"run": run, "phase": phase, "areas": manifest}, indent=2), encoding="utf8")

    state("begin")
    remote.action(run, "begin", manifest)
    try:
        remote.upload(run, output, files(manifest))
        remote.action(run, "activate")
        state("activated")
        if not bootstrap:
            verify(manifest)
        state("switching")
    except BaseException:
        remote.action(run, "restore")
        state("restored")
        raise
    try:
        switch()
    except subprocess.CalledProcessError as error:
        if error.returncode == 42:
            # Exit 42 is reserved for a verified rollback to the original service.
            remote.action(run, "restore")
            state("restored")
        else:
            state("needs-reconciliation")
        raise
    except BaseException:
        state("needs-reconciliation")
        raise
    state("switched")
    # Once the new service is running, never silently point it back at old code.
    try:
        verify(manifest)
    except Exception:
        state("needs-verification")
        print("服务已切换，保留新源码及锁。先复核实际运行版本，再执行恢复或完成。", file=sys.stderr)
        raise
    remote.action(run, "finish")
    state("verified")


def main(argv):
    command = []
    if "--" in argv:
        index = argv.index("--")
        command, argv = argv[index + 1:], argv[:index]
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("areas", nargs="*")
    parser.add_argument("--output", type=Path)
    parser.add_argument("--commit", help="待部署程序实际构建使用的完整 Git 提交")
    parser.add_argument("--live", action="store_true", help="上传并执行 -- 之后的部署命令")
    parser.add_argument("--bootstrap-web", action="store_true", help="网站首次安装，切换后再验证公网")
    parser.add_argument("--recover", choices=["restore", "finish"])
    parser.add_argument("--run")
    args = parser.parse_args(argv)
    remote = None
    if args.live:
        remote = Remote(os.environ["CC_SOURCE_SSH"], os.environ["CC_SOURCE_DIR"])
        origin = os.environ["CC_SOURCE_ORIGIN"].rstrip("/")
        parsed = urlsplit(origin)
        if parsed.scheme != "https" or not parsed.hostname or parsed.username or parsed.password or parsed.path or parsed.query or parsed.fragment:
            parser.error("CC_SOURCE_ORIGIN 必须是网站的 HTTPS 源站地址")
    if args.recover:
        if not remote or not args.run or not re.fullmatch("[a-f0-9]{32}", args.run) or args.areas or command:
            parser.error("恢复需要 --live --recover restore|finish --run 批次号，不接受部署命令")
        if args.recover == "finish":
            verify_public(origin, remote.action(args.run, "inspect"))
        remote.action(args.run, args.recover)
        return
    if not args.areas or not set(args.areas) <= {"cs", "mc", "web"} or not args.output or not args.commit or args.run:
        parser.error("请提供板块、--output 和 --commit")
    if bool(command) != args.live or (args.bootstrap_web and (not args.live or args.areas != ["web"])):
        parser.error("正式部署须同时指定 --live 和 -- 后的切换命令，首装仅限 web")
    areas = list(dict.fromkeys(args.areas))
    output = args.output.resolve()
    prepare(areas, output, expected_commit=args.commit)
    if not remote:
        return
    manifest = {k: json.loads((output / (k + ".json")).read_bytes()) for k in areas}

    def switch():
        subprocess.run(command, check=True, env={**os.environ, "CC_BUILD_COMMIT": args.commit,
                                                "CC_DEPLOY_AREAS": ",".join(areas)})

    deploy(remote, output, manifest, switch, lambda records: verify_public(origin, records), args.bootstrap_web)


if __name__ == "__main__":
    main(sys.argv[1:])
