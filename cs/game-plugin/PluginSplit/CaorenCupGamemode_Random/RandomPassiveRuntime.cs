using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using System.Globalization;

namespace CaorenCup.Gamemodes.Random;

public static class RandomAttributes
{
    public const float MinimumKnifeSpeed = 125f;
    public const float MaximumWalkingSpeed = 750f;
    public const float MinimumBodyScale = 0.25f;
    public const float MaximumBodyScale = 2f;
    public const int SpeedPerBaseLevel = 5;
    public const int HealthPerBaseLevel = 12;
    public const float DamagePerBaseLevel = 1.03f;

    public static int UpgradedHealth(int nativeHealth, int levels) => nativeHealth + HealthPerBaseLevel * levels;
    public static float UpgradedSpeed(float nativeSpeed, int levels) => nativeSpeed + SpeedPerBaseLevel * levels;
    public static float UpgradedDamage(float nativeDamage, int levels) => nativeDamage * MathF.Pow(DamagePerBaseLevel, levels);

    public static float ApplyBaseModifiers(float baseline, float flatChange, float percentageChange) =>
        baseline + flatChange + baseline * percentageChange;

    public static int MaxHealth(int baseline, bool tank, int growth, int hardyLevel = 0, bool ant = false,
        bool partners = false, int extraHealth = 0)
    {
        var current = baseline + extraHealth + (tank ? 50 + Math.Clamp(growth, 0, 5) * 20 : 0) +
            (hardyLevel <= 6 ? Math.Max(0, hardyLevel) * 15 : RandomReferenceRules.Tier(hardyLevel - 6, 120, 160, 200)) + (partners ? 150 : 0);
        var value = ant ? current * 0.4 : current;
        return Math.Clamp((int)Math.Floor(value + 1e-9), 1, RandomThirdRules.NormalHealthCap);
    }

    public static float Speed(float baseline, bool tank, bool light, int lightGrowth,
        int knifeLevel, bool knifeActive, int smokeLevel, bool smokeActive, bool diagonal, bool holdingKnife,
        bool ant = false, bool sniper = false, int knifeBonus = 0, bool partners = false,
        int diagonalLevel = 1, int sniperLevel = 1, int extraSpeed = 0)
    {
        var percent = -(tank ? 0.12f : 0) + (light ? 0.05f + Math.Clamp(lightGrowth, 0, 5) * 0.05f : 0);
        if (knifeActive) percent += knifeLevel switch { 1 => 0.1f, 2 => 0.15f, _ => 0 };
        if (smokeActive) percent += smokeLevel switch { 1 => 0.30f, 2 => 0.50f, _ => 0 };
        if (diagonal) percent += RandomReferenceRules.Tier(diagonalLevel, 75, 125, 200) / 100f;
        var flat = (ant ? 50 : 0) + (sniper ? RandomReferenceRules.Tier(sniperLevel, 100, 150, 200) : 0)
            + knifeBonus + (partners ? 100 : 0) + extraSpeed;
        var result = ApplyBaseModifiers(baseline, flat, percent);
        return Math.Clamp(result, holdingKnife ? MinimumKnifeSpeed : 0, MaximumWalkingSpeed);
    }

    public static float BodyScale(float original, float percentageChange, bool ant = false) =>
        Math.Clamp(ApplyBaseModifiers(original, 0, percentageChange) * (ant ? 0.25f : 1f),
            original * MinimumBodyScale, original * MaximumBodyScale);

    public static float GunDamage(float baseDamage, int tankGrowth, bool light, float reduction, float otherChanges = 0, float flatChange = 0) =>
        Math.Max(0, ApplyBaseModifiers(baseDamage, flatChange,
            Math.Clamp(tankGrowth, 0, 5) * 0.02f - (light ? 0.10f : 0f) - reduction + otherChanges));

    public static float LightKnifeDamage(int growth) => 1.15f + Math.Clamp(growth, 0, 5) * 0.20f;

    public static float TimeDamageReduction(int level, double combatSeconds)
    {
        var seconds = RandomReferenceRules.Tier(level, 10, 8, 6);
        if (seconds == 0) return 0;
        var steps = (int)(Math.Max(0, combatSeconds) / seconds);
        return Math.Min(steps * 0.10f, RandomReferenceRules.Tier(level, 50, 60, 75) / 100f);
    }
}

