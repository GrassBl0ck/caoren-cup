"""Single-host lifecycle rules. All deadlines are measured on a monotonic clock."""
from contextlib import contextmanager
from dataclasses import dataclass
from enum import Enum
from pathlib import Path
import os


class Action(Enum):
    START = "start-game"
    STOP = "stop-game"
    CLOSE = "close-stack"


@dataclass(frozen=True)
class Presence:
    total: int
    game: int
    pending: int

    @classmethod
    def parse(cls, text):
        total, game, pending = map(int, text.split())
        if not 0 <= game <= total or pending < 0:
            raise ValueError("在线状态无效")
        return cls(total, game, pending)


class IdlePolicy:
    def __init__(self):
        self.empty_since = None
        self.game_empty_since = None

    def check(self, now, presence, running, busy=False):
        # Do not infer an empty server from a missing or outdated count.
        if presence is None:
            self.empty_since = self.game_empty_since = None
            return None
        if presence.total or presence.pending:
            self.empty_since = None
        elif self.empty_since is None:
            self.empty_since = now
        if not running or presence.game or presence.pending:
            self.game_empty_since = None
        elif self.game_empty_since is None:
            self.game_empty_since = now
        if busy:
            return None
        if self.empty_since is not None and now - self.empty_since >= 1800:
            return Action.CLOSE
        if self.game_empty_since is not None and now - self.game_empty_since >= 600:
            return Action.STOP
        if presence.pending and not running:
            return Action.START
        return None


@contextmanager
def exclusive_slot(control: Path, game: str):
    """Keep same-game launches exclusive without coupling the two runtimes."""
    if game not in {"mc", "cs2"}:
        raise ValueError(game)
    control.mkdir(parents=True, exist_ok=True)
    # MC keeps its original lock. game.slot is separately owned by MC routing.
    filename = "active.lock" if game == "mc" else "cs2.lock"
    with (control / filename).open("a+b") as handle:
        handle.seek(0)
        if os.name == "nt":
            import msvcrt
            msvcrt.locking(handle.fileno(), msvcrt.LK_NBLCK, 1)
        else:
            import fcntl
            fcntl.flock(handle, fcntl.LOCK_EX | fcntl.LOCK_NB)
        handle.truncate(0)
        handle.write(game.encode("ascii"))
        handle.flush()
        try:
            yield handle
        finally:
            if os.name == "nt":
                handle.seek(0)
                msvcrt.locking(handle.fileno(), msvcrt.LK_UNLCK, 1)
            else:
                fcntl.flock(handle, fcntl.LOCK_UN)
