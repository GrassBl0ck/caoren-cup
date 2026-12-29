using System.Globalization;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
int failed = 0;
void Replay<T>(string scenario, Action<CaorenCupPlugin, CCSPlayerController, CCSPlayerController> play)
    where T : ICaorenFeature, new()
{
    Utilities.Players.Clear();
    Utilities.Smokes.Clear();
    Server.Commands.Clear();
    Server.CurrentTime = 100;
    var plugin = new CaorenCupPlugin();
    var feature = new T();
    feature.OnConfigParsed(plugin.Config);
    feature.Init(plugin);
    try
    {
        play(plugin, new(2, 0), new(3, 128));
        Console.WriteLine($"PASS {typeof(T).Name} {scenario}");
    }
    catch (Exception error)
    {
        failed++;
        Console.WriteLine($"FAIL {typeof(T).Name} {scenario}: {error.Message}");
    }
    finally { feature.OnUnload(); }
}

static void Equal<T>(T expected, T actual)
{
    if (!Equals(expected, actual)) throw new Exception($"expected {expected}, observed {actual}");
}

Replay<BladeAuraFeature>("cone, team, threshold, backstab, restart", (host, t, ct) =>
{
    t.Pawn.EyeAngles = new(0, 0, 0);
    ct.Pawn.AbsOrigin = new(128, 0, 32);
    var ally = new CCSPlayerController(2, 128);
    var behind = new CCSPlayerController(3, -128);
    var far = new CCSPlayerController(3, 256);
    var back = new CCSPlayerController(3, 128);
    back.Pawn.AbsOrigin = ct.Pawn.AbsOrigin;
    back.Pawn.EyeAngles = t.Pawn.EyeAngles;
    host.Run("aura", "ct");
    host.Emit(new EventWeaponFire(t, "knife"));
    host.Run("aura", "t", "0", "0.5", "17");
    host.Emit(new EventWeaponFire(t, "ak47"));
    host.Emit(new EventWeaponFire(t, "knife"));
    Equal((83, 55, 100, 100, 100), (ct.Pawn.Health, back.Pawn.Health, ally.Pawn.Health, behind.Pawn.Health, far.Pawn.Health));
    host.Run("aura", "0");
    host.Emit(new EventWeaponFire(t, "knife"));
    host.Run("aura", "all", "0", "0");
    t.Buttons = PlayerButtons.Attack2;
    host.Emit(new EventWeaponFire(t, "bayonet"));
    Equal((18, 1), (ct.Pawn.Health, back.Pawn.Health));
});
Replay<BladeAuraFeature>("linked push honors initiating team", (host, t, ct) =>
{
    t.Pawn.EyeAngles = new(0, 0, 0);
    host.Run("aura", "all", "1", "0");
    host.Config.Kb.Enabled = true;
    host.Config.Kb.Target = "ct";
    host.Emit(new EventWeaponFire(t, "knife"));
    Equal((66, 0), (ct.Pawn.Health, ct.Pawn.Pushes.Count));
    host.Config.Kb.Target = "t";
    host.Emit(new EventWeaponFire(t, "knife"));
    Equal((32, 1), (ct.Pawn.Health, ct.Pawn.Pushes.Count));
});
Replay<BladeAuraFeature>("floor never heals or reports fictitious loss", (host, t, ct) =>
{
    t.Pawn.EyeAngles = new(0, 0, 0);
    host.Config.HpCap = new() { Enabled = true, Min = 20 };
    host.Run("aura", "all");
    ct.Pawn.Health = 10;
    host.Emit(new EventWeaponFire(t, "knife"));
    Equal((10, 0), (ct.Pawn.Health, ct.Notices.Count));
    ct.Pawn.Health = 23;
    host.Emit(new EventWeaponFire(t, "knife"));
    Equal(true, ct.Notices.Single().Contains("-3 HP"));
});
Replay<BladeAuraFeature>("missing position does not stop later targets", (host, t, ct) =>
{
    t.Pawn.EyeAngles = new(0, 0, 0);
    ct.Pawn.AbsOrigin = null;
    var other = new CCSPlayerController(3, 128);
    host.Run("aura", "t", "0", "0");
    host.Emit(new EventWeaponFire(t, "knife"));
    Equal(66, other.Pawn.Health);
});
Replay<KbFeature>("crossfire, cooldown per victim, friend and self", (host, t, ct) =>
{
    var ally = new CCSPlayerController(2, 50);
    var other = new CCSPlayerController(3, 100);
    host.Run("kb", "t");
    host.Emit(new EventPlayerHurt(ally, t, 25));
    host.Emit(new EventPlayerHurt(t, ct, 25));
    host.Emit(new EventPlayerHurt(ct, t, 25));
    host.Emit(new EventPlayerHurt(ct, ally, 25));
    host.Emit(new EventPlayerHurt(other, ally, 25));
    Equal((0, 0, 1, 1), (ally.Pawn.Pushes.Count, t.Pawn.Pushes.Count, ct.Pawn.Pushes.Count, other.Pawn.Pushes.Count));
    Equal(new Vector(400, 0, 250), ct.Pawn.Pushes.Single());
    Server.CurrentTime += .06f;
    host.Run("kb", "all", "400", "250", "1");
    foreach (var target in new[] { ct, ally, t }) host.Emit(new EventPlayerHurt(target, t, 25));
    Equal((2, 1, 1), (ct.Pawn.Pushes.Count, ally.Pawn.Pushes.Count, t.Pawn.Pushes.Count));
});
Replay<KbFeature>("invalid origin does not consume cooldown", (host, t, ct) =>
{
    host.Run("kb", "all");
    t.Pawn.AbsOrigin = null;
    host.Emit(new EventPlayerHurt(ct, t, 25));
    t.Pawn.AbsOrigin = new(0, 0, 0);
    host.Emit(new EventPlayerHurt(ct, t, 25));
    Equal(1, ct.Pawn.Pushes.Count);
});
Replay<KbFeature>("off, on, repeat", (host, t, ct) =>
{
    var hit = new EventPlayerHurt(ct, t, 25);
    host.Run("kb", "t");
    host.Emit(hit);
    host.Run("kb", "0");
    host.Emit(hit);
    Equal(1, ct.Pawn.Pushes.Count);
    host.Run("kb", "t");
    host.Emit(hit);
    Equal(2, ct.Pawn.Pushes.Count);
    host.Emit(hit);
    Equal(2, ct.Pawn.Pushes.Count);
});
foreach (string transition in new[] { "rollback", "spawn", "round" })
{
    Replay<KbFeature>("cooldown after " + transition, (host, t, ct) =>
    {
        var hit = new EventPlayerHurt(ct, t, 25);
        host.Run("kb", "t");
        host.Emit(hit);
        switch (transition)
        {
            case "rollback": Server.CurrentTime = 1; break;
            case "spawn": host.Emit(new EventPlayerSpawn(ct)); break;
            case "round": host.Emit(new EventRoundStart()); break;
        }
        host.Emit(hit);
        Equal(2, ct.Pawn.Pushes.Count);
    });
}
Replay<KbFeature>("invalid velocity does not block retry", (host, t, ct) =>
{
    host.Run("kb", "t", "1e38", "250", "0", "100");
    host.Emit(new EventPlayerHurt(ct, t, 50));
    Equal(0, ct.Pawn.Pushes.Count);
    host.Run("kb", "t", "400", "250", "0", "1");
    host.Emit(new EventPlayerHurt(ct, t, 50));
    Equal(1, ct.Pawn.Pushes.Count);
});
Replay<KbFeature>("zero damage before real hit", (host, t, ct) =>
{
    host.Run("kb", "t");
    host.Emit(new EventPlayerHurt(ct, t, 0));
    host.Emit(new EventPlayerHurt(ct, t, 25));
    Equal(new Vector(400, 0, 250), ct.Pawn.Pushes.Single());
});
static float Burn(CaorenCupPlugin host, CCSPlayerController target, string source = "inferno")
{
    var damage = new CTakeDamageInfo(20, source);
    host.Listener<Listeners.OnEntityTakeDamagePre>()(target.Pawn, damage);
    return damage.Damage;
}
Replay<FireHealFeature>("victim team, repeat, lethal, personal override, restart", (host, t, ct) =>
{
    host.Run("fh", "t", "-2");
    t.Pawn.Health = 5;
    Equal(20f, Burn(host, ct));
    Equal(20f, Burn(host, t, "weapon_ak47"));
    Equal(0f, Burn(host, t, "molotov_projectile"));
    Equal(45, t.Pawn.Health);
    Burn(host, t, "incgrenade_projectile");
    Burn(host, t);
    Equal(100, t.Pawn.Health);
    host.Run("fh", "off");
    Equal(20f, Burn(host, t));
    ct.FireScale = 0;
    Equal(0f, Burn(host, ct));
    ct.FireScale = null;
    host.Run("fh", "all", "2");
    Equal(40f, Burn(host, ct));
});
Replay<FireHealFeature>("finite output and cap on repeated healing", (host, t, ct) =>
{
    host.Config.HpCap = new() { Enabled = true, Max = 150 };
    host.Run("fh", "all", "-2");
    Burn(host, t);
    Burn(host, t);
    Equal(150, t.Pawn.Health);
    host.Run("fh", "ct", "1e38");
    Equal(float.MaxValue, Burn(host, ct));
});
Replay<FireHealFeature>("large healing saturates", (host, t, ct) =>
{
    host.Run("fh", "t", "-1e30");
    t.Pawn.Health = 50;
    Equal(0f, Burn(host, t));
    Equal(100, t.Pawn.Health);
});
Replay<FireHealFeature>("overhealth is not lost to healing", (host, t, ct) =>
{
    host.Run("fh", "t", "-1");
    t.Pawn.Health = 130;
    Burn(host, t);
    Equal(130, t.Pawn.Health);
});
Replay<FireHealFeature>("unrelated source containing inc", (host, t, ct) =>
{
    host.Run("fh", "all", "0");
    Equal(20f, Burn(host, t, "prop_physics_multiplayer_principal"));
});
Replay<IncDmgFeature>("5s steps, victim team, repeated hits, stop and new round", (host, t, ct) =>
{
    host.Run("incdmg", "ct", "0.5");
    host.Emit(new EventRoundStart());
    var hit = new EventPlayerHurt(ct, t, 20);
    Server.CurrentTime = 104.99f;
    host.Emit(hit);
    Equal(100, ct.Pawn.Health);
    Server.CurrentTime = 105;
    host.Emit(hit);
    host.Emit(hit);
    host.Emit(new EventPlayerHurt(t, ct, 20));
    Equal((80, 100), (ct.Pawn.Health, t.Pawn.Health));
    host.Listener<Listeners.OnTick>()();
    host.Listener<Listeners.OnTick>()();
    Equal((110f, 50f), host.Visuals.Clocks.Single());
    Server.CurrentTime = 110;
    host.Emit(hit);
    Equal(60, ct.Pawn.Health);
    host.Emit(new EventRoundEnd());
    host.Emit(hit);
    host.Emit(new EventRoundStart());
    host.Emit(hit);
    Equal(60, ct.Pawn.Health);
    Server.CurrentTime = 115;
    host.Run("incdmg", "0");
    host.Emit(hit);
    host.Run("incdmg", "all", "-0.5");
    host.Emit(hit);
    Equal(70, ct.Pawn.Health);
    ct.Pawn.Health = 0;
    host.Emit(hit);
    Equal(0, ct.Pawn.Health);
});
Replay<IncDmgFeature>("same interval reactivation refreshes clock", (host, t, ct) =>
{
    host.Emit(new EventRoundStart());
    Server.CurrentTime += 5;
    host.Run("incdmg", "all", "0.5");
    host.Listener<Listeners.OnTick>()();
    host.Run("incdmg", "0");
    host.Run("incdmg", "all", "0.25");
    host.Listener<Listeners.OnTick>()();
    Equal((110f, 25f), host.Visuals.Clocks.Last());
});
Replay<IncDmgFeature>("limits never invert adjustment", (host, t, ct) =>
{
    host.Config.HpCap = new() { Enabled = true, Min = 20, Max = 80 };
    host.Emit(new EventRoundStart());
    Server.CurrentTime += 5;
    host.Run("incdmg", "t", "1");
    t.Pawn.Health = 10;
    host.Emit(new EventPlayerHurt(t, ct, 20));
    host.Run("incdmg", "ct", "-1");
    host.Emit(new EventPlayerHurt(ct, t, 20));
    Equal((10, 100), (t.Pawn.Health, ct.Pawn.Health));
});
Replay<IncDmgFeature>("large increase respects floor", (host, t, ct) =>
{
    host.Emit(new EventRoundStart());
    Server.CurrentTime += 5;
    host.Run("incdmg", "t", "1e30");
    host.Emit(new EventPlayerHurt(t, ct, 20));
    Equal(1, t.Pawn.Health);
});
Replay<IncDmgFeature>("large reduction saturates", (host, t, ct) =>
{
    host.Emit(new EventRoundStart());
    Server.CurrentTime += 5;
    host.Run("incdmg", "t", "-1e30");
    t.Pawn.Health = 50;
    host.Emit(new EventPlayerHurt(t, ct, 20));
    Equal(100, t.Pawn.Health);
});

