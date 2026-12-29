"""Run the foreground dedicated server while holding the CS2 slot independently of MC."""
import argparse
import os
from pathlib import Path
import subprocess
import sys

from lifecycle import exclusive_slot


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path, help="MC runtime root containing control/")
    parser.add_argument("command", nargs=argparse.REMAINDER)
    args = parser.parse_args()
    control = args.root.resolve() / "control"
    if not control.is_dir() or not (control / "whitelist.txt").is_file():
        parser.error("找不到 MC 运行目录的 control/whitelist.txt")
    if not args.command:
        parser.error("需要前台服务端命令和原有参数")
    try:
        with exclusive_slot(control, "cs2") as lock:
            if os.name == "posix":
                # Keep the same PID for systemd and let the kernel release the lock on exit.
                os.set_inheritable(lock.fileno(), True)
                os.execvp(args.command[0], args.command)
            return subprocess.call(args.command)
    except OSError as error:
        print(f"启动失败，请检查CS2 是否已在运行、文件权限和前台命令：{error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
