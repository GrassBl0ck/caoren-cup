using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

// A timed game owns the team objective. Only actual player_death events
// advance it; a lethal-looking hit can still be cancelled by a modifier.
internal sealed class ArenaScore(int game)
{
    internal readonly record struct Credit(int Points, bool Award, bool NewDeath);
    private readonly int[] totals = new int[4];
    private readonly HashSet<uint> dead = [];
    public int Duration => game == 41 ? 120 : 90;
    public int Wait => game == 41 ? 3 : 2;
    public int Terrorists => totals[2];
    public int Counter => totals[3];
    public int? Winner { get; private set; }

    public void Spawn(uint seat) => dead.Remove(seat);

    public Credit Death(uint seat, int team, int killerTeam, bool suicide, bool airborne, bool bank,
        bool king, bool regicide, bool headshot)
    {
        if (Winner != null || team is not (2 or 3) || !dead.Add(seat)) return default;
        bool enemy = !suicide && killerTeam == 5 - team;
        int points = game == 42 && suicide ? -1 : !enemy ? 0 : game switch
        {
            17 when airborne => 2,
            23 when bank => 2,
            41 => !king ? 0 : regicide ? 3 : 1,
            42 => headshot ? 1 : 0,
            _ => 1
        };
        if (points != 0) totals[suicide ? team : killerTeam] += points;
        return new(points, points != 0 && game is (17 or 23 or 41 or 42), true);
    }

    public bool Finish(double time)
    {
        if (Winner != null || time < Duration) return false;
        Winner = CarnivalRules.Winner(Terrorists, Counter);
        return true;
    }
}

internal sealed partial class ArenaRound(int game, ChaosContext context) : ChaosRoundModule
{
    private readonly ArenaScore score = new(game);
    private readonly Dictionary<uint, (uint Striker, string Thrower, bool Extreme, int Tick)> _returns = [];
    private readonly Dictionary<uint, Life> lives = [];
    private readonly Stack<Action> cleanup = new();
    private bool ready, started, disposed, eliminated, fallback;
    private double deadline;
    private uint collisionVictim;
    private (uint Proxy, int Duration, float Start)? previousClock;
    private readonly uint[] rulers = new uint[4];
    private readonly HashSet<string> crowned = new();
    internal override bool Settled => score.Winner != null;
    private double Now => context.Time;
    private bool Active => started && !disposed && !Settled && context.Playing && Now < score.Duration;

    private sealed class Life
    {
        public uint Pawn;
        public int Team;
        public bool Equipped, RestoreKit, PendingPurchase;
        public double RespawnAt = double.PositiveInfinity;
        public double RetryAt;
        public string[] Items = [];
        public int? Money;
        public int Maximum, Armor;
        public bool Helmet;
        public float? Scale;
        public float Speed;
        public bool SpeedChanged;
        public GravityState? Gravity;
        public double ShieldUntil, HoverUntil, HoverReady, DiveReady, ZeusReady, BuffUntil, GrenadeDue;
        public int Pushes, Streak, Throws;
        public bool Diving, Waiting;
        public PlayerButtons Buttons;
        public Vec Momentum;
        public double GroundSince = -1, NextLaunch, RamReady, DamageReady;
        public uint LastPusher;
        public double PushedUntil;
        public int ShotTick = -1;
        public bool HitHead;
        public double LastSwing, NextWeaponCheck, ZeusRetryAt;
        public int HitTick = -1;
    }

    private static bool Participant(CCSPlayerController? p) =>
        p is { IsValid: true, IsHLTV: false, TeamNum: 2 or 3 } &&
        (p.IsBot || p.Connected == PlayerConnectedState.Connected);

    private static bool Alive(CCSPlayerController? p) => Participant(p) && p!.PawnIsAlive &&
        p.PlayerPawn.Value is { IsValid: true, Health: > 0, AbsOrigin: not null };

