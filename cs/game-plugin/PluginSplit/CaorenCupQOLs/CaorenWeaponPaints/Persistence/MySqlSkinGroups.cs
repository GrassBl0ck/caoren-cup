using CaorenCup.WeaponPaints.Core;
using Dapper;
using MySqlConnector;

namespace CaorenCup.WeaponPaints.Persistence;

public sealed partial class MySqlLoadoutRepository
{
    private sealed class ActiveGroupRow
    {
        public string? GroupId { get; set; }
        public uint Revision { get; set; }
    }

    private static string ScopedSql(string sql, bool grouped) => !grouped ? sql : sql
        .Replace("`weapon_loadouts`", "`skin_group_weapon_loadouts`", StringComparison.Ordinal)
        .Replace("`weapon_stickers`", "`skin_group_weapon_stickers`", StringComparison.Ordinal)
        .Replace("`player_cosmetics`", "`skin_group_player_cosmetics`", StringComparison.Ordinal);

    private static async Task<SkinLoadoutScope> ReadScopeAsync(
        MySqlConnection connection, MySqlTransaction transaction, string accountId, bool forUpdate, CancellationToken token)
    {
        var args = new { AccountId = accountId };
        if (forUpdate)
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "INSERT IGNORE INTO skin_group_active (identity_id) VALUES (@AccountId)", args, transaction,
                cancellationToken: token)).ConfigureAwait(false);
        }
        var row = await connection.QuerySingleOrDefaultAsync<ActiveGroupRow>(new CommandDefinition(
            "SELECT group_id AS GroupId, revision AS Revision FROM skin_group_active WHERE identity_id=@AccountId"
            + (forUpdate ? " FOR UPDATE" : ""), args, transaction, cancellationToken: token)).ConfigureAwait(false);
        return new SkinLoadoutScope(accountId, row?.GroupId, row?.Revision ?? 0);
    }

    private static async Task AssertScopeAsync(
        MySqlConnection connection, MySqlTransaction transaction, SkinLoadoutScope? expected, CancellationToken token)
    {
        if (expected is not null && expected != await ReadScopeAsync(connection, transaction, expected.AccountId, true, token).ConfigureAwait(false))
            throw new InvalidOperationException("启用的皮肤组已变化，请在配置更新后重新打开菜单。");
    }

    internal async Task<int?> IncrementGroupStatTrakAsync(
        SkinLoadoutScope used, TeamSide team, ushort defIndex, uint paintId, CancellationToken token = default)
    {
        if (used.GroupId is null) return null;
        await using var connection = await OpenAsync(token).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(token).ConfigureAwait(false);
        var args = new { used.GroupId, used.AccountId, Team = (byte)team, DefIndex = defIndex, PaintId = paintId };
        const string matching = """
            WHERE w.steamid=@GroupId AND w.team=@Team AND w.weapon_defindex=@DefIndex AND w.paint_id=@PaintId
              AND w.stattrak_enabled=1
              AND EXISTS (SELECT 1 FROM skin_groups g WHERE g.id=@GroupId AND g.identity_id=@AccountId)
            """;
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE skin_group_weapon_loadouts w SET w.stattrak_count=LEAST(w.stattrak_count+1,2147483647) " + matching,
            args, transaction, cancellationToken: token)).ConfigureAwait(false);
        var value = await connection.QuerySingleOrDefaultAsync<int?>(new CommandDefinition(
            "SELECT w.stattrak_count FROM skin_group_weapon_loadouts w " + matching, args, transaction,
            cancellationToken: token)).ConfigureAwait(false);
        await transaction.CommitAsync(token).ConfigureAwait(false);
        return value;
    }
}