public readonly record struct DeathInsuranceWindow(int Round, double Until)
{
    public static DeathInsuranceWindow AfterSave(int round, double now) => new(round, now + 0.5);

    public bool Blocks(int round, double now) => Round == round && now < Until;
}

public sealed partial class CaorenCupRandomPlugin
{
    private sealed class PassiveState(uint pawn, int baseHealth)
    {
        public readonly uint Pawn = pawn;
        public readonly int BaseHealth = baseHealth;
        public int AppliedMaxHealth = baseHealth;
        public uint Weapon;
        public bool WasKnife, InSmoke;
        public float Tag = 1, NativeTag = 1, SpeedMultiplier = 1;
        public double KnifeUntil, SmokeUntil, NextSmokeCheck, NextSmokeHeal, ForwardSince;
        public float? OriginalSize, AppliedSize;
        public readonly Queue<(double At, float Speed)> RunSamples = new();
        public DeathInsuranceWindow Insurance;
    }
    private readonly Dictionary<string, PassiveState> _passives = new();
    private readonly HashSet<(int Round, uint Pawn)> _deaths = [];
    private double _lastPassiveTick;
    private long _deathEventSequence;

    private HookResult OnSpawn(EventPlayerSpawn e, GameEventInfo info)
    {
        var player = e.Userid;
        if (!IsRunning || !Participant(player)) return HookResult.Continue;
        var id = Id(player!);
        var controller = player!.EntityHandle.Raw;
        RestorePlayerSize(player);
        ClearReferenceLife(player);
        _deaths.Remove((_match.Round, player.PlayerPawn.Raw));
        _passives.Remove(id);
        var round = _match.RoundId;
        var life = player.PlayerPawn.Raw;
        Server.NextFrame(() =>
        {
            if (!IsRunning || !_match.RoundOpen || round != _match.RoundId || !Participant(player) ||
                player.EntityHandle.Raw != controller || player.PlayerPawn.Raw != life) return;
            ApplyPawnAttributes(player);
            if (!ReviveProtected(player)) GiveRoundSupplies(player);
        });
        return HookResult.Continue;
    }

    private void ResetPassiveUsage(CCSPlayerController player, string key)
    {
        var id = Id(player);
        ResetCombatUsage(player, key);
        if (key is "" or "time_resist") _combatSeconds[id] = 0;
        ResetReferenceUsage(player, key);
        if (!_passives.TryGetValue(id, out var state)) return;
        if (key is "" or "knife_sprint") state.KnifeUntil = 0;
        if (key is "" or "death_insurance") state.Insurance = default;
        if (key is "" or "smoke_regen") state.NextSmokeHeal = 0;
        if (key is "" or "battering_ram")
        {
            state.ForwardSince = 0;
            state.RunSamples.Clear();
        }
    }

    private PassiveState Passive(CCSPlayerController player)
    {
        var id = Id(player);
        var pawn = player.PlayerPawn.Value!;
        if (!_passives.TryGetValue(id, out var state) || state.Pawn != pawn.EntityHandle.Raw)
            _passives[id] = state = new(pawn.EntityHandle.Raw, Math.Max(1, pawn.MaxHealth));
        return state;
    }

