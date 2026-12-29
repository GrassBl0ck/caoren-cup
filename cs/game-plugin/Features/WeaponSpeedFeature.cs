using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using System;
using CaorenCup.Contracts;

namespace CaorenCup.Features;

public partial class WeaponSpeedFeature : ICaorenFeature
{
    public string FeatureName => "武器速度控制 (WeaponSpeed)";

    private CaorenCupPlugin _plugin = null!;
    private WeaponSpeedRuntimeSettings _settings = new();
    private readonly PlayerWeaponSpeedState[] _states = new PlayerWeaponSpeedState[65];

    private sealed class WeaponSpeedRuntimeSettings
    {
        public bool Enabled { get; set; } = false;
        public string Target { get; set; } = "all";

        // 100 = 原版；200 = 2倍；50 = 半速
        public float SwitchSpeedPercent { get; set; } = 100.0f;
        public float FireSpeedPercent { get; set; } = 100.0f;
    }

    private sealed class PlayerWeaponSpeedState
    {
        public string LastWeaponName { get; set; } = "";
        public uint LastWeaponHandle { get; set; }

        public bool SwitchPending { get; set; }
        public int SwitchToken { get; set; }

        // 后坐力补偿用：记录开火前一帧的后坐力状态
        public bool HasLastAimPunchAngle { get; set; } = false;
        public QAngle LastAimPunchAngle { get; set; } = new(0, 0, 0);

        public bool HasLastAimPunchVelocity { get; set; } = false;
        public QAngle LastAimPunchVelocity { get; set; } = new(0, 0, 0);

        public bool HasLastViewPunchAngle { get; set; } = false;
        public QAngle LastViewPunchAngle { get; set; } = new(0, 0, 0);

        public int RecoilShotToken { get; set; } = 0;
        public int LastCompensatedRecoilToken { get; set; } = 0;
    }

    // 冷却属于武器而非玩家。换人、重开或再次切回时，同一截止刻只处理一次。
    private readonly Dictionary<(uint Weapon, bool Secondary), int> _scaledUntil = new();
    private int _lastCleanupTick;

    private const int MaxScalableAttackDelayTicks = 192;

    public void Init(CaorenCupPlugin plugin)
    {
        _plugin = plugin;

        ResetPlayerStates();

        _plugin.AddCommand("css_wspd", "武器速度控制: /wspd <t/ct/all/0> <switchSpeed> <fireSpeed>", OnCommand);
        _plugin.AddCommand("wspd", "武器速度控制: /wspd <t/ct/all/0> <switchSpeed> <fireSpeed>", OnCommand);

        _plugin.RegisterListener<Listeners.OnTick>(OnTick);
        _plugin.RegisterEventHandler<EventWeaponFire>(OnWeaponFire, HookMode.Post);

        _plugin.RegisterListener<Listeners.OnMapEnd>(() =>
        {
            ResetPlayerStates();
            // 新地图可能重用武器句柄和截止刻。
            _scaledUntil.Clear();
            _lastCleanupTick = 0;
        });
        _plugin.RegisterEventHandler<EventRoundStart>((_, _) =>
        {
            ResetPlayerStates();
            return HookResult.Continue;
        });
        _plugin.RegisterEventHandler<EventPlayerSpawn>(OnPlayerSpawn);
        _plugin.RegisterEventHandler<EventPlayerDisconnect>(OnPlayerDisconnect);
    }

    // 延迟切枪和后坐力回调持有旧状态引用，替换后不能再写入。
    private void ResetPlayerStates()
    {
        for (int i = 0; i < _states.Length; i++)
            _states[i] = new PlayerWeaponSpeedState();
    }

    private HookResult OnPlayerSpawn(EventPlayerSpawn @event, GameEventInfo info)
    {
        var p = @event.Userid;
        if (p != null && p.IsValid && p.Slot >= 0 && p.Slot < _states.Length)
            _states[p.Slot] = new PlayerWeaponSpeedState();
        return HookResult.Continue;
    }

