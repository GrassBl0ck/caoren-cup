using Caoren;
using Caoren.AbilityMode;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using System.Text.Json;
namespace CaorenCup.Gamemodes.Ability;
public sealed partial class CaorenCupAbilityPlugin
{
    private readonly AbilitySyncInbox _abilitySyncInbox = new();
    private static readonly HashSet<string> AbilityIds = new(StringComparer.Ordinal)
    {
        "medic", "berserker", "assassin", "tank", "istaru", "capitalist", "balance",
        "glass_cannon", "utility_specialist", "commander", "sky_courier", "snow_golem", "witch",
    };
    private string AbilitySyncRuntimePath => Path.Combine(ModuleDirectory, "runtime", "ability-sync-state.json");

    private void OnAbilitySyncBeginCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player is not null) return;
        if (info.ArgCount < 2) return;
        try
        {
            var begin = AbilitySyncInternalProtocol.Decode<AbilitySyncBeginEnvelope>(info.GetArg(1));
            if (begin.ProtocolVersion != 1 || begin.Revision <= 0 || begin.ExpectedSeatCount <= 0
                || string.IsNullOrWhiteSpace(begin.SyncId) || string.IsNullOrWhiteSpace(begin.MatchId)
                || !string.Equals(begin.CatalogVersion, AbilityCatalogVersion, StringComparison.Ordinal)
                || !RegexHelpers.IsSha256(begin.ContentDigest))
            {
                Console.WriteLine("[草台杯] Rejected incomplete ability sync begin transaction.");
                if (!string.IsNullOrWhiteSpace(begin.SyncId)
                    && !string.IsNullOrWhiteSpace(begin.MatchId)
                    && begin.Revision > 0
                    && RegexHelpers.IsSha256(begin.ContentDigest))
                {
                    SendAbilitySyncAck(FailedAbilitySyncAck(begin, "SYNC_METADATA_REJECTED", "娱乐插件拒绝了同步元数据。"));
                }
                return;
            }
            if (_activeConfig is { } active && active.MatchId == begin.MatchId && begin.Revision < active.Revision)
            {
                Console.WriteLine($"[草台杯] Rejected stale ability sync begin: {begin.SyncId}");
                SendAbilitySyncAck(FailedAbilitySyncAck(begin, "STALE_REVISION", "同步修订号已过期。"));
                return;
            }
            _abilitySyncInbox.Begin(begin);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[草台杯] Invalid ability sync begin: {ex.Message}");
        }
    }
    private void OnAbilitySyncBansCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player is not null || info.ArgCount < 2) return;
        try
        {
            var bans = AbilitySyncInternalProtocol.Decode<AbilitySyncBansEnvelope>(info.GetArg(1));
            if (_abilitySyncInbox.Find(bans.SyncId) is { } transaction
                && transaction.Begin.BannedAbilityIds.Count == 0)
                transaction.BannedAbilityIds = [.. bans.BannedAbilityIds];
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[草台杯] Invalid ability sync ban list: {ex.Message}");
        }
    }

    private void OnAbilitySyncSeatCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player is not null) return;
        if (info.ArgCount < 2) return;
        try
        {
            var seat = AbilitySyncInternalProtocol.Decode<AbilitySyncSeatEnvelope>(info.GetArg(1));
            if (_abilitySyncInbox.Find(seat.SyncId) is not { } transaction) return;
            transaction.Seats.RemoveAll(existing => existing.PlayerId == seat.PlayerId);
            transaction.Seats.Add(seat);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[草台杯] Invalid ability sync seat: {ex.Message}");
        }
    }
    private void OnAbilitySyncCommitCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player is not null) return;
        if (info.ArgCount < 2) return;
        AbilitySyncCommitEnvelope commit;
        try
        {
            commit = AbilitySyncInternalProtocol.Decode<AbilitySyncCommitEnvelope>(info.GetArg(1));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[草台杯] Invalid ability sync commit: {ex.Message}");
            return;
        }

        var active = _activeConfig;
        if (active is { AbilityModeEnabled: true } && _adapter is not null
            && _adapter.Controller.Runtime.State?.ContentDigest != active.ContentDigest)
            active = null;

        if (_abilitySyncInbox.Take(commit.SyncId) is not { } transaction)
        {
            if (_abilitySyncInbox.Replay(commit, active) is { } receipt)
                SendAbilitySyncAck(receipt);
            return;
        }

        var begin = transaction.Begin;
        if (!string.Equals(begin.ContentDigest, commit.ContentDigest, StringComparison.Ordinal))
        {
            SendAbilitySyncAck(FailedAbilitySyncAck(begin, "CONTENT_DIGEST_MISMATCH", "提交摘要与事务摘要不一致。"));
            return;
        }

        var config = new AbilitySyncConfig
        {
            ProtocolVersion = begin.ProtocolVersion,
            SyncId = begin.SyncId,
            MatchId = begin.MatchId,
            Revision = begin.Revision,
            CatalogVersion = begin.CatalogVersion,
            AbilityModeEnabled = begin.AbilityModeEnabled,
            BannedAbilityIds = [.. transaction.BannedAbilityIds],
            Seats = [.. transaction.Seats.Select(seat => new AbilitySyncSeat
            {
                PlayerId = seat.PlayerId,
                SteamId = seat.SteamId,
                RosterTeam = seat.RosterTeam,
                InitialSide = seat.InitialSide,
                AbilityId = seat.AbilityId,
            })],
            ContentDigest = begin.ContentDigest,
        };
        var context = new AbilitySyncValidationContext
        {
            ExpectedMatchId = begin.MatchId,
            ExpectedRevision = begin.Revision,
            ExpectedCatalogVersion = AbilityCatalogVersion,
            ExpectedSeatCount = begin.ExpectedSeatCount,
            KnownAbilityIds = new HashSet<string>(AbilityIds, StringComparer.Ordinal),
        };
        // The validation context belongs to this transaction, not to the first revision
        // observed for the match. Only an already confirmed configuration sets the baseline.
        var applier = new AbilitySyncApplier(context, _activeConfig);
        var applied = applier.Apply(config);
        if (!applied.Ok)
        {
            SendAbilitySyncAck(FailedAbilitySyncAck(begin, applied.Code ?? "ABILITY_SYNC_REJECTED", applied.Message ?? "娱乐插件拒绝了整份配置。"));
            return;
        }
        if (applied.Duplicate && active is null)
        {
            SendAbilitySyncAck(FailedAbilitySyncAck(begin, "ABILITY_SYNC_REJECTED", "该配置已停止，请重新同步最新阵容。"));
            return;
        }
        var roleValidation = _adapter?.ValidateRoleConfig(config);
        if (roleValidation is { Ok: false })
        {
            SendAbilitySyncAck(FailedAbilitySyncAck(begin, roleValidation.Code, roleValidation.Message));
            return;
        }

        try
        {
            if (applied.Applied)
            {
                if (_adapter is null)
                    SaveAbilitySyncState(config);
                else
                {
                    var result = _adapter.CommitConfirmedConfig(config);
                    if (!result.Ok)
                        throw new InvalidOperationException($"Ability runtime rejected confirmed config: {result.Code}");
                }
                _activeConfig = applier.Current;
            }
        }
        catch (Exception ex)
        {
            SendAbilitySyncAck(FailedAbilitySyncAck(begin, "PERSISTENCE_FAILED", "娱乐插件保存职业配置失败。"));
            Console.WriteLine($"[草台杯] Failed to persist ability sync: {ex.Message}");
            return;
        }
        SendAbilitySyncAck(_abilitySyncInbox.Confirm(config));
    }
    private void OnAbilitySyncResetCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player is not null) return;
        if (info.ArgCount < 2) return;
        try
        {
            AbilitySyncInternalProtocol.Decode<AbilitySyncResetEnvelope>(info.GetArg(1));
            ResetAbilitySyncState();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[草台杯] Invalid ability sync reset: {ex.Message}");
        }
    }
    private void OnAbilitySyncClearCommand(CCSPlayerController? player, CommandInfo info) { if (player is null) ResetAbilitySyncState(); }
    private static AbilitySyncFinalAckEnvelope FailedAbilitySyncAck(
        AbilitySyncBeginEnvelope begin,
        string code,
        string message) => new(
            "failed",
            begin.SyncId,
            begin.MatchId,
            begin.Revision,
            begin.ContentDigest,
            0,
            code,
            message);
    private void SendAbilitySyncAck(AbilitySyncFinalAckEnvelope ack)
    {
        try
        {
            Server.ExecuteCommand(AbilitySyncInternalProtocol.FormatFinalAck(ack));
        }
        catch (Exception ex)
        {
            // Delivery can be retried independently of the already committed roster.
            Console.WriteLine($"[草台杯] Failed to send ability sync acknowledgement: {ex.Message}");
        }
    }
    private void ResetAbilitySyncState()
    {
        _abilitySyncInbox.Clear();
        _activeConfig = null;
        try
        {
            if (_adapter is not null) _adapter.ClearRuntime();
            else if (File.Exists(AbilitySyncRuntimePath)) File.Delete(AbilitySyncRuntimePath);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[草台杯] Failed to clear ability sync runtime state: {ex.Message}");
        }
    }
    private void SaveAbilitySyncState(AbilitySyncConfig config)
    {
        var directory = Path.GetDirectoryName(AbilitySyncRuntimePath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = $"{AbilitySyncRuntimePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(temporaryPath, json);
            File.Move(temporaryPath, AbilitySyncRuntimePath, true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }
    private void LoadAbilitySyncState()
    {
        try
        {
            var config = _adapter?.LoadConfirmedConfig();
            if (config is null && File.Exists(AbilitySyncRuntimePath))
                config = JsonSerializer.Deserialize<AbilitySyncConfig>(File.ReadAllText(AbilitySyncRuntimePath));
            if (config is null) return;
            var context = new AbilitySyncValidationContext
            {
                ExpectedMatchId = config.MatchId,
                ExpectedRevision = config.Revision,
                // The old version was stored by the standalone mode. Keep its digest
                // intact during recovery; it is not accepted for new web transactions.
                ExpectedCatalogVersion = config.CatalogVersion == "1.12.0" ? "1.12.0" : AbilityCatalogVersion,
                ExpectedSeatCount = config.Seats.Count,
                KnownAbilityIds = new HashSet<string>(AbilityIds, StringComparer.Ordinal),
            };
            var applier = new AbilitySyncApplier(context);
            var result = applier.Apply(config);
            if (!result.Ok) return;
            var runtimeResult = _adapter?.ApplyConfirmedConfig(config);
            if (runtimeResult is { Ok: false })
                throw new InvalidOperationException($"Ability runtime restore rejected confirmed config: {runtimeResult.Code}");
            _activeConfig = applier.Current;
            _abilitySyncInbox.Confirm(config);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[草台杯] Failed to restore ability sync runtime state: {ex.Message}");
        }
    }
    // The bridge sends one roster at a time. A fresh begin supersedes incomplete
    // delivery, even across matches. A retry may change only the delivery ID.
    internal sealed class AbilitySyncInbox
    {
        private PendingAbilitySyncTransaction? _pending;
        private AbilitySyncFinalAckEnvelope? _receipt;

        public void Begin(AbilitySyncBeginEnvelope begin)
        {
            _pending = new PendingAbilitySyncTransaction(begin);
            _receipt = null;
        }

        public PendingAbilitySyncTransaction? Find(string syncId) =>
            _pending?.Begin.SyncId == syncId ? _pending : null;

        public PendingAbilitySyncTransaction? Take(string syncId)
        {
            var transaction = Find(syncId);
            if (transaction is not null) _pending = null;
            return transaction;
        }

        public AbilitySyncFinalAckEnvelope Confirm(AbilitySyncConfig config) =>
            _receipt = new AbilitySyncFinalAckEnvelope("success", config.SyncId, config.MatchId,
                config.Revision, config.ContentDigest, config.Seats.Count);

        public AbilitySyncFinalAckEnvelope? Replay(AbilitySyncCommitEnvelope commit, AbilitySyncConfig? active) =>
            _receipt is { } receipt && receipt.SyncId == commit.SyncId
                && receipt.ContentDigest == commit.ContentDigest && active?.ContentDigest == receipt.ContentDigest
                ? receipt : null;

        public void Clear()
        {
            _pending = null;
            _receipt = null;
        }
    }

    internal sealed class PendingAbilitySyncTransaction(AbilitySyncBeginEnvelope begin)
    {
        public AbilitySyncBeginEnvelope Begin { get; } = begin;
        public List<string> BannedAbilityIds { get; set; } = [.. begin.BannedAbilityIds];
        public List<AbilitySyncSeatEnvelope> Seats { get; } = [];
    }
}