    private void ApplyPawnAttributes(CCSPlayerController player)
    {
        if (!Participant(player) || !player.PawnIsAlive || player.PlayerPawn.Value is not { Health: > 0 } pawn) return;
        var id = Id(player);
        var state = Passive(player);
        SyncGrenadeLimits(player, id);
        var light = _match.Level(id, RandomCatalog.Light) > 0;
        var ant = _match.Level(id, RandomCatalog.Ant) > 0;
        if (light || ant)
        {
            if (state.OriginalSize is null && pawn.CBodyComponent?.SceneNode is { } node)
            {
                var original = node.GetSkeletonInstance().Scale;
                if (float.IsFinite(original) && original > 0)
                {
                    state.OriginalSize = original;
                }
            }
            if (state.OriginalSize is { } initialSize)
            {
                var target = RandomAttributes.BodyScale(initialSize, light ? -0.20f - 0.04f * _match.Growth(id, RandomCatalog.Light) : 0f, ant);
                if (state.AppliedSize != target)
                {
                    SetPawnSize(pawn, target);
                    state.AppliedSize = target;
                }
            }
        }
        else RestorePlayerSize(player);
        var partners = PartnersBoosted(id);
        var tank = _match.Level(id, RandomCatalog.Tank) > 0;
        var growth = _match.Growth(id, RandomCatalog.Tank);
        var baseline = PlayerBaseHealth(id, state);
        var extraHealth = ReferenceHealthBonus(player) + Legacy(id).Health + _overheal.GetValueOrDefault(id);
        var bonus = extraHealth + (tank ? growth * 20 : 0) + (partners ? 150 : 0);
        if (ApplySpecialHealth(player, pawn, state, id, bonus)) return;
        var maximum = RandomAttributes.MaxHealth(baseline, tank, growth, ant: ant, partners: partners, extraHealth: extraHealth);
        SetPassiveHealth(pawn, state, maximum, true);
    }

    private int PlayerBaseHealth(string id, PassiveState state) =>
        RandomAttributes.UpgradedHealth(state.BaseHealth, _match.BaseLevels(id).Health);

    private void RestorePlayerSize(CCSPlayerController player)
    {
        if (player.PlayerPawn.Value is not { IsValid: true } pawn ||
            !_passives.TryGetValue(Id(player), out var state) || state.Pawn != pawn.EntityHandle.Raw ||
            state.OriginalSize is not { } original || pawn.CBodyComponent?.SceneNode is null) return;
        SetPawnSize(pawn, original);
        state.OriginalSize = state.AppliedSize = null;
    }

    private static void SetPawnSize(CCSPlayerPawn pawn, float scale)
    {
        if (pawn.CBodyComponent?.SceneNode is not { } node) return;
        // Use the existing scale/input order. Keep the absolute transform in sync
        // and re-link the same world position, without changing view or velocity.
        node.GetSkeletonInstance().Scale = scale;
        pawn.AcceptInput("SetScale", null, null, scale.ToString("R", CultureInfo.InvariantCulture));
        node.AbsScale = (node.PParent?.AbsScale ?? 1f) * scale;
        if (pawn.AbsOrigin is { } position)
            pawn.Teleport(new Vector(position.X, position.Y, position.Z), null, null);
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_CBodyComponent");
    }