    private HookResult OnPlayerDisconnect(EventPlayerDisconnect @event, GameEventInfo info)
    {
        var p = @event.Userid;
        if (p != null && p.Slot >= 0 && p.Slot < _states.Length)
            _states[p.Slot] = new PlayerWeaponSpeedState();
        return HookResult.Continue;
    }

    public void OnConfigParsed(CaorenCupConfig config)
    {
        // 独立运行版，不写入 CaorenCup.json。
    }

    public void OnUnload()
    {
        SetEnabled(false);
    }

    public void SetEnabled(bool enabled)
    {
        _settings.Enabled = enabled;

        if (!enabled) ResetPlayerStates();
    }

    private void OnCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            CaorenCupUtils.PrintToChat(player, "你没有权限使用此指令。");
            return;
        }

        if (info.ArgCount == 1)
        {
            PrintUsage(player);
            return;
        }

        string target = info.GetArg(1).Trim().ToLowerInvariant();

        if (target == "0" || target == "off" || target == "disable")
        {
            if (info.ArgCount != 2)
            {
                PrintUsage(player);
                return;
            }

            _plugin.TakeOverTemporary("speed");
            SetEnabled(false);
            CaorenCupUtils.PrintToChatAll($"{ChatColors.Red}武器速度控制已禁用。");
            return;
        }

        if (target != "t" && target != "ct" && target != "all")
        {
            PrintUsage(player);
            return;
        }

        if (info.ArgCount is < 4 or > 5 || (info.ArgCount == 5 && !CaorenCupUtils.TryParseOptionalFloat(info.GetArg(4), 0, out _)))
        {
            PrintUsage(player);
            return;
        }

        if (!CaorenCupUtils.TryParseOptionalFloat(info.GetArg(2), _settings.SwitchSpeedPercent, out float switchSpeed))
        {
            PrintUsage(player);
            return;
        }

        if (!CaorenCupUtils.TryParseOptionalFloat(info.GetArg(3), _settings.FireSpeedPercent, out float fireSpeed))
        {
            PrintUsage(player);
            return;
        }

        switchSpeed = Math.Clamp(switchSpeed, 10.0f, 500.0f);
        fireSpeed = Math.Clamp(fireSpeed, 10.0f, 500.0f);

        _plugin.TakeOverTemporary("speed");
        _settings.Enabled = true;
        _settings.Target = target;
        _settings.SwitchSpeedPercent = switchSpeed;
        _settings.FireSpeedPercent = fireSpeed;

        ResetPlayerStates();

        CaorenCupUtils.PrintToChatAll(
            $"{ChatColors.Green}武器速度控制已启用！{ChatColors.Default} " +
            $"目标:{ChatColors.Green}{GetTargetDisplayName(target)}{ChatColors.Default} | " +
            $"切枪:{ChatColors.Green}{switchSpeed:F0}%{ChatColors.Default} | " +
            $"射击:{ChatColors.Green}{fireSpeed:F0}%{ChatColors.Default}"
        );

        if (info.ArgCount >= 5)
        {
            Reply(player, $"{ChatColors.Yellow}提示：新版已移除换弹速度参数，第三个速度参数会被忽略。");
        }
    }

    private static void PrintUsage(CCSPlayerController? player) =>
        CaorenCup.Contracts.CaorenCupCommandHelp.Reply(player, "/wspd");

    private void OnTick()
        => _plugin.MeasurePerformance("WeaponSpeed.OnTick", OnTickCore);

    private void OnTickCore()
    {
        if (!_settings.Enabled && !CaorenCupPlugin.MayHavePersonalEffects) return;
        int now = Server.TickCount;
        if (now < _lastCleanupTick)
            _scaledUntil.Clear();
        if (now < _lastCleanupTick || now - _lastCleanupTick >= 256)
        {
            foreach (var entry in _scaledUntil)
                if (entry.Value <= now) _scaledUntil.Remove(entry.Key);
            _lastCleanupTick = now;
        }

        foreach (var player in Utilities.GetPlayers())
        {
            if (player == null || !player.IsValid || player.IsHLTV || !player.PawnIsAlive)
                continue;

            if (!TryGetSpeeds(player, out var switchSpeed, out var fireSpeed))
                continue;

            if (player.Slot < 0 || player.Slot >= _states.Length)
                continue;

            var pawn = player.PlayerPawn.Value;
            if (pawn == null || !pawn.IsValid)
                continue;

            var weapon = pawn.WeaponServices?.ActiveWeapon.Value;
            if (weapon == null || !weapon.IsValid)
                continue;

            string weaponName = NormalizeWeaponName(weapon.DesignerName);
            if (string.IsNullOrEmpty(weaponName))
                continue;

            var state = _states[player.Slot];

            ProcessSwitchSpeed(player, weapon, weaponName, state, switchSpeed, fireSpeed);
            if (!state.SwitchPending)
                ProcessFireSpeed(weapon, weaponName, fireSpeed);

            // 记录这一帧的后坐力，给下一次 weapon_fire 当作“开火前基准”
            UpdateObservedRecoil(pawn, state);
        }
    }

    private HookResult OnWeaponFire(EventWeaponFire @event, GameEventInfo info)
    {
        var actor = @event.Userid;
        var personal = actor is { IsValid: true } ? CaorenCupPlayerEffectsAccess.Get(actor) : null;
        if (personal is null && !_settings.Enabled) return HookResult.Continue;

        // 100% 或更低射速时，不做后坐力补偿。
        // 主要解决“射速加快后后坐力过大”的问题。
        if (personal is null ? _settings.FireSpeedPercent <= 100.0f + 0.01f : personal.RecoilMultiplier >= 1)
            return HookResult.Continue;

        var player = @event.Userid;
        if (player == null || !player.IsValid || personal is null && player.IsBot || !player.PawnIsAlive)
            return HookResult.Continue;

        if (personal is null && !IsTarget(player))
            return HookResult.Continue;

        if (player.Slot < 0 || player.Slot >= _states.Length)
            return HookResult.Continue;

        var pawn = player.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid)
            return HookResult.Continue;

        var weapon = pawn.WeaponServices?.ActiveWeapon.Value;
        if (weapon == null || !weapon.IsValid)
            return HookResult.Continue;

        string weaponName = NormalizeWeaponName(weapon.DesignerName);
        if (!IsGunWeapon(weaponName))
            return HookResult.Continue;

        var state = _states[player.Slot];

        // 复用原来的每发增量补偿。玩法只用稳枪手参数，射速不再附加后坐力缩放。
        float recoilScale = personal is null
            ? Math.Clamp(1f / PercentToMultiplier(_settings.FireSpeedPercent), 0.05f, 1f)
            : Math.Clamp(personal.RecoilMultiplier, 0f, 1f);
        if (recoilScale >= 1f)
            return HookResult.Continue;

        QAngle baseAimPunch = state.HasLastAimPunchAngle
            ? state.LastAimPunchAngle
            : new QAngle(0, 0, 0);

        QAngle baseAimPunchVel = state.HasLastAimPunchVelocity
            ? state.LastAimPunchVelocity
            : new QAngle(0, 0, 0);

        QAngle baseViewPunch = state.HasLastViewPunchAngle
            ? state.LastViewPunchAngle
            : new QAngle(0, 0, 0);

        int shotSlot = player.Slot;
        var shotWeapon = weapon.EntityHandle.Raw;
        var shotTeam = player.TeamNum;
        var recoilPawnHandle = pawn.EntityHandle.Raw;
        state.RecoilShotToken++;
        int token = state.RecoilShotToken;

        bool appliedNow = TryApplyRecoilCompensation(
            pawn,
            state,
            token,
            baseAimPunch,
            baseAimPunchVel,
            baseViewPunch,
            recoilScale
        );

        // 有些情况下 weapon_fire Post 时后坐力还没完全写完，
        // 所以延迟 0.01 秒再补一次。通过 token 避免重复补偿。
        if (!appliedNow)
        {
            _plugin.AddTimer(0.01f, () =>
            {
                if (!player.IsValid || !player.PawnIsAlive) return;
                if (player.TeamNum != shotTeam || player.Slot != shotSlot || _states[shotSlot] != state) return;
                if (personal is null && !IsTarget(player)) return;
                var current = CaorenCupPlayerEffectsAccess.Get(player);
                if (personal is null ? !_settings.Enabled || current is not null :
                    current is null || current.Identity != personal.Identity || current.Round != personal.Round ||
                    current.RecoilMultiplier != personal.RecoilMultiplier) return;

                var p = player.PlayerPawn.Value;
                if (p == null || !p.IsValid || p.EntityHandle.Raw != recoilPawnHandle) return;

                var active = p.WeaponServices?.ActiveWeapon.Value;
                if (active == null || !active.IsValid || active.EntityHandle.Raw != shotWeapon) return;

                TryApplyRecoilCompensation(
                    p,
                    state,
                    token,
                    baseAimPunch,
                    baseAimPunchVel,
                    baseViewPunch,
                    recoilScale
                );
            });
        }

        return HookResult.Continue;
    }

    private void ProcessSwitchSpeed(
        CCSPlayerController player,
        CBasePlayerWeapon weapon,
        string weaponName,
        PlayerWeaponSpeedState state,
        float switchSpeed,
        float fireSpeed)
    {
        if (state.LastWeaponName == "")
        {
            state.LastWeaponName = weaponName;
            state.LastWeaponHandle = weapon.EntityHandle.Raw;
            return;
        }

        if (state.LastWeaponHandle == weapon.EntityHandle.Raw)
            return;

        state.LastWeaponName = weaponName;
        state.LastWeaponHandle = weapon.EntityHandle.Raw;
        state.SwitchPending = false;
        int token = ++state.SwitchToken;

        if (!IsGunWeapon(weaponName) && !IsKnifeWeapon(weaponName))
            return;

        // 原速切枪也要隔离这段冷却，防止它被识别为射击冷却。
        if (Math.Abs(switchSpeed - 100.0f) < 0.01f &&
            (IsKnifeWeapon(weaponName) || Math.Abs(fireSpeed - 100.0f) < 0.01f))
            return;

        float multiplier = PercentToMultiplier(switchSpeed);
        var weaponHandle = weapon.EntityHandle.Raw;
        var controllerHandle = player.EntityHandle.Raw;
        var team = player.TeamNum;
        int slot = player.Slot;
        var originalPawn = player.PlayerPawn.Value?.EntityHandle.Raw;
        var effect = CaorenCupPlayerEffectsAccess.Get(player);
        state.SwitchPending = true;

        _plugin.AddTimer(0.01f, () =>
        {
            if (_states[slot] != state || state.SwitchToken != token) return;
            state.SwitchPending = false;
            if (!player.IsValid || !player.PawnIsAlive || player.Slot != slot || player.TeamNum != team ||
                player.EntityHandle.Raw != controllerHandle || !TryGetSpeeds(player, out var currentSpeed, out _) ||
                Math.Abs(currentSpeed - switchSpeed) > 0.01f) return;

            var current = CaorenCupPlayerEffectsAccess.Get(player);
            if (current?.Identity != effect?.Identity || current?.Round != effect?.Round) return;
            var pawn = player.PlayerPawn.Value;
            if (pawn == null || !pawn.IsValid || pawn.EntityHandle.Raw != originalPawn) return;

            var active = pawn.WeaponServices?.ActiveWeapon.Value;
            if (active == null || !active.IsValid || active.EntityHandle.Raw != weaponHandle) return;

            string activeWeaponName = NormalizeWeaponName(active.DesignerName);
            if (activeWeaponName != weaponName)
                return;

            bool includeSecondary = IsKnifeWeapon(activeWeaponName);
            ApplyAttackDelayScaleOnce(active, multiplier, includeSecondary);
        });
    }

    private void ProcessFireSpeed(
        CBasePlayerWeapon weapon,
        string weaponName,
        float fireSpeed)
    {
        if (!IsGunWeapon(weaponName))
            return;

        if (Math.Abs(fireSpeed - 100.0f) < 0.01f)
            return;

        float multiplier = PercentToMultiplier(fireSpeed);

        /*
         * 不依赖 weapon_fire 修改射速。
         * 每 Tick 检查武器的下一次可开火时间。
         * 只要发现游戏刚写入了一段新的开火冷却，就立刻按倍率缩放。
         */
        ApplyAttackDelayScaleOnce(weapon, multiplier, includeSecondary: false);
    }

    private bool TryGetSpeeds(CCSPlayerController player, out float switchSpeed, out float fireSpeed)
    {
        var personal = CaorenCupPlayerEffectsAccess.Get(player);
        switchSpeed = personal?.SwitchSpeedPercent ?? _settings.SwitchSpeedPercent;
        fireSpeed = personal?.FireSpeedPercent ?? _settings.FireSpeedPercent;
        return personal is not null || _settings.Enabled && !player.IsBot && IsTarget(player);
    }

    private void ApplyAttackDelayScaleOnce(
        CBasePlayerWeapon weapon,
        float multiplier,
        bool includeSecondary)
    {
        if (weapon == null || !weapon.IsValid) return;

        int nowTick = Server.TickCount;

        ScalePrimaryAttackTick(weapon, nowTick, multiplier);
        if (includeSecondary)
            ScaleSecondaryAttackTick(weapon, nowTick, multiplier);

        NotifyAttackTickChanged(weapon);
    }

    private void ScalePrimaryAttackTick(
        CBasePlayerWeapon weapon,
        int nowTick,
        float multiplier)
    {
        int oldNextTick;

        try
        {
            oldNextTick = weapon.NextPrimaryAttackTick;
        }
        catch
        {
            return;
        }

        int remaining = oldNextTick - nowTick;
        if (remaining <= 1) return;
        if (remaining > MaxScalableAttackDelayTicks) return;

        var key = (weapon.EntityHandle.Raw, false);
        if (_scaledUntil.TryGetValue(key, out var written) && oldNextTick == written)
            return;

        int newRemaining = Math.Max(1, (int)MathF.Round(remaining / multiplier));
        int newNextTick = nowTick + newRemaining;

        if (newNextTick == oldNextTick)
        {
            _scaledUntil[key] = oldNextTick;
            return;
        }

        try
        {
            weapon.NextPrimaryAttackTick = newNextTick;
            _scaledUntil[key] = newNextTick;
        }
        catch
        {
            // ignored
        }
    }

    private void ScaleSecondaryAttackTick(
        CBasePlayerWeapon weapon,
        int nowTick,
        float multiplier)
    {
        int oldNextTick;

        try
        {
            oldNextTick = weapon.NextSecondaryAttackTick;
        }
        catch
        {
            return;
        }

        int remaining = oldNextTick - nowTick;
        if (remaining <= 1) return;
        if (remaining > MaxScalableAttackDelayTicks) return;

        var key = (weapon.EntityHandle.Raw, true);
        if (_scaledUntil.TryGetValue(key, out var written) && oldNextTick == written)
            return;

        int newRemaining = Math.Max(1, (int)MathF.Round(remaining / multiplier));
        int newNextTick = nowTick + newRemaining;

        if (newNextTick == oldNextTick) return;

        try
        {
            weapon.NextSecondaryAttackTick = newNextTick;
            _scaledUntil[key] = newNextTick;
        }
        catch
        {
            // ignored
        }
    }

    private bool TryApplyRecoilCompensation(
        CCSPlayerPawn pawn,
        PlayerWeaponSpeedState state,
        int token,
        QAngle baseAimPunch,
        QAngle baseAimPunchVel,
        QAngle baseViewPunch,
        float recoilScale)
    {
        if (pawn == null || !pawn.IsValid) return false;

        // 避免同一发子弹重复补偿。
        if (state.LastCompensatedRecoilToken == token || state.RecoilShotToken != token)
            return true;

        if (!TryGetAimPunchAngle(pawn, out var currentAimPunch))
            return false;

        QAngle deltaAimPunch = SubAngle(currentAimPunch, baseAimPunch);

        // 当前还没有新增后坐力，说明这个时机太早，等 0.01 秒那次再处理。
        if (AngleMagnitude(deltaAimPunch) < 0.0001f)
            return false;

        QAngle newAimPunch = AddAngle(baseAimPunch, MulAngle(deltaAimPunch, recoilScale));

        bool changed = false;

        if (TrySetAimPunchAngle(pawn, newAimPunch))
        {
            changed = true;
            state.LastAimPunchAngle = newAimPunch;
            state.HasLastAimPunchAngle = true;
        }

        // 后坐力速度也缩一下，否则视角可能会继续被后续弹性恢复逻辑拉动。
        if (TryGetAimPunchVelocity(pawn, out var currentAimPunchVel))
        {
            QAngle deltaVel = SubAngle(currentAimPunchVel, baseAimPunchVel);
            QAngle newVel = AddAngle(baseAimPunchVel, MulAngle(deltaVel, recoilScale));

            if (TrySetAimPunchVelocity(pawn, newVel))
            {
                changed = true;
                state.LastAimPunchVelocity = newVel;
                state.HasLastAimPunchVelocity = true;
            }
        }

        // 兼容部分版本/武器使用 ViewPunch 的情况。
        if (TryGetViewPunchAngle(pawn, out var currentViewPunch))
        {
            QAngle deltaView = SubAngle(currentViewPunch, baseViewPunch);

            if (AngleMagnitude(deltaView) >= 0.0001f)
            {
                QAngle newViewPunch = AddAngle(baseViewPunch, MulAngle(deltaView, recoilScale));

                if (TrySetViewPunchAngle(pawn, newViewPunch))
                {
                    changed = true;
                    state.LastViewPunchAngle = newViewPunch;
                    state.HasLastViewPunchAngle = true;
                }
            }
        }

        if (changed)
        {
            state.LastCompensatedRecoilToken = token;
            NotifyRecoilChanged(pawn);
        }

        return changed;
    }

    private void UpdateObservedRecoil(CCSPlayerPawn pawn, PlayerWeaponSpeedState state)
    {
        if (pawn == null || !pawn.IsValid) return;

        if (TryGetAimPunchAngle(pawn, out var aimPunch))
        {
            state.LastAimPunchAngle = aimPunch;
            state.HasLastAimPunchAngle = true;
        }

        if (TryGetAimPunchVelocity(pawn, out var aimPunchVel))
        {
            state.LastAimPunchVelocity = aimPunchVel;
            state.HasLastAimPunchVelocity = true;
        }

        if (TryGetViewPunchAngle(pawn, out var viewPunch))
        {
            state.LastViewPunchAngle = viewPunch;
            state.HasLastViewPunchAngle = true;
        }
    }

    private static float PercentToMultiplier(float percent)
    {
        return Math.Clamp(percent / 100.0f, 0.10f, 5.00f);
    }

    private bool IsTarget(CCSPlayerController player)
    {
        if (_settings.Target == "all") return true;

        if (_settings.Target == "t" && player.TeamNum == (byte)CsTeam.Terrorist)
            return true;

        if (_settings.Target == "ct" && player.TeamNum == (byte)CsTeam.CounterTerrorist)
            return true;

        return false;
    }

    private static string NormalizeWeaponName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "";

        name = name.Trim().ToLowerInvariant();

        if (name.StartsWith("weapon_"))
            name = name.Substring("weapon_".Length);

        return name;
    }

    private static bool IsKnifeWeapon(string weapon)
    {
        if (string.IsNullOrEmpty(weapon)) return false;

        return weapon.Contains("knife") ||
               weapon.Contains("bayonet");
    }

    private static bool IsGunWeapon(string weapon)
    {
        if (string.IsNullOrEmpty(weapon)) return false;

        if (IsKnifeWeapon(weapon)) return false;

        if (weapon.Contains("grenade") ||
            weapon.Contains("flashbang") ||
            weapon.Contains("molotov") ||
            weapon.Contains("incgrenade") ||
            weapon.Contains("smokegrenade") ||
            weapon.Contains("decoy") ||
            weapon.Contains("c4") ||
            weapon.Contains("taser"))
            return false;

        return GetMaxClip(weapon) > 0;
    }

    private static int GetMaxClip(string weapon)
    {
        return weapon switch
        {
            "glock" => 20,
            "hkp2000" => 13,
            "usp_silencer" => 12,
            "p250" => 13,
            "fiveseven" => 20,
            "tec9" => 18,
            "cz75a" => 12,
            "deagle" => 7,
            "revolver" => 8,
            "elite" => 30,

            "mac10" => 30,
            "mp9" => 30,
            "mp7" => 30,
            "mp5sd" => 30,
            "ump45" => 25,
            "p90" => 50,
            "bizon" => 64,

            "ak47" => 30,
            "m4a1" => 30,
            "m4a1_silencer" => 20,
            "galilar" => 35,
            "famas" => 25,
            "aug" => 30,
            "sg556" => 30,

            "ssg08" => 10,
            "awp" => 5,
            "scar20" => 20,
            "g3sg1" => 20,

            "nova" => 8,
            "xm1014" => 7,
            "mag7" => 5,
            "sawedoff" => 7,
            "m249" => 100,
            "negev" => 150,

            _ => 0
        };
    }

    private static void NotifyAttackTickChanged(CBasePlayerWeapon weapon)
    {
        if (weapon == null || !weapon.IsValid) return;

        try { Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_nNextPrimaryAttackTick"); } catch { }
        try { Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_nNextSecondaryAttackTick"); } catch { }
        try { Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_flNextPrimaryAttackTickRatio"); } catch { }
        try { Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_flNextSecondaryAttackTickRatio"); } catch { }
    }

    private static QAngle AddAngle(QAngle a, QAngle b)
    {
        return new QAngle(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    }

    private static QAngle SubAngle(QAngle a, QAngle b)
    {
        return new QAngle(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    }

    private static QAngle MulAngle(QAngle a, float m)
    {
        return new QAngle(a.X * m, a.Y * m, a.Z * m);
    }

    private static float AngleMagnitude(QAngle a)
    {
        return MathF.Abs(a.X) + MathF.Abs(a.Y) + MathF.Abs(a.Z);
    }

    private static bool TryGetAimPunchAngle(CCSPlayerPawn pawn, out QAngle angle)
    {
        return TryGetRecoilAngle(pawn, RecoilComponent.AimPunch, out angle);
    }

    private static bool TrySetAimPunchAngle(CCSPlayerPawn pawn, QAngle angle)
    {
        return TrySetRecoilAngle(pawn, RecoilComponent.AimPunch, angle);
    }

    private static bool TryGetAimPunchVelocity(CCSPlayerPawn pawn, out QAngle angle)
    {
        return TryGetRecoilAngle(pawn, RecoilComponent.Velocity, out angle);
    }

    private static bool TrySetAimPunchVelocity(CCSPlayerPawn pawn, QAngle angle)
    {
        return TrySetRecoilAngle(pawn, RecoilComponent.Velocity, angle);
    }

    private static bool TryGetViewPunchAngle(CCSPlayerPawn pawn, out QAngle angle)
    {
        return TryGetRecoilAngle(pawn, RecoilComponent.Unpredictable, out angle);
    }

    private static bool TrySetViewPunchAngle(CCSPlayerPawn pawn, QAngle angle)
    {
        return TrySetRecoilAngle(pawn, RecoilComponent.Unpredictable, angle);
    }

    private enum RecoilComponent { AimPunch, Velocity, Unpredictable }

    private static QAngle? RecoilAngle(CCSPlayerPawn pawn, RecoilComponent component)
    {
        if (!pawn.IsValid || pawn.AimPunchServices is not { } service || service.Handle == IntPtr.Zero) return null;
        return component switch
        {
            RecoilComponent.AimPunch => service.PredictableBaseAngle,
            RecoilComponent.Velocity => service.PredictableBaseAngleVel,
            _ => service.UnpredictableBaseAngle
        };
    }

    private static bool TryGetRecoilAngle(CCSPlayerPawn pawn, RecoilComponent component, out QAngle angle)
    {
        var source = RecoilAngle(pawn, component);
        // 保存数值副本，不能把指向实时字段的包装器当作上一帧快照。
        angle = source is null ? new(0, 0, 0) : new(source.X, source.Y, source.Z);
        return source is not null;
    }

    private static bool TrySetRecoilAngle(CCSPlayerPawn pawn, RecoilComponent component, QAngle angle)
    {
        var target = RecoilAngle(pawn, component);
        if (target is null) return false;
        target.X = angle.X;
        target.Y = angle.Y;
        target.Z = angle.Z;
        return true;
    }

    private static void NotifyRecoilChanged(CCSPlayerPawn pawn)
    {
        if (pawn == null || !pawn.IsValid) return;

        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_pAimPunchServices");
    }

    private string GetTargetDisplayName(string target)
    {
        return target switch
        {
            "t" => "T方",
            "ct" => "CT方",
            "all" => "全体玩家",
            _ => target.ToUpperInvariant()
        };
    }

    private void Reply(CCSPlayerController? player, string message)
    {
        if (player != null && player.IsValid)
            CaorenCupUtils.PrintToChat(player, message);
        else
            CaorenCup.Contracts.CaorenCupChat.PrintToConsole(message);
    }

    public string GetHelpEntry()
    {
        return $" {ChatColors.Green}/wspd{ChatColors.Default} : 控制切枪速度与射击速度";
    }

    public string GetStatusInfo()
    {
        if (!_settings.Enabled)
            return $"WeaponSpeed: {ChatColors.Red}已禁用{ChatColors.Default}";

        return $"WeaponSpeed: {ChatColors.Green}已启用{ChatColors.Default} | " +
               $"目标:{_settings.Target.ToUpper()} | " +
               $"切枪:{_settings.SwitchSpeedPercent:F0}% | " +
               $"射击:{_settings.FireSpeedPercent:F0}%";
    }

    public string? GetPublicConfigInfo()
    {
        if (!_settings.Enabled) return null;

        return $"[武器速度] {GetTargetDisplayName(_settings.Target)} " +
               $"切枪 {_settings.SwitchSpeedPercent:F0}% / " +
               $"射击 {_settings.FireSpeedPercent:F0}%";
    }

    public string GetFeatureDescription()
    {
        return "【武器速度控制】控制指定阵营的切枪速度和射击速度。\n" +
               "指令: /wspd <t/ct/all/0> <switchSpeed> <fireSpeed>\n" +
               "100 表示原版速度；200 表示 2 倍速度；50 表示半速。\n" +
               "换弹速度已移除。\n" +
               "切枪速度通过修改切枪后的可攻击时间实现，动画可能不同步。\n" +
               "射击速度通过持续监控并缩放武器下一次可开火时间实现。\n" +
               "射速加快时，会自动尝试按射速倍率缩放 AimPunch/ViewPunch 后坐力。";
    }
}
