using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Events;
using CaotaiCup.Contracts;

namespace CaotaiCup.Features.InGameMenu;

public sealed partial class CaotaiCupInGameMenuPlugin
{
    private const int PlayerStatsColumnsPerPage = 4;
    private const int PlayerStatsRowCapacity = 10;
    private static readonly string[] PlayerStatsHeaders =
    {
        "受到伤害",
        "平均每回合",
        "受到道具伤害",
        "总共射击",
        "命中次数",
        "命中百分比",
    };

    private PlayerStatsTracker _playerStats = null!;
    private PlayerStatsMatchSession _playerStatsSession = null!;

    private void RegisterPlayerStatsHooks()
    {
        _playerStatsSession = new PlayerStatsMatchSession();
        _playerStats = _playerStatsSession.Tracker;
        _playerStats.Changed += RefreshOpenPlayerStatsMenus;
        RegisterEventHandler<EventRoundStart>(OnPlayerStatsRoundStart);
        RegisterEventHandler<EventPlayerHurt>(OnPlayerStatsPlayerHurt);
        RegisterEventHandler<EventWeaponFire>(OnPlayerStatsWeaponFire);
        PrunePlayerStatsExports();
        AddTimer(86400, PrunePlayerStatsExports, CounterStrikeSharp.API.Modules.Timers.TimerFlags.REPEAT);
    }

    private void OnPlayerStatsTick()
    {
        ObservePlayerStatsLifecycle();
    }

    private void ObservePlayerStatsLifecycle()
    {
        var core = CaotaiCupCoreAccess.TryGet();
        if (core is null) return;

        var export = _playerStatsSession.Observe(
            core.GameModes.State,
            Server.MapName,
            DateTimeOffset.Now);
        if (export is not null) ExportPlayerStats(export);
    }

    private void FinishPlayerStatsSession(string reason)
    {
        var export = _playerStatsSession?.End(reason, DateTimeOffset.Now);
        if (export is not null) ExportPlayerStats(export);
    }

    private void PrunePlayerStatsExports()
    {
        try { PlayerStatsCsvExporter.PruneExpired(Path.Combine(ModuleDirectory, "data", "player-stats"), DateTimeOffset.UtcNow); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine("[草台杯] 正式比赛统计归档清理失败。");
        }
    }

