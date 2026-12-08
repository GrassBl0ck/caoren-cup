using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Utils;
using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Infection;

internal sealed class InfectionNative(InfectionTuning tuning) : IInfectionRoundHost, IInfectionRespawn, IInfectionLoadout
{
    private readonly Dictionary<int, uint> _rosterSlots = [];
    private readonly Dictionary<uint, (CsTeam Before, CsTeam Applied)> _teams = [];
    private readonly Dictionary<uint, (int Before, int Applied)> _health = [];
    private readonly HashSet<uint> _grantedWeapons = [];

    internal static bool IsHuman(CCSPlayerController? player) =>
        player is { IsValid: true, IsBot: false, IsHLTV: false };

    internal static CCSPlayerController? Controller(uint id) =>
        new CHandle<CCSPlayerController>(id).Value is { } player && IsHuman(player) ? player : null;

    private static InfectionPlayer ReadPlayer(CCSPlayerController player) => new(player.EntityHandle.Raw,
        player.Team switch
        {
            CsTeam.CounterTerrorist => InfectionSide.Guard,
            CsTeam.Terrorist => InfectionSide.Infected,
            _ => InfectionSide.Observer,
        }, player.PawnIsAlive && player.PlayerPawn.Value is { IsValid: true } pawn ? pawn.EntityHandle.Raw : null,
        (int)player.Team < (int)CsTeam.Spectator);

    public IReadOnlyList<InfectionPlayer> Players() => Utilities.GetPlayers().Where(IsHuman).Select(player =>
    {
        var entry = ReadPlayer(player);
        _rosterSlots[player.Slot] = entry.Id;
        return entry;
    }).ToArray();
    public InfectionPlayer? Find(uint id) => Controller(id) is { } player ? ReadPlayer(player) : null;

    private static CsTeam Team(InfectionSide side) => side switch
    {
        InfectionSide.Guard => CsTeam.CounterTerrorist,
        InfectionSide.Infected => CsTeam.Terrorist,
        _ => CsTeam.Spectator,
    };

    public void SetSide(uint id, InfectionSide side)
    {
        if (Controller(id) is not { } player) return;
        var target = Team(side);
        if (player.Team == target) return;
        var origin = player.Team;
        var before = _teams.TryGetValue(id, out var old) ? old.Before : origin;
        _teams[id] = (before, target);
        try
        {
            if (origin is CsTeam.Terrorist or CsTeam.CounterTerrorist &&
                target is CsTeam.Terrorist or CsTeam.CounterTerrorist) player.SwitchTeam(target);
            else player.ChangeTeam(target);
            if (player.Team != target) throw new InvalidOperationException("服务器拒绝了生化分队。");
        }
        finally
        {
            // The native call can fail before or after changing the team. Preserve the prior
            // rollback entry if it stayed put, or track the team it actually reached.
            if (IsHuman(player))
            {
                if (player.Team == before) _teams.Remove(id);
                else _teams[id] = (before, player.Team);
            }
        }
    }

    internal void ObserveFreeTeamChange(CCSPlayerController player)
    {
        uint id = player.EntityHandle.Raw;
        if (_teams.TryGetValue(id, out var change) && player.Team != change.Applied)
            _teams.Remove(id); // An unlocked choice supersedes the mode's previous assignment.
    }

    // Team change -> Respawn and RemoveWeapons -> GiveNamedItem are adapted from SimpleZombieMode,
    // src/services/PlayerService.cs, fa05c5c5b6250c39b9018266ac1f65e2796f94ab (MIT, see bundled license).
    // The original map selects the spawn. No random-spawn, teleport, or dependency on the upstream DLL.
    public void Spawn(uint id, InfectionSide side)
    {
        if (Controller(id) is not { } player) return;
        SetSide(id, side);
        player.Respawn();
    }