    private static uint Key(CCSPlayerController p) => p.EntityHandle.Raw;
    private static CCSPlayerController? Owner(CCSPlayerPawn pawn) => pawn.Controller.Value?.As<CCSPlayerController>();
    private static CCSPlayerController? Attacker(CTakeDamageInfo info) => info.Attacker.Value switch
    {
        { IsValid: true, DesignerName: "player" } p => Owner(p.As<CCSPlayerPawn>()),
        { IsValid: true, DesignerName: "cs_player_controller" } p => p.As<CCSPlayerController>(),
        _ => null
    };

    private static Vec Pos(CCSPlayerPawn pawn) => VecOf(pawn.AbsOrigin!);
    private static Vec VecOf(Vector v) => new(v.X, v.Y, v.Z);
    private static Vector Native(Vec v) => new(v.X, v.Y, v.Z);
    private static bool Air(CCSPlayerPawn pawn) => (pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) == 0;

    private static Vec Aim(CCSPlayerPawn pawn)
    {
        float yaw = pawn.EyeAngles.Y * MathF.PI / 180;
        float pitch = pawn.EyeAngles.X * MathF.PI / 180;
        return new(MathF.Cos(yaw) * MathF.Cos(pitch), MathF.Sin(yaw) * MathF.Cos(pitch), -MathF.Sin(pitch));
    }

    internal override void Prepare()
    {
        context.Set("mp_ignore_round_win_conditions", 1);
        context.Set("mp_give_player_c4", 0);
        foreach (var name in new[] { "mp_death_drop_grenade", "mp_death_drop_gun", "mp_death_drop_taser",
            "mp_death_drop_defuser", "mp_death_drop_healthshot" })
            if (NumericCvar.Available(name, 0)) context.Set(name, 0);
        if (Exclusive) context.Set("mp_buytime", 0);
        if (game == 33) deck.Rotate(0, false);
        if (game is 17 or 23 or 27) context.Set("sv_falldamage_scale", 0);
        switch (game)
        {
            case 17:
                context.Set("sv_gravity", 200);
                context.Set("sv_infinite_ammo", 1);
                break;
            case 19:
                context.Set("sv_friction", 0);
                context.Set("sv_accelerate", 0);
                context.Set("sv_airaccelerate", 0);
                break;
            case 23:
                context.Set("sv_gravity", 400);
                cleanup.Push(context.Inventory.Apply("restrict", 3));
                break;
            case 27:
                context.Set("sv_gravity", 800);
                context.Set("sv_infinite_ammo", 2);
                break;
            case 42:
                context.Set("weapon_accuracy_nospread", 1);
                break;
        }
    }

    internal override void Start()
    {
        if (started || disposed) return;
        ready = started = true;
        var proxy = Rules();
        if (proxy?.GameRules is { } rules)
        {
            previousClock = (proxy.EntityHandle.Raw, rules.RoundTime, rules.RoundStartTime);
            rules.RoundTime = score.Duration;
            rules.RoundStartTime = Server.CurrentTime;
            Utilities.SetStateChanged(proxy, "CCSGameRulesProxy", "m_pGameRules");
        }
        if (game == 27) ScheduleGravity();
        Tick();
    }

    private static CCSGameRulesProxy? Rules() =>
        Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault();

    internal override void Event(GameEvent ev)
    {
        if (disposed || Settled) return;
        switch (ev)
        {
            case EventRoundStart:
                ready = true;
                break;
            case EventPlayerSpawn { Userid: { } p } when Participant(p):
                Spawned(p);
                break;
            case EventItemPurchase { Userid: { } p } when !Exclusive && Participant(p):
                if (lives.TryGetValue(Key(p), out var life)) life.PendingPurchase = true;
                break;
            case EventItemPickup { Userid: { } p } when !Exclusive && Participant(p):
                if (lives.TryGetValue(Key(p), out var buyer)) buyer.PendingPurchase = true;
                break;
            case EventPlayerDeath { Userid: { } p } death when Active && Participant(p):
                Died(p, death);
                break;
            case EventWeaponFire { Userid: { } p } fire when Active && Alive(p):
                Fired(p, fire.Weapon);
                break;
            case EventGrenadeThrown { Userid: { } p } when Active && Participant(p):
                if (!lives.TryGetValue(Key(p), out var actor)) break;
                if (game == 23) actor.ShieldUntil = 0;
                if (game == 36) actor.GrenadeDue = Now + 5;
                break;
        }
    }