    private void TickPassives()
    {
        var now = Server.CurrentTime;
        var elapsed = _lastPassiveTick == 0 ? 0 : Math.Clamp(now - _lastPassiveTick, 0, 0.1);
        _lastPassiveTick = now;
        if (!IsRunning || !_match.RoundOpen) return;
        var combat = Rules() is { WarmupPeriod: false, FreezePeriod: false };
        var players = Utilities.GetPlayers().Where(player => Participant(player) && player.PawnIsAlive).ToArray();
        if (combat) SampleBattle(players, now);
        _visuals.Expire(now);
        SyncVisualReservations();
        TickThirdBatch(players, combat, now);
        TickReferenceWeapons(players);
        EnsureReferenceNeutralChickens(players, now);
        if (combat)
        {
            TickReferenceBleed(now);
            TickReferenceSmoke(players, now);
            TickReferenceEntities(players, now);
        }
        foreach (var player in players)
        {
            // A preceding bleed, explosion or smoke tick may have killed this actor.
            if (!player.IsValid || !player.PawnIsAlive ||
                player.PlayerPawn.Value is not { IsValid: true, Health: > 0 } pawn) continue;
            var id = Id(player);
            var state = Passive(player);
            ApplyPawnAttributes(player);
            if (combat)
            {
                TickSecondPassive(player, pawn, id, now);
                TickReferenceGrenade(player, now);
                ObserveReferencePosition(player, pawn, now);
                TickReferenceSilence(player, pawn, now);
                TickCombatState(player, now);
                TickRocket(player, pawn, (float)elapsed);
            }
            // 当前服务器实测原版受击速度每秒恢复0.4，移速加成与此归一量分层保存。
            state.Tag = Math.Min(1, state.Tag + (float)elapsed * 0.4f);
            if (combat) _combatSeconds[id] = _combatSeconds.GetValueOrDefault(id) + elapsed;
            var weapon = pawn.WeaponServices?.ActiveWeapon.Value;
            var knife = weapon is not null && (weapon.DesignerName.Contains("knife", StringComparison.Ordinal) ||
                weapon.DesignerName.Contains("bayonet", StringComparison.Ordinal));
            if (weapon is not null && state.Weapon != weapon.EntityHandle.Raw)
            {
                if (state.Weapon != 0 && knife && !state.WasKnife && _match.Level(id, "knife_sprint") > 0)
                    state.KnifeUntil = now + 2;
                if (!knife) state.KnifeUntil = 0;
                state.Weapon = weapon.EntityHandle.Raw;
                state.WasKnife = knife;
            }
            if (combat) Ram(player, state, knife, now);
            if (now >= state.NextSmokeCheck && (_match.Level(id, "smoke_haste") > 0 || _match.Level(id, "smoke_regen") > 0))
            {
                state.NextSmokeCheck = now + 0.1;
                var origin = pawn.AbsOrigin;
                var wasInSmoke = state.InSmoke;
                state.InSmoke = origin is not null && CaorenCupSmokeCoverage.Contains(new(origin.X, origin.Y, origin.Z + 36));
                if (state.InSmoke)
                {
                    if (MatchJournal.Enabled && !wasInSmoke && combat && _match.Level(id, "smoke_haste") > 0)
                        RecordCardFact(id, "smoke_haste", "hasteEntries");
                    if (state.NextSmokeHeal == 0) state.NextSmokeHeal = now + 1;
                    if (combat && now >= state.NextSmokeHeal)
                    {
                        state.NextSmokeHeal = now + 1;
                        var level = _match.Level(id, "smoke_regen");
                        var cap = RandomReferenceRules.Tier(level, 100, 200, 300);
                        var amount = Math.Min(RandomReferenceRules.Tier(level, 15, 30, 50), Math.Min(
                            Math.Max(0, cap - _match.Usage(id, "smoke_regen").Used), Math.Max(0, pawn.MaxHealth - pawn.Health)));
                        if (level > 0 && amount > 0) Effect(id, "smoke_regen", cap, 0, () => Heal(pawn, amount, "smoke_regen") > 0, amount);
                    }
                }
                else
                {
                    state.NextSmokeHeal = 0;
                    if (wasInSmoke) state.SmokeUntil = now + 2;
                }
            }
            ApplyMovement(player, state, knife, now);
            if (combat) SyncPlayerVisuals(player, id, state, now);
        }
    }

    private void ApplyMovement(CCSPlayerController player, PassiveState state, bool knife, double now)
    {
        var pawn = player.PlayerPawn.Value!;
        var weapon = pawn.WeaponServices?.ActiveWeapon.Value?.As<CCSWeaponBase>();
        var baseline = weapon?.VData?.MaxSpeed.Values[Math.Clamp((int)weapon.WeaponMode, 0, 1)] ?? 250;
        if (baseline <= 0) return;
        var buttons = player.Buttons;
        var diagonal = ((buttons & PlayerButtons.Forward) != 0) != ((buttons & PlayerButtons.Back) != 0) &&
            ((buttons & PlayerButtons.Moveleft) != 0) != ((buttons & PlayerButtons.Moveright) != 0);
        state.SpeedMultiplier = MovementSpeed(player, state, baseline, knife, diagonal, IsSniper(weapon?.DesignerName), now) / baseline;
        var value = state.SpeedMultiplier * state.Tag;
        if (MathF.Abs(pawn.VelocityModifier - value) > 0.0001f)
            CaorenCupPlayerMovement.SetMultiplier(pawn, value);
    }