static string ReadSum(CCSPlayerController player)
{
    var match = System.Text.RegularExpressions.Regex.Match(player.Notices.Last(), @"(\d+) \+ (\d+)");
    if (!match.Success) throw new Exception("quiz prompt missing");
    return (int.Parse(match.Groups[1].Value) + int.Parse(match.Groups[2].Value)).ToString();
}

Replay<BombQuizFeature>("spectators do not resolve the quiz, old survival timers do not touch a new plant", (host, t, ct) =>
{
    var spectator = new CCSPlayerController(1, 20);
    host.Run("bq", "7", "3", "0");
    host.Emit(new EventBombPlanted());
    var answer = ReadSum(ct);
    host.Emit(new EventPlayerChat((int)spectator.Index, answer));
    host.Emit(new EventPlayerChat((int)ct.Index, answer));
    Equal("ent_remove planted_c4", Server.Commands.Single());
    var drain = host.Timers.Single(timer => timer.Seconds == 1);
    var timeout = host.Timers.Single(timer => timer.Seconds == 45);
    drain.Dispatch();
    Equal(99, t.Pawn.Health);
    host.Emit(new EventRoundEnd());
    Equal(false, host.Timers.Any(timer => timer.Active));

    host.Emit(new EventRoundStart());
    host.Emit(new EventBombPlanted());
    host.Emit(new EventPlayerChat((int)ct.Index, ReadSum(ct)));
    drain.Dispatch(alreadyQueued: true);
    timeout.Dispatch(alreadyQueued: true);
    Equal(99, t.Pawn.Health);
    Equal(2, Server.Commands.Count);
    host.Timers.Last(timer => timer.Seconds == 45).Dispatch();
    Equal("css_slay @t", Server.Commands.Last());
    Equal(false, host.Timers.Any(timer => timer.Active));
});