    public void Equip(InfectionSpawn spawn)
    {
        if (Controller(spawn.Player) is not { } player ||
            player.PlayerPawn.Value is not { IsValid: true } pawn || pawn.EntityHandle.Raw != spawn.Pawn) return;
        if (spawn.Side == InfectionSide.Infected)
        {
            _health.TryAdd(spawn.Pawn, (pawn.MaxHealth, tuning.InfectedHealth));
            pawn.MaxHealth = tuning.InfectedHealth;
            pawn.Health = tuning.InfectedHealth;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iMaxHealth");
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
            GiveKnife(player);
        }
        else
        {
            RestoreHealth(spawn.Pawn);
            if (!Weapons(pawn).Any(w => w.As<CCSWeaponBase>().VData?.GearSlot == gear_slot_t.GEAR_SLOT_RIFLE))
                Give(player, "weapon_m4a1");
        }
    }

    internal void StripNonKnife(uint id)
    {
        if (Controller(id) is not { PawnIsAlive: true } player ||
            player.PlayerPawn.Value is not { IsValid: true } pawn) return;
        if (Weapons(pawn).Any(w => !w.DesignerName.Contains("knife", StringComparison.Ordinal))) GiveKnife(player);
    }

    private void GiveKnife(CCSPlayerController player)
    {
        player.RemoveWeapons();
        Give(player, "weapon_knife");
    }

    private void Give(CCSPlayerController player, string name)
    {
        if (player.GiveNamedItem<CBasePlayerWeapon>(name) is { IsValid: true } weapon)
            _grantedWeapons.Add(weapon.EntityHandle.Raw);
    }

    private static CBasePlayerWeapon[] Weapons(CCSPlayerPawn pawn) =>
        pawn.WeaponServices?.MyWeapons.Select(h => h.Value).OfType<CBasePlayerWeapon>()
            .Where(w => w.IsValid).ToArray() ?? [];

    internal static void RemoveC4()
    {
        foreach (var player in Utilities.GetPlayers())
        {
            if (player.PlayerPawn.Value is not { IsValid: true } pawn) continue;
            foreach (var weapon in Weapons(pawn).Where(w => w.DesignerName == "weapon_c4"))
                pawn.RemovePlayerItem(weapon);
        }
        foreach (var weapon in Utilities.FindAllEntitiesByDesignerName<CBasePlayerWeapon>("weapon_c4").ToArray())
            if (weapon.IsValid) weapon.Remove();
    }

    internal static CCSGameRules Rules() =>
        TryRules() ?? throw new InvalidOperationException("找不到 CS2 原生回合规则。");

    internal static CCSGameRules? TryRules()
    {
        var proxy = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault();
        return proxy is { IsValid: true } && proxy.GameRules is { Handle: not 0 } rules ? rules : null;
    }

    internal static void CheckSpawns()
    {
        foreach (var name in new[] { "info_player_counterterrorist", "info_player_terrorist" })
            if (!Utilities.FindAllEntitiesByDesignerName<CBaseEntity>(name).Any(e => e.IsValid))
                throw new InvalidOperationException($"地图缺少原生出生实体 {name}。");
    }

    public void BeginNativeRound()
    {
        var roster = Players().Where(p => p.Side != InfectionSide.Observer).ToArray();
        if (roster.Length >= 3 && roster.All(p => p.Side == roster[0].Side))
        {
            // Native match startup may require both teams. This is only a staging switch;
            // the actual random allocation still uses the chosen teams when the round opens.
            SetSide(roster[0].Id, roster[0].Side == InfectionSide.Guard ? InfectionSide.Infected : InfectionSide.Guard);
        }
        RemoveC4();
        var rules = Rules();
        if (rules.WarmupPeriod) Server.ExecuteCommand("mp_warmup_end");
        else rules.TerminateRound(1.0f, RoundEndReason.RoundDraw);
    }

    public void EndNativeRound(InfectionResult result, int kills)
    {
        var (reason, text) = result switch
        {
            InfectionResult.GuardsByKills => (RoundEndReason.CTsWin, $"守卫获胜：达到有效击杀目标（{kills}）。"),
            InfectionResult.GuardsByTime => (RoundEndReason.CTsWin, $"守卫获胜：坚守满 5 分钟（有效击杀 {kills}）。"),
            InfectionResult.Infected => (RoundEndReason.TerroristsWin, "感染者获胜：最后一名守卫阵亡。"),
            _ => (RoundEndReason.RoundDraw, "本回合作废：最后一名守卫掉线。"),
        };
        Rules().TerminateRound(5.0f, reason);
        Announce(text);
    }

