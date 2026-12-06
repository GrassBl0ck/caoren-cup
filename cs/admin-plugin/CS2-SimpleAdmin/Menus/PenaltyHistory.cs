using System.Data;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using Dapper;
using Microsoft.Extensions.Logging;

namespace CS2_SimpleAdmin;

public partial class CS2_SimpleAdmin
{
    internal sealed class PenaltyHistoryEntry
    {
        public string Kind { get; init; } = "";
        public string State { get; init; } = "";
        public string Reason { get; init; } = "";
        public string Operator { get; init; } = "";
        public DateTime CreatedAt { get; init; }
        public DateTime? EndsAt { get; init; }

        public string KindLabel => Kind switch
        {
            "BAN" => "封禁", "WARN" => "警告", "GAG" => "禁止文字",
            "MUTE" => "禁止语音", "SILENCE" => "禁止语音与文字", _ => "其他处罚"
        };

        public string StateLabel => State switch
        {
            "ACTIVE" when EndsAt is null || EndsAt > Time.ActualDateTime() => "生效中",
            "UNBANNED" or "UNMUTED" => "已解除",
            "ACTIVE" or "EXPIRED" => "已结束",
            _ => "状态未知"
        };
    }

    internal static async Task<PenaltyHistoryEntry[]> ReadPenaltyHistory(IDbConnection connection,
        ulong steamId, bool multiServer, int? serverId)
    {
        using var reader = await connection.ExecuteReaderAsync("""
            SELECT 'BAN' AS Kind, status AS State, reason AS Reason, admin_name AS Operator,
                created AS CreatedAt, CASE WHEN duration = 0 THEN NULL ELSE ends END AS EndsAt
            FROM sa_bans WHERE player_steamid = @SteamId AND (@AllServers = 1 OR server_id = @ServerId)
            UNION ALL
            SELECT type, status, reason, admin_name, created, CASE WHEN duration = 0 THEN NULL ELSE ends END
            FROM sa_mutes WHERE player_steamid = @SteamId AND (@AllServers = 1 OR server_id = @ServerId)
            UNION ALL
            SELECT 'WARN', status, reason, admin_name, created, CASE WHEN duration = 0 THEN NULL ELSE ends END
            FROM sa_warns WHERE player_steamid = @SteamId AND (@AllServers = 1 OR server_id = @ServerId)
            ORDER BY CreatedAt DESC
            """, new { SteamId = steamId, AllServers = multiServer ? 1 : 0, ServerId = serverId });
        var rows = new List<PenaltyHistoryEntry>();
        while (reader.Read())
        {
            rows.Add(new PenaltyHistoryEntry
            {
                Kind = reader.GetString(0),
                State = reader.GetString(1),
                Reason = reader.GetString(2),
                Operator = reader.GetString(3),
                CreatedAt = reader.GetDateTime(4),
                EndsAt = reader.IsDBNull(5) ? null : reader.GetDateTime(5)
            });
        }
        return rows.ToArray();
    }

    private static AdminToolOption HistoryInfo(string text) => new(text, true, _ => { }, Informational: true);

    private void OpenPenaltyHistory(CCSPlayerController viewer, CCSPlayerController target)
    {
        if (!viewer.IsValid || !AdminManager.PlayerHasPermissions(viewer, "@css/root") ||
            !target.IsValid || target.IsBot || target.IsHLTV || target.SteamID == 0 || !viewer.CanTarget(target)) return;
        if (DatabaseProvider is not { } database || CaorenCupAdminToolMenuAccess.TryGet() is not { } surface)
        {
            CaorenCupChat.Reply(viewer, "处罚记录暂不可用。");
            return;
        }

        var viewerId = viewer.SteamID;
        var userId = viewer.UserId;
        var title = $"处罚记录：{target.PlayerName}";
        AdminToolOption[] pending = [HistoryInfo("正在读取处罚记录…")];
        if (!surface.TryOpen(viewer, title, pending)) return;
        var targetId = target.SteamID;
        var allServers = Config.MultiServerMode;
        var server = ServerId;

        _ = LoadHistory();
        async Task LoadHistory()
        {
            AdminToolOption[] options;
            try
            {
                await using var connection = await database.CreateConnectionAsync();
                var rows = await ReadPenaltyHistory(connection, targetId, allServers, server);
                options = rows.Length == 0
                    ? [HistoryInfo("没有处罚记录。")]
                    : rows.Select(entry => new AdminToolOption(
                        $"{entry.CreatedAt:yyyy-MM-dd HH:mm} · {entry.KindLabel} · {entry.StateLabel}", false, player =>
                        {
                            surface.TryOpen(player, entry.KindLabel + "详情",
                            [
                                HistoryInfo($"状态：{entry.StateLabel}"),
                                HistoryInfo($"原因：{entry.Reason}"),
                                HistoryInfo($"执行人：{entry.Operator}"),
                                HistoryInfo($"开始：{entry.CreatedAt:yyyy-MM-dd HH:mm}"),
                                HistoryInfo($"结束：{(entry.EndsAt is { } ends ? ends.ToString("yyyy-MM-dd HH:mm") : "不限时")}")
                            ]);
                        })).ToArray();
            }
            catch (Exception error)
            {
                Logger.LogError(error, "Cannot read administrator penalty history");
                options = [HistoryInfo("暂时无法读取处罚记录。请返回后重试。")];
            }
            Server.NextWorldUpdate(() =>
            {
                if (viewer.IsValid && viewer.SteamID == viewerId && viewer.UserId == userId &&
                    ReferenceEquals(surface, CaorenCupAdminToolMenuAccess.TryGet()))
                    surface.TryReplace(viewer, pending, options);
            });
        }
    }
}