    private void ExportPlayerStats(PlayerStatsMatchExport export)
    {
        try
        {
            var directory = Path.Combine(ModuleDirectory, "data", "player-stats");
            var path = PlayerStatsCsvExporter.Export(export, directory);
            Console.WriteLine($"[草台杯] 正式比赛统计已导出：{path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.WriteLine($"[草台杯] 正式比赛统计导出失败：{ex.Message}");
        }
    }

    private HookResult OnPlayerStatsRoundStart(EventRoundStart _, GameEventInfo __)
    {
        ObservePlayerStatsLifecycle();
        if (!_playerStatsSession.IsActive) return HookResult.Continue;

        _playerStats.BeginRound(Utilities.GetPlayers()
            .Where(IsHuman)
            .Where(player => player.TeamNum is 2 or 3)
            .Select(player => new PlayerStatsParticipant(
                player.SteamID.ToString(), player.PlayerName, player.TeamNum)));
        return HookResult.Continue;
    }

    private HookResult OnPlayerStatsPlayerHurt(EventPlayerHurt @event, GameEventInfo _)
    {
        ObservePlayerStatsLifecycle();
        if (!_playerStatsSession.IsActive) return HookResult.Continue;

        var victim = @event.Userid;
        if (victim == null || !IsHuman(victim)) return HookResult.Continue;

        var attacker = @event.Attacker;
        var attackerId = attacker != null && IsHuman(attacker) ? attacker.SteamID.ToString() : null;
        _playerStats.RegisterPlayer(
            victim.SteamID.ToString(), victim.PlayerName, victim.TeamNum);
        if (attacker != null && IsHuman(attacker))
        {
            _playerStats.RegisterPlayer(attacker.SteamID.ToString(), attacker.PlayerName, attacker.TeamNum);
        }

        _playerStats.RecordDamage(
            victim.SteamID.ToString(),
            @event.DmgHealth,
            @event.Weapon,
            attackerId,
            victim.TeamNum,
            attacker?.TeamNum ?? 0);
        return HookResult.Continue;
    }

    private HookResult OnPlayerStatsWeaponFire(EventWeaponFire @event, GameEventInfo _)
    {
        ObservePlayerStatsLifecycle();
        if (!_playerStatsSession.IsActive) return HookResult.Continue;

        var player = @event.Userid;
        if (player == null || !IsHuman(player)) return HookResult.Continue;

        _playerStats.RegisterPlayer(player.SteamID.ToString(), player.PlayerName, player.TeamNum);
        _playerStats.RecordShot(player.SteamID.ToString(), @event.Weapon);
        return HookResult.Continue;
    }

    private void ResetPlayerStatsForMap()
    {
        FinishPlayerStatsSession("map-change");
        _personalStatsPages.Clear();
    }

    private void TrackDisconnectedPlayer(string steamId)
    {
        if (_playerStatsSession.IsActive) _playerStats.MarkDisconnected(steamId);
    }

    private void RefreshOpenPlayerStatsMenus()
    {
        if (!_personalViews.ContainsValue(PersonalView.Stats)) return;
        // Changed 也会从结算和断线回调触发。这里只读一次快照，不重新进入会话切换或登记离线玩家。
        var rows = _playerStats.Snapshot();
        foreach (var player in Utilities.GetPlayers())
        {
            if (player == null || !IsHuman(player)) continue;
            if (_personalViews.GetValueOrDefault(player.SteamID.ToString()) == PersonalView.Stats)
            {
                RenderPlayerStatsPage(player, rows, 0);
            }
        }
    }

    private void RenderPersonalStats(CCSPlayerController player, int step = 0)
    {
        ObservePlayerStatsLifecycle();
        if (_playerStatsSession.IsActive) SyncOnlinePlayerStats();
        RenderPlayerStatsPage(player, _playerStats.Snapshot(), step);
    }

    private void RenderPlayerStatsPage(CCSPlayerController player, IReadOnlyList<PlayerStatsRow> rows, int step)
    {
        var sid = player.SteamID.ToString();
        var (page, pageCount, rowStart, columnStart) = PlayerStatsPage(rows.Count, _personalStatsPages.GetValueOrDefault(sid) + step);
        _personalStatsPages[sid] = page;

        var range = rows.Count > PlayerStatsRowCapacity
            ? $"第 {rowStart + 1}–{Math.Min(rows.Count, rowStart + PlayerStatsRowCapacity)} 位，共 {rows.Count} 人"
            : $"{rows.Count} 名玩家";
        _personalSurface.SetVariable(player, "player_stats_page", rows.Count == 0
            ? "本局暂无统计数据" : $"{page + 1}/{pageCount} 页 · {range}");
        _personalSurface.SetClass(player, "player_stats_prev", "Hidden", page == 0);
        _personalSurface.SetClass(player, "player_stats_next", "Hidden", page >= pageCount - 1);

        for (var column = 0; column < PlayerStatsColumnsPerPage; column++)
        {
            var metricIndex = columnStart + column;
            var visible = metricIndex < PlayerStatsHeaders.Length;
            _personalSurface.SetVariable(player, $"player_stats_header{column}", visible ? PlayerStatsHeaders[metricIndex] : "");
            _personalSurface.SetClass(player, $"player_stats_header_{column}", "Hidden", !visible);
        }

        for (var rowIndex = 0; rowIndex < PlayerStatsRowCapacity; rowIndex++)
        {
            var index = rowStart + rowIndex;
            var row = index < rows.Count ? rows[index] : null;
            _personalSurface.SetClass(player, $"player_stats_row_{rowIndex}", "Hidden", row == null);
            if (row == null) continue;

            _personalSurface.SetVariable(player, $"player_stats_name{rowIndex}", FormatPlayerStatsName(row));
            for (var column = 0; column < PlayerStatsColumnsPerPage; column++)
            {
                var metricIndex = columnStart + column;
                _personalSurface.SetVariable(
                    player,
                    $"player_stats_value{rowIndex}_{column}",
                    metricIndex < PlayerStatsHeaders.Length ? FormatPlayerStatsValue(row, metricIndex) : "");
            }
        }
    }

    private void SyncOnlinePlayerStats()
    {
        foreach (var player in Utilities.GetPlayers())
        {
            if (!IsHuman(player)) continue;
            _playerStats.RegisterPlayer(
                player.SteamID.ToString(), player.PlayerName, player.TeamNum, notify: false);
        }
    }

    internal static (int Page, int PageCount, int RowStart, int ColumnStart) PlayerStatsPage(int rowCount, int requested)
    {
        // 每组玩家先翻完所有指标，再进入下一组。沿用现有十行四列布局。
        var columns = (PlayerStatsHeaders.Length + PlayerStatsColumnsPerPage - 1) / PlayerStatsColumnsPerPage;
        var groups = (rowCount + PlayerStatsRowCapacity - 1) / PlayerStatsRowCapacity;
        var pages = Math.Max(1, groups * columns);
        var page = Math.Clamp(requested, 0, pages - 1);
        return (page, pages, page / columns * PlayerStatsRowCapacity, page % columns * PlayerStatsColumnsPerPage);
    }

    private static string FormatPlayerStatsName(PlayerStatsRow row)
    {
        var team = row.Team switch
        {
            2 => "T",
            3 => "CT",
            1 => "观战",
            _ => "",
        };
        var suffix = row.Connected ? string.Empty : " · 离线";
        return string.IsNullOrEmpty(team) ? row.Name + suffix : $"{team} · {row.Name}{suffix}";
    }

    private static string FormatPlayerStatsValue(PlayerStatsRow row, int metricIndex) => metricIndex switch
    {
        0 => row.TotalDamage.ToString(),
        1 => row.FormatAverageDamage(),
        2 => row.UtilityDamage.ToString(),
        3 => row.Shots.ToString(),
        4 => row.Hits.ToString(),
        5 => row.FormatHitPercentage(),
        _ => string.Empty,
    };
}
