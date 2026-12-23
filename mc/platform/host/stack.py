"""Single local MC stack: auth proxy + lobby + at most one demand-started game."""
import argparse
import hashlib
import os
from pathlib import Path
import subprocess
import time
import tomllib

from pack_server import PACK_URL, serve_pack
from lifecycle import Action, IdlePolicy, Presence, exclusive_slot


class Stack:
    def __init__(self, root: Path):
        self.root = root.resolve(strict=True)
        self.control = self.root / "control"
        self.processes = {}
        self.policy = IdlePolicy()
        self.retry_after = 0

    def check_components(self):
        # A partial upgrade can leave two different menu/identity implementations.
        # Detect it before the first JVM starts, rather than during a transfer.
        for plugin in ("CaotaiCupCore", "CaotaiCupMenu", "CaotaiCupPlayers"):
            relative = Path("plugins") / (plugin + ".jar")
            lobby = (self.root / "lobby" / relative).read_bytes()
            game = (self.root / "game" / relative).read_bytes()
            if not lobby or lobby != game:
                raise ValueError(f"大厅和起床公共组件版本不一致：{plugin}")
        for relative in ("proxy/plugins/CaotaiCupProxy.jar", "lobby/plugins/CaotaiCupLobby.jar",
                         "game/plugins/CaotaiCupGamemode_BedWars.jar", "proxy/forwarding.secret",
                         "lobby/plugins/CaotaiCupLobby/config.yml", "game/plugins/CaotaiCupGamemode_BedWars/arena.yml"):
            path = self.root / relative
            if not path.is_file() or not path.stat().st_size:
                raise ValueError(f"缺少必要的运行文件：{relative}")

    def preflight(self):
        self.check_components()
        config = tomllib.loads((self.root / "proxy/velocity.toml").read_text(encoding="utf8"))
        if (config["online-mode"] is not True or config["force-key-authentication"] is not True
                or config["player-info-forwarding-mode"] != "MODERN"
                or not config["bind"].startswith("127.0.0.1:") or config["servers"]["try"] != ["lobby"]
                or config["advanced"]["bungee-plugin-message-channel"]):
            raise ValueError("隔离入口须绑定本机，使用正版验证、现代转发并默认进入大厅")
        for role, filename, expected in (
            ("proxy", "velocity.jar", "b42e65870c967e066c4ec464fcebfa115658facb676e0cce6077116b094e0b78"),
            ("lobby", "purpur-26.4.1-2668.jar", "2c5b990c0524a3d28fc93987fc6880c65f06d44568416aeb71a317497fd3e886"),
            ("game", "purpur-26.4.1-2668.jar", "2c5b990c0524a3d28fc93987fc6880c65f06d44568416aeb71a317497fd3e886"),
        ):
            with (self.root / role / filename).open("rb") as archive:
                if hashlib.file_digest(archive, "sha256").hexdigest() != expected:
                    raise ValueError("服务端版本与本机验证基线不符：" + role)
        if config["servers"]["lobby"] == config["servers"]["bedwars"]:
            raise ValueError("大厅与起床必须使用不同的后端地址")
        pack = (self.control / "caotaicup.zip").read_bytes()
        # Minecraft's resource-pack-sha1 property specifies this digest format.
        pack_hash = hashlib.sha1(pack).hexdigest()
        for role, name in (("game", "bedwars"), ("lobby", "lobby")):
            lines = (self.root / role / "server.properties").read_text(encoding="utf8").splitlines()
            props = dict(line.split("=", 1) for line in lines if line and not line.startswith("#") and "=" in line)
            props["resource-pack"] = props.get("resource-pack", "").replace(r"\:", ":")
            if (props.get("require-resource-pack") != "true" or props.get("resource-pack") != PACK_URL
                    or props.get("resource-pack-sha1") != pack_hash):
                raise ValueError("公共资源包缺失或版本不符：" + role)
            if (props["server-ip"] != "127.0.0.1" or props["online-mode"] != "false"
                    or props["enable-rcon"] != "false" or props["enable-query"] != "false"
                    or config["servers"][name] != "127.0.0.1:" + props["server-port"]):
                raise ValueError("后端地址或模式不正确：" + role)
        if not (self.control / "whitelist.txt").is_file():
            raise ValueError("缺少正版 UUID 白名单")

    def signal(self, role):
        return self.control / ("presence" if role == "proxy" else role + ".ready")

    def start(self, role):
        if role in self.processes:
            raise RuntimeError("重复启动 " + role)
        signal = self.signal(role)
        signal.unlink(missing_ok=True)
        args = ["java", "-XX:ActiveProcessorCount=3", "-Xms256M", "-Dfile.encoding=UTF-8",
                "-Dstdout.encoding=UTF-8", "-Dstderr.encoding=UTF-8", "-Dterminal.jline=false",
                "-Dterminal.ansi=false", f"-Dcaotaicup.control={self.control}"]
        if os.name == "nt" and role != "proxy":
            # Windows JDK 25.0.3: the isolated 30-minute run hit an internal G1
            # free-list assertion. Keep the workstation workaround per-process.
            args += ["-XX:+UseParallelGC"]
        if role == "proxy":
            args += ["-Xmx600M", "-jar", "velocity.jar"]
        else:
            args += [f"-Dcaotaicup.ready={signal}", "-Xmx2G", "-jar", "purpur-26.4.1-2668.jar", "--nogui"]
        with (self.control / (role + ".log")).open("ab") as log:
            child = subprocess.Popen(args, cwd=self.root / role, stdin=subprocess.PIPE,
                                     stdout=log, stderr=subprocess.STDOUT,
                                     creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        self.processes[role] = child
        deadline = time.monotonic() + 110
        while time.monotonic() < deadline:
            if child.poll() is not None:
                break
            if signal.exists() and (role == "proxy" or signal.read_text().strip() == str(child.pid)):
                return
            time.sleep(0.25)
        self.stop(role)
        raise RuntimeError(role + " 未能就绪")

    def stop(self, role):
        process = self.processes.get(role)
        if process is None:
            return
        self.signal(role).unlink(missing_ok=True)
        if process.poll() is None:
            try:
                process.stdin.write(b"shutdown\n" if role == "proxy" else b"stop\n")
                process.stdin.flush()
            except BrokenPipeError:
                pass
        # Keep the shared slot until save and shutdown have actually completed.
        process.wait()
        process.stdin.close()
        self.signal(role).unlink(missing_ok=True)
        del self.processes[role]

    def presence(self):
        status = self.signal("proxy")
        try:
            if time.time() - status.stat().st_mtime > 5:
                return None
            return Presence.parse(status.read_text(encoding="utf8"))
        except (ValueError, OSError):
            return None

    def tick(self):
        if any(self.processes[name].poll() is not None for name in ("lobby", "proxy")):
            raise RuntimeError("入口或大厅意外停止")
        now = time.monotonic()
        if "game" in self.processes and self.processes["game"].poll() is not None:
            self.stop("game")
            self.retry_after = now + 5
        presence = self.presence()
        running = "game" in self.processes
        busy = running and not self.signal("game").exists()
        action = self.policy.check(now, presence, running, busy)
        if action == Action.START and now >= self.retry_after:
            try:
                self.start("game")
            except (OSError, RuntimeError) as error:
                print("起床服启动失败，玩家留在大厅：", error, flush=True)
                self.retry_after = time.monotonic() + 15
        elif action == Action.STOP:
            latest = self.presence()
            if latest is not None and not latest.game and not latest.pending:
                self.stop("game")
        elif action == Action.CLOSE:
            if self.presence() == Presence(0, 0, 0):
                return False
        return True

    def run(self):
        self.preflight()
        with exclusive_slot(self.control, "mc"), serve_pack(self.control / "caotaicup.zip"):
            try:
                self.signal("game").unlink(missing_ok=True)
                self.start("lobby")
                self.start("proxy")
                while self.tick():
                    time.sleep(1)
            finally:
                for role in ("game", "proxy", "lobby"):
                    self.stop(role)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("root", type=Path)
    Stack(parser.parse_args().root).run()
