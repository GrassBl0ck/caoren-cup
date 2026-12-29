from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock, patch
import time
import subprocess
import sys

from lifecycle import Action, IdlePolicy, Presence, exclusive_slot
from stack import Stack, voice_port

EMPTY = Presence(0, 0, 0)
LOBBY = Presence(1, 0, 0)
GAME = Presence(1, 1, 0)
REQUEST = Presence(1, 0, 1)


class LifecycleTests(unittest.TestCase):
    def setUp(self):
        self.policy = IdlePolicy()

    def test_fast_wake_only_after_proxy_update(self):
        with TemporaryDirectory() as folder:
            stack = Stack(Path(folder))
            stack.control.mkdir()
            stack.publish("presence", "1 0 0")
            self.assertEqual(stack.presence(), LOBBY)
            with patch("stack.time.sleep") as sleep:
                stack.wait_for_activity()
                self.assertEqual(sum(call.args[0] for call in sleep.call_args_list), 1)
                sleep.reset_mock()
                stack.presence_stamp -= 1  # A newer request is already on disk.
                stack.wait_for_activity()
                sleep.assert_called_once_with(0.125)

    def test_simultaneous_requests_start_one_game(self):
        request = Presence(3, 0, 3)
        self.assertEqual(self.policy.check(0, request, False), Action.START)
        self.assertIsNone(self.policy.check(1, request, True))
        self.assertIsNone(self.policy.check(601, request, True))

    def test_failed_cold_start_invalidates_pending_entry(self):
        with TemporaryDirectory() as folder:
            stack = Stack(Path(folder))
            stack.control.mkdir()
            stack.processes = {name: Mock(**{"poll.return_value": None}) for name in ("lobby", "proxy")}
            stack.publish("presence", "1 0 1")
            stack.publish_slot()
            previous = stack.epoch
            with patch("stack.subprocess.Popen", side_effect=OSError("simulated unavailable JVM")) as launch:
                self.assertTrue(stack.tick())
                self.assertNotEqual(previous, stack.epoch)
                self.assertEqual((stack.control / "game.slot").read_text(), f"{stack.epoch} bedwars 0")
                self.assertNotIn("game", stack.processes)
                self.assertTrue(stack.tick())
                launch.assert_called_once()

    def test_lobby_players_do_not_keep_empty_game_alive(self):
        self.assertIsNone(self.policy.check(0, LOBBY, True))
        self.assertIsNone(self.policy.check(599, LOBBY, True))
        self.assertEqual(self.policy.check(600, LOBBY, True), Action.STOP)
        self.assertIsNone(self.policy.check(1801, LOBBY, False))

    def test_parallel_empty_timers(self):
        self.policy.check(0, EMPTY, True)
        self.assertEqual(self.policy.check(600, EMPTY, True), Action.STOP)
        self.assertIsNone(self.policy.check(1799, EMPTY, False))
        self.assertEqual(self.policy.check(1800, EMPTY, False), Action.CLOSE)

    def test_unknown_presence_does_not_count_as_empty(self):
        self.policy.check(0, EMPTY, True)
        self.assertIsNone(self.policy.check(1900, None, True))
        self.assertIsNone(self.policy.check(1901, EMPTY, True))

    def test_busy_defers_stop(self):
        self.policy.check(0, EMPTY, True)
        self.assertIsNone(self.policy.check(1900, EMPTY, True, busy=True))
        self.assertEqual(self.policy.check(1901, EMPTY, True), Action.CLOSE)

    def test_return_resets_both_timers(self):
        self.policy.check(0, EMPTY, True)
        self.policy.check(599, GAME, True)
        self.assertIsNone(self.policy.check(600, EMPTY, True))
        self.assertIsNone(self.policy.check(1199, EMPTY, True))
        self.assertIsNone(self.policy.check(1200, REQUEST, True))

    def test_mutual_exclusion_and_failure_release(self):
        with TemporaryDirectory() as folder:
            for owner in ("mc", "cs2"):
                with self.assertRaisesRegex(RuntimeError, "start"):
                    with exclusive_slot(Path(folder), owner):
                        with self.assertRaises(OSError):
                            with exclusive_slot(Path(folder), owner):
                                self.fail("duplicate stack")
                        raise RuntimeError("start")
                with exclusive_slot(Path(folder), owner):
                    pass

    def test_independent_start_stop_and_restart(self):
        with TemporaryDirectory() as folder:
            control = Path(folder)
            for first, other in (("cs2", "mc"), ("mc", "cs2")):
                with exclusive_slot(control, first):
                    for _ in range(2):
                        with exclusive_slot(control, other):
                            with self.assertRaises(OSError), exclusive_slot(control, first):
                                self.fail("the first lock was lost")
                            with self.assertRaises(OSError), exclusive_slot(control, other):
                                self.fail("the second lock was lost")
                        with self.assertRaises(OSError), exclusive_slot(control, first):
                            self.fail("stopping a different game released our lock")
            with self.assertRaises(ValueError), exclusive_slot(control, "unregistered"):
                self.fail("invalid game must not get a lock")

    def test_partial_upgrade_rejected_before_launch(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            for role in ("lobby", "game"):
                plugins = root / role / "plugins"
                plugins.mkdir(parents=True)
                for name in ("Core", "Menu", "Players"):
                    (plugins / f"CaotaiCup{name}.jar").write_bytes(b"new")
            menu = root / "game/plugins/CaotaiCupMenu.jar"
            menu.write_bytes(b"old")
            stack = Stack(root)
            with self.assertRaisesRegex(ValueError, "CaotaiCupMenu"):
                stack.check_components()
            menu.write_bytes(b"new")
            with self.assertRaisesRegex(ValueError, "CaotaiCupProxy"):
                stack.check_components()
            self.assertFalse(stack.processes)

    def test_foreground_process_blocks_only_another_cs2(self):
        with TemporaryDirectory() as folder:
            control = Path(folder) / 'control'
            control.mkdir()
            (control / 'whitelist.txt').touch()
            launcher = [sys.executable, '-B', str(Path(__file__).with_name('cs2_slot.py')), folder]
            dummy = launcher + [sys.executable, '-B', '-c', 'print("ready", flush=True); input()']
            with exclusive_slot(control, 'mc'):
                launched = subprocess.run(dummy, input='\n', capture_output=True, text=True, timeout=10)
                self.assertEqual(launched.returncode, 0, launched.stderr)
                self.assertEqual(launched.stdout.strip(), 'ready')
                with self.assertRaises(OSError), exclusive_slot(control, 'mc'):
                    self.fail('CS2 exit should not release MC')
            with subprocess.Popen(dummy, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True) as child:
                try:
                    self.assertEqual(child.stdout.readline().strip(), 'ready')
                    with exclusive_slot(control, 'mc'):
                        denied = subprocess.run(dummy, input='\n', capture_output=True, text=True, timeout=10)
                        self.assertNotEqual(denied.returncode, 0)
                        self.assertNotIn('ready', denied.stdout)
                    with self.assertRaises(OSError), exclusive_slot(control, 'cs2'):
                        self.fail('foreground process lost its lock when MC exited')
                finally:
                    child.communicate('\n', timeout=10)
            self.assertEqual(child.returncode, 0)
            failed = subprocess.run(launcher + [str(Path(folder) / 'missing')], capture_output=True, timeout=10)
            self.assertNotEqual(failed.returncode, 0)
            with exclusive_slot(control, 'cs2') as lock:
                self.assertFalse(lock.closed)

    def test_private_modes_require_explicit_registration(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            stack = Stack(root)
            stack.control.mkdir()
            registration = stack.control / 'modes.toml'
            stack.profiles()
            self.assertEqual(list(stack.games), ['bedwars'])
            for invalid in ('"../elsewhere"="other"', 'minigames="other"', 'old="坐垫战争"'):
                registration.write_text('[games]\n' + invalid, encoding='utf8')
                with self.assertRaises(ValueError):
                    stack.profiles()
            registration.write_text('[games]\nextra="附加玩法"', encoding='utf8')
            stack.profiles()
            self.assertEqual(stack.directory('extra'), root.resolve() / 'modes' / 'extra')
            with self.assertRaises(ValueError):
                stack.directory('minigames')

    def test_network_game_needs_current_waiting_marker_before_idle_stop(self):
        with TemporaryDirectory() as folder:
            stack = Stack(Path(folder))
            stack.control.mkdir()
            registration = stack.control / 'modes.toml'
            registration.write_text(
                '[games]\nspiritsky="灵空战锋"\ncushion_a="坐垫战争 回合制"\ncushion_b="坐垫战争 即时制"\n'
                'gooseduck="鹅鸭杀"\nterrain="地形武器"\nblastball="爆破球"\nchain="连锁爆破"\ngravity="引力战争"',
                encoding='utf8')
            stack.profiles()
            stack.publish('game.ready', '70')
            for mode in ('spiritsky', 'cushion_a', 'cushion_b', 'gooseduck',
                         'terrain', 'blastball', 'chain', 'gravity'):
                self.assertIn(mode, stack.games)
                stack.mode = mode
                for marker in ('other waiting:1', stack.epoch, stack.epoch + ' running:2'):
                    stack.publish('game.round', marker)
                    self.assertTrue(stack.game_busy())
                stack.publish('game.round', stack.epoch + ' waiting:2')
                self.assertFalse(stack.game_busy())
            registration.write_text('[games]\ncushion_b="灵空战锋"', encoding='utf8')
            with self.assertRaises(ValueError):
                stack.profiles()

    def test_disabled_arena_is_reclaimed_but_map_changes_are_not(self):
        with TemporaryDirectory() as folder:
            stack = Stack(Path(folder))
            stack.control.mkdir()
            stack.mode = "gravity"
            stack.processes["game"] = object()
            self.assertFalse(stack.arena_disabled(10))
            self.assertFalse(stack.arena_disabled(19))
            stack.publish("game.ready", "1")
            self.assertFalse(stack.arena_disabled(21))
            stack.signal("game").unlink()
            self.assertFalse(stack.arena_disabled(40))
            self.assertTrue(stack.arena_disabled(50))
            stack.mode = "bedwars"
            self.assertFalse(stack.arena_disabled(51))
            self.assertFalse(stack.arena_disabled(151))

    def test_quiet_idle_requires_this_lobby_generation(self):
        with TemporaryDirectory() as folder:
            stack = Stack(Path(folder))
            stack.control.mkdir()
            stack.mode = "quiet"
            stack.publish("game.ready", "70")
            for checkpoint in ("quiet:2:PLAY", "quiet:2:COUNTDOWN", "quiet:2:RESULT", "waiting:1"):
                stack.publish("game.round", stack.epoch + " " + checkpoint)
                self.assertTrue(stack.game_busy())
            stack.publish("game.round", stack.epoch + " quiet:2:LOBBY")
            self.assertFalse(stack.game_busy())

    def test_voice_limited_to_the_local_backend_and_mode_rules(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            settings = root / "plugins/voicechat/voicechat-server.properties"
            settings.parent.mkdir(parents=True)
            with self.assertRaises(ValueError):
                voice_port(root)
            (root / "plugins/voicechat-bukkit-2.6.28.jar").write_bytes(b"voice")
            shared = "port=39504\nbind_address=127.0.0.1\nenable_groups=false\n"
            settings.write_text(shared, encoding="utf8")
            self.assertEqual(voice_port(root), 39504)
            for bad in ["port=-1", "port=65536", "enable_groups=true", "bind_address=0.0.0.0",
                        "force_voice_chat=true", "allow_pings=false"]:
                settings.write_text(shared + bad, encoding="utf8")
                with self.assertRaises(ValueError):
                    voice_port(root)

    def test_switch_requires_current_epoch_approval_and_empty_source(self):
        with TemporaryDirectory() as folder:
            stack = Stack(Path(folder))
            stack.control.mkdir()
            stack.games['extra'] = '附加玩法'
            stack.processes['game'] = object()
            token = 'c' * 32
            expires = int(time.time() * 1000) + 30_000
            request = f'{token} {stack.epoch} round extra {expires}'
            stack.publish('switch.prepare', request)
            stack.publish('switch.start', token)
            stack.publish("presence", "1 0 1")
            with patch.object(stack, 'stop') as stop, patch.object(stack, 'start') as start, \
                    patch.object(stack, 'check_profile'):
                self.assertTrue(stack.switch(REQUEST))
                stack.publish('switch.prepared', token + ' ok')
                self.assertTrue(stack.switch(None))
                self.assertTrue(stack.switch(Presence(2, 1, 1)))
                stack.publish('switch.start', 'b' * 32)
                self.assertTrue(stack.switch(REQUEST))
                stack.publish('switch.start', token)
                stack.publish('switch.prepare', request.replace(stack.epoch, 'old'))
                self.assertFalse(stack.switch(REQUEST))
                stack.publish('switch.prepare', request.replace(str(expires), '1'))
                self.assertFalse(stack.switch(REQUEST))
                stop.assert_not_called()
                start.assert_not_called()
                stack.publish('switch.prepare', request)
                order = []
                stop.side_effect = lambda role: order.append(('stop', role))
                start.side_effect = lambda role: order.append(('start', stack.mode))
                self.assertTrue(stack.switch(REQUEST))
                self.assertEqual(order, [('stop', 'game'), ('start', 'extra')])
                self.assertEqual((stack.control / 'switch.result').read_text(), token + ' ok ' + stack.epoch)
                stack.mode = 'bedwars'
                self.assertTrue(stack.switch(REQUEST))
                start.assert_called_once_with('game')

    def test_occupied_voice_port_does_not_stop_current_backend(self):
        with TemporaryDirectory() as folder:
            stack = Stack(Path(folder))
            stack.control.mkdir()
            stack.games["quiet"] = "别出声"
            stack.processes["game"] = object()
            token = "f" * 32
            expires = int(time.time() * 1000) + 30_000
            stack.publish("switch.prepare", f"{token} {stack.epoch} waiting quiet {expires}")
            stack.publish("switch.start", token)
            stack.publish("switch.prepared", token + " ok")
            stack.publish("presence", "1 0 1")
            with patch.object(stack, "check_profile"), patch("stack.voice_port", return_value=39504), \
                    patch("stack.voice_in_use", return_value=True), patch.object(stack, "stop") as stop:
                self.assertTrue(stack.switch(REQUEST))
                stop.assert_not_called()
                self.assertEqual(stack.mode, "bedwars")
                self.assertEqual((stack.control / "switch.result").read_text(), token + " failed")

    def test_readiness_requires_the_new_round_owner(self):
        with TemporaryDirectory() as folder:
            stack = Stack(Path(folder))
            stack.control.mkdir()
            stack.games['extra'] = '附加玩法'
            stack.publish('game.ready', '70')
            self.assertFalse(stack.ready('game', 70))
            stack.publish('game.round', 'earlier round1')
            self.assertFalse(stack.ready('game', 70))
            stack.publish('game.round', stack.epoch + ' waiting')
            self.assertFalse(stack.ready('game', 71))
            self.assertTrue(stack.ready('game', 70))

    def test_legacy_uses_its_own_validated_profile(self):
        with TemporaryDirectory() as folder:
            root = Path(folder)
            stack = Stack(root)
            stack.control.mkdir()
            (stack.control / "modes.toml").write_text(
                '[games]\ncrossage="跨时代 PvP"\npartyhub="小游戏合集"\nvector="重力竞技场"', encoding="utf8")
            stack.profiles()
            self.assertEqual(stack.games["partyhub"], "小游戏合集")
            self.assertEqual(stack.directory("crossage"), root / "modes" / "crossage")
            from stack import validate_legacy
            for mode in ("partyhub", "crossage"):
                with self.assertRaises(ValueError):
                    validate_legacy(mode, root)
            (stack.control / "modes.toml").write_text('[games]\npartyhub="其他"', encoding="utf8")
            with self.assertRaises(ValueError):
                stack.profiles()

    def test_reject_invalid_counts(self):
        for value in ["-1 0 0", "0 1 0", "1 0 -1", "not ready"]:
            with self.assertRaises(ValueError):
                Presence.parse(value)


if __name__ == "__main__":
    unittest.main()
