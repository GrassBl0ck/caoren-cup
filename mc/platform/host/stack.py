"""Single local MC stack: auth proxy + lobby + at most one demand-started game."""
import argparse
import errno
import hashlib
import os
import re
import socket
import struct
import uuid
from pathlib import Path
import subprocess
import time
import tomllib

from pack_server import DEFAULT_PORT, pack_url, serve_pack
from lifecycle import Action, IdlePolicy, Presence, exclusive_slot


VOICE_MODES = {"gooseduck", "quiet"}
NETWORK_GAMES = {
    "spiritsky": "灵空战锋",
    "cushion_a": "坐垫战争 回合制",
    "cushion_b": "坐垫战争 即时制",
}
ARENA_GAMES = {
    "terrain": "地形武器",
    "blastball": "爆破球",
    "chain": "连锁爆破",
    "gravity": "引力战争",
    "disaster": "有生命的灾难",
    "ricochet": "弹射竞技",
    "grapple": "飞钩大乱斗",
    "devour": "方块吞噬者",
    "vector": "重力竞技场",
}
NETWORK_GAMES.update(ARENA_GAMES)
LEGACY_GAMES = {"crossage": "跨时代 PvP", "partyhub": "小游戏合集"}
NETWORK_GAMES.update(LEGACY_GAMES)


def validate_legacy(mode, folder):
    world = folder / "world"
    if mode == "crossage":
        required = ("plugins/CrossEraCombat-0.1.0-dev.jar", "plugins/OldCombatMechanics.jar",
                    "plugins/CrossEraCombat/config.yml", "plugins/OldCombatMechanics/config.yml")
    else:
        required = ("world/LISENCE", "world/datapacks/map_main/pack.mcmeta",
                    "world/datapacks/small_games/pack.mcmeta", "world/datapacks/mulitiworld_datapack/pack.mcmeta")
        for name in ("lobby", "dropperworld", "killerworld", "parkourworld", "airworld", "golfworld"):
            if not any((world / "dimensions/minecraft" / name / "region").glob("*.mca")):
                raise ValueError("缺少小游戏维度：" + name)
    for rel in ("world/level.dat", *required):
        file = folder / rel
        if not file.is_file() or not file.stat().st_size or file.resolve() != file:
            raise ValueError("缺少适配所需的旧服文件：" + rel)


def voice_port(folder):
    plugins = folder / "plugins"
    voice = plugins / "voicechat/voicechat-server.properties"
    if not (plugins / "voicechat-bukkit-2.6.28.jar").is_file() or not voice.is_file():
        raise ValueError("缺少玩法语音插件或配置：" + folder.name)
    options = {}
    for line in voice.read_text(encoding="utf8").splitlines():
        if line.strip() and not line.lstrip().startswith(("#", "!")):
            key, _, value = line.partition("=")
            options[key.strip()] = value.strip()
    port = int(options.get("port", "0"))
    if (not 1 <= port <= 65535 or options.get("bind_address") != "127.0.0.1"
            or options.get("enable_groups") != "false" or options.get("force_voice_chat", "false") != "false"
            or options.get("allow_pings", "true") != "true"):
        raise ValueError("语音须绑定本机、允许探活、关闭组队，由各玩法独立检查收听要求：" + folder.name)
    return port


def voice_ready(port):
    # Simple Voice Chat 2.6.28 Ping V1. The port being busy alone is not a readiness signal.
    ping = uuid.UUID("58bc9ae9-c7a8-45e4-a11c-efbb67199425")
    payload = uuid.uuid4().bytes + struct.pack(">q", int(time.time() * 1000))
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as probe:
        probe.settimeout(0.25)
        try:
            probe.connect(("127.0.0.1", port))
            probe.send(b"\xff" + ping.bytes + bytes([len(payload)]) + payload)
            return probe.recv(128) == payload
        except (TimeoutError, ConnectionError):
            return False