    private void Died(CCSPlayerController victim, EventPlayerDeath death)
    {
        uint seat = Key(victim);
        var attacker = death.Attacker;
        var killer = Participant(attacker) ? attacker : null;
        bool self = killer?.Slot == victim.Slot || game == 42 && killer == null;
        bool king = game == 41 && rulers[victim.TeamNum] == seat;
        bool regicide = king && killer != null && rulers[killer.TeamNum] == Key(killer);
        bool airborne = game == 17 && killer?.PlayerPawn.Value is { } a && victim.PlayerPawn.Value is { } b && Air(a) && Air(b);
        bool reflected = bankKills.Remove(seat);
        var result = score.Death(seat, victim.TeamNum, killer?.TeamNum ?? 0, self, airborne,
            reflected, king, regicide, death.Headshot);
        if (!result.NewDeath) return;
        if (context.Evidence.Row(victim) is { } dead)
        {
            var scorer = context.Evidence.Row(killer);
            if (king) context.Evidence.Regicide(dead, scorer, regicide);
            if (game == 36 && result.Points > 0 && scorer != null &&
                _returns.Remove(seat, out var strike) && strike.Striker == Key(killer!) && strike.Tick == Server.TickCount)
                context.Evidence.StrikeKill(scorer, dead, strike.Thrower, strike.Extreme);
        }
        if (lives.TryGetValue(seat, out var life))
        {
            life.RespawnAt = Now + score.Wait;
            life.Waiting = true;
            life.ShieldUntil = 0;
            life.Streak = 0;
            life.BuffUntil = 0;
            life.ShotTick = life.HitTick = -1;
            life.RestoreKit = true;
            RestoreBody(victim, life);
        }
        ClearMarkers(seat);
        if (king) rulers[victim.TeamNum] = 0;
        if (result.Award) context.Points(self ? victim : killer!, result.Points);
        if (killer == null) return;
        if (result.Points > 0)
        {
            if (game == 33) QueueRotation();
            if (game == 28 && lives.TryGetValue(Key(killer), out var zeus)) zeus.ZeusReady = 0;
            if (game == 36 && extremeKills.Remove(seat)) context.Bonus(killer, 30, "极限拍击");
            if (game == 19 && collisionVictim == seat) context.Bonus(killer, 30, "击退撞墙");
            if (regicide && Alive(killer))
            {
                var pawn = killer.PlayerPawn.Value!;
                Health(pawn, Math.Min(pawn.MaxHealth, pawn.Health + 200));
            }
        }
    }

    internal override void Tick()
    {
        if (!ready || disposed) return;
        if (started && score.Finish(Now))
        {
            ClearProjectiles();
            ClearAllMarkers();
            context.Evidence.Objective = $"T {score.Terrorists} : {score.Counter} CT · " +
                (context.Pick.Game.Win == "points" ? "积分" : "击杀");
            deadline = Now + 1.5;
            ChaosChat.Global($"时间到，T {score.Terrorists} : {score.Counter} CT，" +
                (score.Winner == 0 ? "平局。" : score.Winner == 2 ? "T 获胜。" : "CT 获胜。"));
        }
        var roster = Utilities.GetPlayers().Where(Participant).ToArray();
        if (Settled)
        {
            Settle(roster);
            return;
        }
        ExpireLines(Now);
        foreach (var p in roster) UpdateLife(p);
        if (!Active) return;
        var living = roster.Where(Alive).ToArray();
        if (game == 41) ChooseKings(living);
        if (game == 27) GravityTick();
        if (game == 33) RotationTick(living);
        if (game is 23 or 36) ProjectileTick(living);
        if (game is 28 or 41) SyncMarkers(living);
        foreach (var p in living)
            if (Alive(p) && lives.TryGetValue(Key(p), out var life) && life.Equipped) UpdatePlayer(p, life, living);
    }