    public void Announce(string message) => CaorenCupChat.PrintToChatAll(message);

    internal uint? ForgetDisconnected(int slot, bool allowSlotLookup = true)
    {
        uint? id = _rosterSlots.Remove(slot, out var tracked) ? tracked
            : allowSlotLookup ? Utilities.GetPlayerFromSlot(slot)?.EntityHandle.Raw : null;
        if (id is uint handle) _teams.Remove(handle);
        return id;
    }

    internal void Prune()
    {
        _health.Keys.Where(id => new CHandle<CCSPlayerPawn>(id).Value is not { IsValid: true })
            .ToArray().ToList().ForEach(id => _health.Remove(id));
        _grantedWeapons.RemoveWhere(id => new CHandle<CBasePlayerWeapon>(id).Value is not { IsValid: true });
    }

    private void RestoreHealth(uint id)
    {
        if (!_health.TryGetValue(id, out var stats)) return;
        if (new CHandle<CCSPlayerPawn>(id).Value is { IsValid: true } pawn && pawn.MaxHealth == stats.Applied)
        {
            pawn.MaxHealth = stats.Before;
            if (pawn.Health > stats.Before) pawn.Health = stats.Before;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iMaxHealth");
        }
        _health.Remove(id);
    }

    internal void RestorePlayers(bool mapEnding)
    {
        if (mapEnding)
        {
            _teams.Clear(); _health.Clear(); _grantedWeapons.Clear();
            return;
        }
        var errors = new List<Exception>();
        void Try(Action restore)
        {
            try { restore(); }
            catch (Exception ex) { errors.Add(ex); }
        }
        foreach (var id in _health.Keys.ToArray()) Try(() => RestoreHealth(id));
        if (_grantedWeapons.Count > 0)
        {
            // Detach owned equipment before deleting entities; only touch handles issued by this mode.
            foreach (var p in Utilities.GetPlayers()) Try(() =>
            {
                if (p.PlayerPawn.Value is not { IsValid: true } pawn) return;
                foreach (var weapon in Weapons(pawn))
                    if (_grantedWeapons.Contains(weapon.EntityHandle.Raw)) pawn.RemovePlayerItem(weapon);
            });
            foreach (var id in _grantedWeapons.ToArray()) Try(() =>
            {
                if (new CHandle<CBasePlayerWeapon>(id).Value is { IsValid: true } weapon) weapon.Remove();
                _grantedWeapons.Remove(id);
            });
        }
        foreach (var (id, change) in _teams.ToArray()) Try(() =>
        {
            if (Controller(id) is { } player && player.Team == change.Applied && change.Before != change.Applied)
            {
                var target = (int)change.Before < (int)CsTeam.Spectator ? CsTeam.Spectator : change.Before;
                if (change.Applied is CsTeam.Terrorist or CsTeam.CounterTerrorist &&
                    target is CsTeam.Terrorist or CsTeam.CounterTerrorist) player.SwitchTeam(target);
                else player.ChangeTeam(target);
                if (player.Team != target) throw new InvalidOperationException("未能恢复玩家的原队伍。");
            }
            _teams.Remove(id);
        });
        if (errors.Count != 0) throw new AggregateException("生化玩家状态尚未完全恢复。", errors);
    }

    internal static InfectionSettingAccess BindCvar(string name)
    {
        var cvar = ConVar.Find(name) ?? throw new InvalidOperationException($"服务器缺少 {name}。");
        return cvar.Type switch
        {
            ConVarType.Bool => new(() => cvar.GetPrimitiveValue<bool>() ? 1 : 0, v => cvar.SetValue(v != 0)),
            ConVarType.Int32 => new(() => cvar.GetPrimitiveValue<int>(), v => cvar.SetValue((int)v)),
            ConVarType.Float32 => new(() => (decimal)cvar.GetPrimitiveValue<float>(), v => cvar.SetValue((float)v)),
            _ => throw new InvalidOperationException($"服务器设置 {name} 的类型不受支持。"),
        };
    }
}