def voice_in_use(port):
    # Test only the local port reserved for the current game, never a remote endpoint.
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as probe:
        if os.name == "nt":
            probe.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        try:
            probe.bind(("127.0.0.1", port))
        except OSError as error:
            if error.errno != errno.EADDRINUSE:
                raise
            return True
        return False


class Stack:
    def __init__(self, root: Path, pack_port=DEFAULT_PORT):
        if not 1 <= pack_port <= 65535:
            raise ValueError("资源包端口无效")
        self.pack_port = pack_port
        self.root = root.resolve(strict=True)
        self.control = self.root / "control"
        self.processes = {}
        self.policy = IdlePolicy()
        self.presence_stamp = None
        self.retry_after = 0
        self.arena_unavailable_since = None
        self.mode = "bedwars"
        self.epoch = uuid.uuid4().hex
        self.games = {"bedwars": "经典起床战争"}

    def profiles(self):
        self.games = {"bedwars": "经典起床战争"}
        path = self.control / "modes.toml"
        if not path.exists():
            return
        modes = tomllib.loads(path.read_text(encoding="utf8")).get("games")
        if not isinstance(modes, dict) or len(modes) > 35:
            raise ValueError("玩法列表无效")
        reserved = {"坐垫战争", "跨时代", "小游戏合集", "经典起床战争", *NETWORK_GAMES.values()}
        for key, label in modes.items():
            if key in NETWORK_GAMES:
                if label != NETWORK_GAMES[key]:
                    raise ValueError("内置玩法名称与目录不符：" + key)
                self.games[key] = label
                continue
            if (not re.fullmatch(r"[a-z][a-z0-9_]{0,23}", key)
                    or key in {"bedwars", "lobby", "spirit_sky", "cushion_wars", "cross_era", "minigames"}
                    or not isinstance(label, str) or not re.fullmatch(r"[\w一-龥 -]{1,24}", label)
                    or label.strip() != label or label in reserved or label in self.games.values()):
                raise ValueError("不可登记的玩法：" + key)
            self.games[key] = label

    def directory(self, mode):
        if mode not in self.games:
            raise ValueError("未知玩法")
        if mode == "bedwars":
            return self.root / "game"
        folder = self.root / "modes" / mode
        if folder.resolve() != folder:
            raise ValueError("玩法目录不能使用链接")
        return folder

    def publish(self, name, text):
        temp = self.control / (name + ".tmp")
        temp.write_text(text, encoding="ascii")
        temp.replace(self.control / name)

    def publish_slot(self, pid=0):
        self.publish("game.slot", f"{self.epoch} {self.mode} {pid}")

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

    @staticmethod
    def properties(folder):
        lines = (folder / "server.properties").read_text(encoding="utf8").splitlines()
        props = dict(line.split("=", 1) for line in lines if line and not line.startswith("#") and "=" in line)
        props["resource-pack"] = props.get("resource-pack", "").replace(r"\:", ":")
        return props

    def preflight(self):
        self.check_components()
        self.profiles()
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
            props = self.properties(self.root / role)
            if (props.get("require-resource-pack") != "true" or props.get("resource-pack") != pack_url(self.pack_port)
                    or props.get("resource-pack-sha1") != pack_hash):
                raise ValueError("公共资源包缺失或版本不符：" + role)
            if (props["server-ip"] != "127.0.0.1" or props["online-mode"] != "false"
                    or props["enable-rcon"] != "false" or props["enable-query"] != "false"
                    or config["servers"][name] != "127.0.0.1:" + props["server-port"]):
                raise ValueError("后端地址或模式不正确：" + role)
        for mode in self.games:
            if mode != "bedwars":
                self.check_profile(mode)
        if not (self.control / "whitelist.txt").is_file():
            raise ValueError("缺少正版 UUID 白名单")

    def check_profile(self, mode):
        folder = self.directory(mode)
        game = self.root / "game"
        # These are different worlds/processes behind the same proxy endpoint.
        # Validate the alternate profile before stopping a healthy source.
        for name in ("purpur-26.4.1-2668.jar", "plugins/CaotaiCupCore.jar",
                     "plugins/CaotaiCupMenu.jar", "plugins/CaotaiCupPlayers.jar"):
            with (folder / name).open("rb") as left, (game / name).open("rb") as right:
                if hashlib.file_digest(left, "sha256").digest() != hashlib.file_digest(right, "sha256").digest():
                    raise ValueError("玩法公共运行组件不匹配：" + mode)
        settings = self.properties(folder)
        reference = self.properties(game)
        for key in ("server-ip", "server-port", "online-mode", "enable-rcon", "enable-query",
                    "require-resource-pack", "resource-pack", "resource-pack-sha1"):
            if not reference.get(key) or settings.get(key) != reference[key]:
                raise ValueError("玩法后端配置不匹配：" + mode + " " + key)
        if mode in VOICE_MODES:
            voice_port(folder)
        if mode == "gooseduck":
            data = folder / "plugins" / "GooseDuckMC"
            for required in (folder / "plugins/GooseDuckMC.jar", data / "config.yml",
                             data / "maps/oak_court.yml", data / "rooms.yml"):
                if not required.is_file() or not required.stat().st_size:
                    raise ValueError("缺少私服玩法组件：" + required.name)
            if settings.get("level-name", "world") != "world":
                raise ValueError("鹅鸭杀需要独立的 world 存档")
            for dimension in ("lobby", "oak_court", "assembly"):
                region = folder / "world/dimensions/gooseduck" / dimension / "region"
                if not any(p.is_file() and p.stat().st_size for p in region.glob("*.mca")):
                    raise ValueError("缺少橡木庭院维度：" + dimension)
        if mode in LEGACY_GAMES:
            validate_legacy(mode, folder)
        expected = f"CaotaiCupGamemode_{mode}.jar"
        plugins = [p.name for p in (folder / "plugins").glob("CaotaiCupGamemode_*.jar") if p.is_file()]
        if plugins != [expected] or not (folder / "plugins" / expected).stat().st_size:
            raise ValueError("独立实例必须只加载指定玩法插件：" + mode)

    def signal(self, role):
        return self.control / ("presence" if role == "proxy" else role + ".ready")

    def ready(self, role, pid):
        try:
            signal = self.signal(role)
            if role == "proxy":
                return signal.is_file()
            if signal.read_text(encoding="ascii").strip() != str(pid):
                return False
            if role == "game" and len(self.games) > 1:
                # With multiple modes a ready PID alone cannot prove the switch
                # handler is registered, or that this is the requested generation.
                state = (self.control / "game.round").read_text(encoding="ascii").split()
                return len(state) == 2 and state[0] == self.epoch
            return True
        except (OSError, UnicodeError):
            return False

    def start(self, role):
        if role in self.processes:
            raise RuntimeError("重复启动 " + role)
        folder = self.root / role
        if role == "lobby":
            self.publish_slot()
        udp = None
        if role == "game":
            folder = self.directory(self.mode)
            if self.mode in VOICE_MODES:
                udp = voice_port(folder)
                if voice_in_use(udp):
                    raise RuntimeError(f"本地语音端口 {udp} 尚未释放")
            self.epoch = uuid.uuid4().hex
            self.publish("game.chat", "")
        signal = self.signal(role)
        signal.unlink(missing_ok=True)
        args = ["java", "-XX:ActiveProcessorCount=3", "-Xms256M", "-Dfile.encoding=UTF-8",
                "-Dstdout.encoding=UTF-8", "-Dstderr.encoding=UTF-8", "-Dterminal.jline=false",
                "-Dterminal.ansi=false", f"-Dcaotaicup.control={self.control}"]
        args.append("-Dcaotaicup.games=" + ",".join(f"{k}={v}" for k, v in self.games.items()))
        if role == "game":
            args.extend([f"-Dcaotaicup.instance={self.epoch}", f"-Dcaotaicup.mode={self.mode}"])
        if os.name == "nt" and role != "proxy":
            # Windows JDK 25.0.3: the isolated 30-minute run hit an internal G1
            # free-list assertion. Keep the workstation workaround per-process.
            args += ["-XX:+UseParallelGC"]
        if role == "proxy":
            args += ["-Xmx600M", "-jar", "velocity.jar"]
        else:
            args += [f"-Dcaotaicup.ready={signal}", "-Xmx2G", "-jar", "purpur-26.4.1-2668.jar", "--nogui"]
        with (self.control / (role + ".log")).open("ab") as log:
            child = subprocess.Popen(args, cwd=folder, stdin=subprocess.PIPE,
                                     stdout=log, stderr=subprocess.STDOUT,
                                     creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        self.processes[role] = child
        deadline = time.monotonic() + 110
        while time.monotonic() < deadline:
            if child.poll() is not None:
                break
            if self.ready(role, child.pid) and (udp is None or voice_ready(udp)):
                if role == "game":
                    self.publish_slot(child.pid)
                return
            time.sleep(0.1)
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
        # Keep the MC slot until save and shutdown have actually completed.
        process.wait()
        process.stdin.close()
        self.signal(role).unlink(missing_ok=True)
        del self.processes[role]
        if role == "game":
            self.arena_unavailable_since = None
            self.publish("game.chat", "")
            self.publish("game.round", "")
            self.mode = "bedwars"
            self.epoch = uuid.uuid4().hex
            self.publish_slot()

    def presence(self):
        status = self.signal("proxy")
        try:
            stamp = status.stat()
            self.presence_stamp = stamp.st_mtime_ns
            if time.time() - stamp.st_mtime > 5:
                return None
            return Presence.parse(status.read_text(encoding="utf8"))
        except (ValueError, OSError):
            return None

    def switch(self, presence):
        """Only a fresh, proxy-acknowledged drain may replace the foreground game."""
        prepare = self.control / "switch.prepare"
        try:
            request = prepare.read_text(encoding="ascii")
        except FileNotFoundError:
            return False
        except (OSError, UnicodeError):
            return True
        fields = request.split()
        if len(fields) != 5:
            return False
        nonce, epoch, checkpoint, target, expires = fields
        if (not re.fullmatch("[a-f0-9]{32}", nonce) or epoch != self.epoch
                or target not in self.games or target == self.mode
                or not re.fullmatch("[0-9]{13}", expires) or int(expires) <= time.time() * 1000):
            return False
        if presence is None or presence.game or not presence.pending:
            return True
        try:
            result = self.control / "switch.result"
            if result.is_file() and result.read_text(encoding="ascii").startswith(nonce + " "):
                return True
            if (self.control / "switch.start").read_text(encoding="ascii") != nonce:
                return True
            if "game" in self.processes:
                if (self.control / "switch.prepared").read_text(encoding="ascii") != nonce + " ok":
                    return True
            elif checkpoint != "idle":
                return True
        except (OSError, UnicodeError):
            return True

        try:
            if target != "bedwars":
                self.check_profile(target)
            if target in VOICE_MODES:
                port = voice_port(self.directory(target))
                shared = (self.mode in VOICE_MODES and "game" in self.processes
                          and voice_port(self.directory(self.mode)) == port)
                if not shared and voice_in_use(port):
                    raise RuntimeError("目标语音端口被占用")
            if prepare.read_text(encoding="ascii") != request or int(expires) <= time.time() * 1000:
                return True
            latest = self.presence()
            if latest is None or latest.game or not latest.pending:
                return True
            self.stop("game")
            if not prepare.exists() or prepare.read_text(encoding="ascii") != request:
                return True
            self.mode = target
            self.start("game")
            self.publish("switch.result", f"{nonce} ok {self.epoch}")
        except (OSError, RuntimeError, ValueError) as error:
            print("切换失败，玩家留在大厅：", error, flush=True)
            if "game" not in self.processes:
                self.mode = "bedwars"
                self.epoch = uuid.uuid4().hex
                self.publish_slot()
            self.retry_after = time.monotonic() + 5
            self.publish("switch.result", nonce + " failed")
        return True

    def game_busy(self):
        if not self.signal("game").exists():
            return True
        if self.mode not in NETWORK_GAMES and self.mode not in VOICE_MODES:
            return False
        try:
            fields = (self.control / "game.round").read_text(encoding="ascii").split()
        except (OSError, UnicodeError):
            return True
        if len(fields) != 2 or fields[0] != self.epoch:
            return True
        if self.mode == "quiet":
            return re.fullmatch(r"quiet:[0-9]+:LOBBY", fields[1]) is None
        return not fields[1].startswith("waiting:")

    def arena_disabled(self, now):
        # These arena plugins withdraw their PID only on failure or disable. Other
        # modes (notably BedWars) can legitimately withdraw it while rebuilding.
        if self.mode not in ARENA_GAMES or "game" not in self.processes:
            return False
        try:
            self.signal("game").stat()
        except FileNotFoundError:
            if self.arena_unavailable_since is None:
                self.arena_unavailable_since = now
            return now - self.arena_unavailable_since >= 10
        except OSError:
            # Do not stop a running game on a transient read error.
            pass
        self.arena_unavailable_since = None
        return False

    def tick(self):
        if any(self.processes[name].poll() is not None for name in ("lobby", "proxy")):
            raise RuntimeError("入口或大厅意外停止")
        now = time.monotonic()
        if "game" in self.processes and (self.processes["game"].poll() is not None or self.arena_disabled(now)):
            self.stop("game")
            self.retry_after = now + 5
        presence = self.presence()
        if self.switch(presence):
            self.policy.check(now, presence, "game" in self.processes, busy=True)
            return True
        running = "game" in self.processes
        busy = running and self.game_busy()
        action = self.policy.check(now, presence, running, busy)
        if action == Action.START and now >= self.retry_after:
            requested_epoch = self.epoch
            try:
                self.start("game")
            except (OSError, RuntimeError) as error:
                print("游戏服启动失败，玩家留在大厅：", error, flush=True)
                self.retry_after = time.monotonic() + 15
                # A failure before Popen returns has no child for stop() to retire.
                # Invalidate the pending choice so nobody joins a later retry unintentionally.
                if "game" not in self.processes:
                    if self.epoch == requested_epoch:
                        self.epoch = uuid.uuid4().hex
                    self.publish_slot()
        elif action == Action.STOP:
            latest = self.presence()
            if latest is not None and not latest.game and not latest.pending:
                self.stop("game")
        elif action == Action.CLOSE:
            if self.presence() == Presence(0, 0, 0):
                return False
        return True

    def wait_for_activity(self):
        # The proxy publishes a heartbeat once per second and immediately on a
        # new request. Wake for that change without running the whole tick 8x.
        status = self.signal("proxy")
        for _ in range(8):
            time.sleep(0.125)
            try:
                if status.stat().st_mtime_ns != self.presence_stamp:
                    return
            except OSError:
                continue

    def run(self):
        self.preflight()
        with exclusive_slot(self.control, "mc"), serve_pack(self.control / "caotaicup.zip", self.pack_port):
            try:
                self.signal("game").unlink(missing_ok=True)
                self.start("lobby")
                self.start("proxy")
                while self.tick():
                    self.wait_for_activity()
            finally:
                for role in ("game", "proxy", "lobby"):
                    self.stop(role)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("root", type=Path)
    parser.add_argument("--pack-port", type=int, default=DEFAULT_PORT)
    args = parser.parse_args()
    Stack(args.root, args.pack_port).run()