    private float MovementSpeed(CCSPlayerController player, PassiveState state, float baseline,
        bool knife, bool diagonal, bool sniper, double now, bool switchingToKnife = false)
    {
        var id = Id(player);
        var upgradedBase = RandomAttributes.UpgradedSpeed(baseline, _match.BaseLevels(id).Speed);
        var extra = ReferenceOverdrivePhase(player) switch { 1 => 100, -1 => -60, _ => 0 };
        extra += Legacy(id).Speed + (DuelBoosted(id, now) ? 80 : 0);
        var diagonalLevel = diagonal ? _match.Level(id, "diagonal_speed") : 0;
        var sniperLevel = sniper ? _match.Level(id, RandomCatalog.Sniper) : 0;
        return RandomAttributes.Speed(upgradedBase, _match.Level(id, RandomCatalog.Tank) > 0,
            _match.Level(id, RandomCatalog.Light) > 0, _match.Growth(id, RandomCatalog.Light),
            _match.Level(id, "knife_sprint"), knife && (switchingToKnife || now < state.KnifeUntil),
            _match.Level(id, "smoke_haste"), state.InSmoke || now < state.SmokeUntil,
            diagonalLevel > 0, knife, _match.Level(id, RandomCatalog.Ant) > 0, sniperLevel > 0,
            KnifeSpeedBonus(player, knife, now), PartnersBoosted(id), diagonalLevel, sniperLevel, extra);
    }

    private void NormalizeMovementForDamage(CCSPlayerController player)
    {
        var state = Passive(player);
        // 引擎先以原版归一量处理命中减速，避免基础移速被当成上一发的减速。
        player.PlayerPawn.Value!.VelocityModifier = state.Tag;
    }

    private void FinishMovementDamage(CCSPlayerController player)
    {
        var state = Passive(player);
        state.NativeTag = state.Tag = Math.Clamp(player.PlayerPawn.Value!.VelocityModifier, 0, 1);
        CaorenCupPlayerMovement.SetMultiplier(player.PlayerPawn.Value!, state.SpeedMultiplier * state.Tag);
    }

    public void ApplyTagging(CCSPlayerController player, Func<float, float> adjust)
    {
        if (!IsRunning || !_match.RoundOpen || !Participant(player) || !player.PawnIsAlive) return;
        var state = Passive(player);
        state.Tag = Math.Clamp(adjust(state.NativeTag), 0, 1);
        CaorenCupPlayerMovement.SetMultiplier(player.PlayerPawn.Value!, state.SpeedMultiplier * state.Tag);
    }

    private void GrowOnKill(CCSPlayerController victim, CCSPlayerController killer)
    {
        var pawn = victim.PlayerPawn.Raw;
        foreach (var player in Utilities.GetPlayers().Where(Participant).Where(player => player.TeamNum == killer.TeamNum))
        {
            var id = Id(player);
            var killed = player.Slot == killer.Slot;
            var damage = _directDamage.GetValueOrDefault((id, pawn));
            if ((killed || damage >= 26) && _match.AddGrowth(id, RandomCatalog.Tank))
            {
                int before = player.PlayerPawn.Value?.Health ?? 0;
                ApplyPawnAttributes(player);
                if (Capturing)
                {
                    _match.MaxCombat(id, "layer", _match.Growth(id, RandomCatalog.Tank), RandomCatalog.Tank);
                    _match.Combat(id, "healing", Math.Max(0, (player.PlayerPawn.Value?.Health ?? 0) - before), RandomCatalog.Tank);
                }
            }
            if ((killed || damage >= 41) && _match.AddGrowth(id, RandomCatalog.Light))
            {
                ApplyPawnAttributes(player);
                if (Capturing) _match.MaxCombat(id, "layer", _match.Growth(id, RandomCatalog.Light), RandomCatalog.Light);
            }
            _directDamage.Remove((id, pawn));
        }
    }

    private void RestoreAttributes()
    {
        foreach (var player in Utilities.GetPlayers().Where(Actor)) RestorePlayerSize(player);
        foreach (var player in Utilities.GetPlayers().Where(Participant))
        {
            if (player.PlayerPawn.Value is not { IsValid: true } pawn ||
                !_passives.TryGetValue(Id(player), out var state) || state.Pawn != pawn.EntityHandle.Raw) continue;
            pawn.MaxHealth = state.BaseHealth;
            pawn.Health = Math.Min(pawn.Health, state.BaseHealth);
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iMaxHealth");
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
            CaorenCupPlayerMovement.SetMultiplier(pawn, state.Tag);
        }
        _passives.Clear();
    }
}