Replay<BombQuizFeature>("map change cancels the delayed prompt and a queued answer timeout", (host, t, ct) =>
{
    host.Run("bq", "7");
    host.Emit(new EventBombPlanted());
    Equal(1, t.Notices.Count);
    Equal(0, ct.Notices.Count);
    host.EndMap();
    foreach (var timer in host.Timers.ToArray())
    {
        Equal(false, timer.Active);
        timer.Dispatch(alreadyQueued: true);
    }
    Equal(0, ct.Notices.Count);
    Equal(0, Server.Commands.Count);
});

Replay<BombQuizFeature>("round end during respawn stops further revivals", (host, t, ct) =>
{
    var teammate = new CCSPlayerController(3, 80);
    host.Run("bq", "7", "3", "0");
    host.Emit(new EventBombPlanted());
    ct.PawnIsAlive = teammate.PawnIsAlive = false;
    ct.OnRespawn = () => host.Emit(new EventRoundEnd());
    host.Emit(new EventPlayerChat((int)ct.Index, ReadSum(ct)));
    Equal(true, ct.PawnIsAlive);
    Equal(false, teammate.PawnIsAlive);
    Equal(false, host.Timers.Any(timer => timer.Active));
});

Replay<BleedFeature>("freeze, one timer, reconfiguration and map end", (host, t, ct) =>
{
    host.Emit(new EventRoundStart());
    host.Run("bleed", "t", "1", "-8");
    Equal(0, host.Timers.Count);
    host.Emit(new EventRoundFreezeEnd());
    host.Emit(new EventRoundFreezeEnd());
    var first = host.Timers.Single();
    first.Dispatch();
    Equal((92, 100), (t.Pawn.Health, ct.Pawn.Health));
    host.Run("bleed", "all", "1", "2147483647");
    first.Dispatch(alreadyQueued: true);
    Equal(92, t.Pawn.Health);
    host.Timers.Last().Dispatch();
    Equal(100, t.Pawn.Health);
    host.Run("bleed", "all", "1", "-10");
    var current = host.Timers.Last();
    host.EndMap();
    current.Dispatch(alreadyQueued: true);
    Equal((100, false), (t.Pawn.Health, current.Active));
    host.Emit(new EventRoundStart());
    host.Emit(new EventRoundFreezeEnd());
    host.Timers.Last().Dispatch();
    Equal(90, t.Pawn.Health);
});

Replay<SmokeFeature>("overlap and immunity, map end cancels damage and queued removal", (host, t, ct) =>
{
    host.Emit(new EventRoundStart());
    host.Run("smoke", "t", "3", "-5");
    var tick = host.Timers.Single();
    Utilities.Smokes[20] = new(20, t);
    Utilities.Smokes[21] = new(21, t);
    tick.Dispatch();
    Equal((95, 100), (t.Pawn.Health, ct.Pawn.Health));
    host.Immune = true;
    tick.Dispatch();
    Equal(95, t.Pawn.Health);
    host.Immune = false;
    host.Emit(new EventSmokegrenadeDetonate(t, 21));
    host.Timers.Last().Dispatch();
    var cleanup = host.Timers.Last();
    host.EndMap();
    tick.Dispatch(alreadyQueued: true);
    cleanup.Dispatch(alreadyQueued: true);
    Equal((95, false, true), (t.Pawn.Health, tick.Active, Utilities.Smokes[21].IsValid));
    host.Emit(new EventRoundStart());
    host.Timers.Last().Dispatch();
    Equal(90, t.Pawn.Health);
});

return failed == 0 ? 0 : 1;
