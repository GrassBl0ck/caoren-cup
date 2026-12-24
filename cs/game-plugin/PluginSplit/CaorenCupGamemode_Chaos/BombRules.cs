namespace CaorenCup.Gamemodes.Chaos;

internal static class BombRules
{
    internal static bool RadarPulse(double elapsed) => elapsed >= 10 && elapsed % 10 < 2;
    internal static bool RevealTerrorists(double elapsed) => elapsed >= 45;
    internal static int OxygenDelta(int clouds, bool blasted) => clouds > 0 ? 8 * clouds : blasted ? 0 : -4;
    internal static int ExplosionDamage(float distance) => Math.Max(0, (int)MathF.Round(200 - .8f * distance));
    internal static bool GrantRefill(int game, string weapon, bool alreadyReissued) =>
        game == 34 && weapon == "weapon_hegrenade" ||
        game == 20 && !alreadyReissued && weapon is "weapon_smokegrenade" or "weapon_molotov" or "weapon_incgrenade";

    internal static bool ReviveDue(double now, double due, bool requested, bool alive, byte side, byte original) =>
        now >= due && !requested && !alive && side == original && side is 2 or 3;

    internal static int MaxAfterKill(int current) => Math.Min(200, current + 25);
    internal static int FuseChange(byte side) => side switch { 2 => -10, 3 => 10, _ => 0 };

    internal sealed class AimScan
    {
        private uint _target;
        private double _since;
        internal double ReadyAt { get; private set; }
        internal bool Update(uint target, double now)
        {
            if (now < ReadyAt || target == 0)
            {
                _target = 0;
                return false;
            }
            if (_target != target)
            {
                _target = target;
                _since = now;
            }
            if (now - _since < .5) return false;
            _target = 0;
            ReadyAt = now + 8;
            return true;
        }
    }

    // Sampling before the blast distinguishes a hole in an existing cloud from
    // open air, a wall, or a smoke thrown after the explosion.
    internal static bool Blasted(double lastDense, double blast, double now, float distance) =>
        lastDense <= blast && lastDense >= blast - .25 && now >= blast && now - blast <= 2 && distance < 400;

    internal sealed class Limit(int maximum)
    {
        private readonly Queue<(double Until, int Amount)> _recent = [];
        private int _used;

        internal int Remaining(double now)
        {
            while (_recent.TryPeek(out var entry) && entry.Until <= now)
                _used -= _recent.Dequeue().Amount;
            return maximum - _used;
        }

        internal int Spend(int requested, double now)
        {
            int taken = Math.Clamp(requested, 0, Remaining(now));
            if (taken > 0)
            {
                _recent.Enqueue((now + 1, taken));
                _used += taken;
            }
            return taken;
        }
    }

    internal sealed class Turret
    {
        private double? _stationary;
        internal double Deployment(double now) => _stationary is { } start ? Math.Clamp((now - start) / 1.5, 0, 1) : 0;
        internal double Heat { get; private set; }
        internal double LockedUntil { get; private set; }
        internal bool Active { get; private set; }

        internal void Update(double now, double delta, bool stationary, bool firing)
        {
            if (!stationary || now < LockedUntil)
            {
                _stationary = null;
                Active = false;
            }
            else
            {
                _stationary ??= now;
                Active = now - _stationary >= 1.5;
            }
            Heat = Active && firing ? Heat + delta : Math.Max(0, Heat - 2 * delta);
            if (Heat < 5) return;
            Heat = 0;
            Active = false;
            _stationary = null;
            LockedUntil = now + 3;
        }
    }

    internal sealed class Quiz
    {
        private readonly HashSet<uint> _answers = [];
        private uint _lastWinner;
        private int _streak;
        private int _correct;
        private bool _won;
        internal bool Final { get; private set; }
        internal double End { get; private set; }
        internal string Question { get; private set; } = "";
        internal string Prompt { get; private set; } = "";
        internal int[] Choices { get; private set; } = [];
        internal bool Answered(uint player) => _answers.Contains(player);

        internal void Ask(double now, bool final, System.Random rng)
        {
            if (!_won) _streak = 0;
            _answers.Clear();
            _won = false;
            Final = final;
            End = now + (final ? 8 : 6);
            int a = rng.Next(2, 16), b = rng.Next(2, 13), c = rng.Next(2, 10), d = rng.Next(1, 21);
            var (expression, answer) = final || now >= 60
                ? ($"({a} + {b}) × {c} − {d}", (a + b) * c - d)
                : now >= 30 ? ($"{a} × {b}", a * b) : ($"{a} + {b}", a + b);
            var options = new[] { answer, answer + rng.Next(1, 7), answer - rng.Next(1, 7) };
            rng.Shuffle(options);
            _correct = Array.IndexOf(options, answer) + 1;
            Prompt = $"{expression} = ?";
            Choices = options;
            Question = $"{expression} = ?   ① {options[0]}   ② {options[1]}   ③ {options[2]}";
        }

        internal enum Verdict { Unavailable, Wrong, Correct, First, Streak }
        internal Verdict Answer(uint player, int slot, double now)
        {
            if (now >= End || slot is < 1 or > 3 || !_answers.Add(player)) return Verdict.Unavailable;
            if (slot != _correct) return Verdict.Wrong;
            if (_won) return Verdict.Correct;
            _won = true;
            _streak = player == _lastWinner ? _streak + 1 : 1;
            _lastWinner = player;
            return _streak == 3 ? Verdict.Streak : Verdict.First;
        }
    }

    // A mark is not a kill. Consuming it is the only route to execution or rescue.
    internal sealed class Marks
    {
        internal readonly record struct Mark(uint Source, double At);
        private readonly Dictionary<uint, Mark> _pending = [];
        internal Mark? Get(uint player) => _pending.TryGetValue(player, out var mark) ? mark : null;
        internal bool Release(uint player) => _pending.Remove(player);
        internal bool TryMark(uint victim, uint attacker, double now, bool allowSave, out bool saved)
        {
            saved = false;
            if (!_pending.TryAdd(victim, new(attacker, now))) return false;
            saved = allowSave && attacker != 0 && attacker != victim && Release(attacker);
            return true;
        }

        internal bool Protected(uint player, double now) =>
            Get(player) is { } mark && now - mark.At < 1;
        internal uint[] Due(double now, bool settlement) =>
            _pending.Where(pair => settlement || now >= pair.Value.At + 3).Select(pair => pair.Key).ToArray();
    }
}
