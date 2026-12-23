from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
import subprocess
import sys

from lifecycle import Action, IdlePolicy, Presence, exclusive_slot
from stack import Stack

EMPTY = Presence(0, 0, 0)
LOBBY = Presence(1, 0, 0)
GAME = Presence(1, 1, 0)
REQUEST = Presence(1, 0, 1)


class LifecycleTests(unittest.TestCase):
    def setUp(self):
        self.policy = IdlePolicy()

    def test_simultaneous_requests_start_one_game(self):
        request = Presence(3, 0, 3)
        self.assertEqual(self.policy.check(0, request, False), Action.START)
        self.assertIsNone(self.policy.check(1, request, True))
        self.assertIsNone(self.policy.check(601, request, True))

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
            for owner, rival in [("cs2", "mc"), ("mc", "cs2"), ("mc", "mc")]:
                with self.assertRaisesRegex(RuntimeError, "start"):
                    with exclusive_slot(Path(folder), owner):
                        with self.assertRaises(OSError):
                            with exclusive_slot(Path(folder), rival):
                                self.fail("duplicate stack")
                        raise RuntimeError("start")
                with exclusive_slot(Path(folder), rival):
                    pass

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

    def test_foreground_process_shares_stack_slot(self):
        with TemporaryDirectory() as folder:
            control = Path(folder) / 'control'
            control.mkdir()
            (control / 'whitelist.txt').touch()
            launcher = [sys.executable, '-B', str(Path(__file__).with_name('cs2_slot.py')), folder]
            dummy = launcher + [sys.executable, '-B', '-c', 'print("ready", flush=True); input()']
            with exclusive_slot(control, 'mc'):
                denied = subprocess.run(dummy, input='', capture_output=True, text=True, timeout=10)
                self.assertNotEqual(denied.returncode, 0)
                self.assertNotIn('ready', denied.stdout)
            with subprocess.Popen(dummy, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True) as child:
                try:
                    self.assertEqual(child.stdout.readline().strip(), 'ready')
                    with self.assertRaises(OSError):
                        with exclusive_slot(control, 'mc'):
                            self.fail('foreground process must retain the shared lock')
                finally:
                    child.communicate('\n', timeout=10)
            self.assertEqual(child.returncode, 0)
            failed = subprocess.run(launcher + [str(Path(folder) / 'missing')], capture_output=True, timeout=10)
            self.assertNotEqual(failed.returncode, 0)
            with exclusive_slot(control, 'mc') as lock:
                self.assertFalse(lock.closed)

    def test_reject_invalid_counts(self):
        for value in ["-1 0 0", "0 1 0", "1 0 -1", "not ready"]:
            with self.assertRaises(ValueError):
                Presence.parse(value)


if __name__ == "__main__":
    unittest.main()