    internal override string Hud(CCSPlayerController p)
    {
        if (!Active || !Participant(p) || !lives.TryGetValue(Key(p), out var life)) return "";
        var hint = life.Waiting ? $"{(int)Math.Ceiling(Math.Max(0, life.RespawnAt - Now))} 秒复活" : Hint(p, life);
        return $"T {score.Terrorists} : {score.Counter} CT · {(int)Math.Ceiling(score.Duration - Now)} 秒 · {hint}";
    }

    // Use native elimination, as the engine can overwrite a direct scoreboard edit.
    private void Settle(CCSPlayerController[] roster)
    {
        if (fallback || Rules()?.GameRules is not { RoundWinStatus: 0 } rules) return;
        int winner = score.Winner!.Value;
        if (winner == 0 || Now >= deadline)
        {
            fallback = true;
            rules.TerminateRound(5, winner == 0 ? RoundEndReason.RoundDraw :
                winner == 2 ? RoundEndReason.TerroristsWin : RoundEndReason.CTsWin);
            return;
        }
        if (eliminated) return;
        if (!roster.Any(p => p.TeamNum == winner && Alive(p)))
        {
            if (roster.FirstOrDefault(p => p.TeamNum == winner) is { } waiting &&
                lives.TryGetValue(Key(waiting), out var life) && life.RetryAt <= Now)
            {
                life.RetryAt = Now + .5;
                waiting.Respawn();
            }
            return;
        }
        eliminated = true;
        context.Set("mp_ignore_round_win_conditions", 0);
        foreach (var p in roster.Where(p => p.TeamNum != winner && Alive(p)))
            p.CommitSuicide(false, true);
    }

    internal override void Leave(CCSPlayerController p)
    {
        if (!p.IsValid) return;
        var key = Key(p);
        ClearMarkers(key);
        bankKills.Remove(key);
        extremeKills.Remove(key);
        if (lives.Remove(key, out var life))
        {
            if (rulers[life.Team] == key) rulers[life.Team] = 0;
            Restore(p, life);
        }
    }

    public override void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (!Settled && previousClock is { } old &&
            new CHandle<CCSGameRulesProxy>(old.Proxy).Value is { IsValid: true, GameRules: { RoundWinStatus: 0 } rules } proxy &&
            rules.RoundTime == score.Duration)
        {
            rules.RoundTime = old.Duration;
            rules.RoundStartTime = old.Start;
            Utilities.SetStateChanged(proxy, "CCSGameRulesProxy", "m_pGameRules");
        }
        // A failed entity release must not strand a different player's temporary changes.
        var errors = new List<Exception>();
        void Release(Action action)
        {
            try { action(); }
            catch (Exception error) { errors.Add(error); }
        }
        foreach (var p in Utilities.GetPlayers().Where(p => p.IsValid && lives.ContainsKey(Key(p))))
            Release(() => Leave(p));
        Release(ClearProjectiles);
        Release(ClearAllMarkers);
        foreach (var item in loans) Release(() => context.Inventory.Loans.Return(item));
        loans.Clear();
        while (cleanup.TryPop(out var restore)) Release(restore);
        foreach (var life in lives.Values)
        {
            Release(() => RestoreGravity(life));
            Release(() => ReleaseSize(life));
        }
        lives.Clear();
        if (errors.Count > 0) throw new AggregateException("限时玩法恢复未完成", errors);
    }
}
