using System.Text;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using Microsoft.Extensions.Logging;
using System.Text.Json.Serialization;

namespace CaorenCupPlugin;

public sealed class PlayerProfileHeartbeat
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; }
    [JsonPropertyName("namesLocked")] public bool NamesLocked { get; set; }
    [JsonPropertyName("names")] public Dictionary<string, string> Names { get; set; } = new(StringComparer.Ordinal);
    [JsonPropertyName("skinAccounts")] public Dictionary<string, string?>? SkinAccounts { get; set; }
    [JsonPropertyName("skillKeys")] public Dictionary<string, string?[]>? SkillKeys { get; set; }
}

public sealed class PlayerProfileNames
{
    private sealed record Connection(uint Handle, string Original, string? Override);
    private readonly Dictionary<string, Connection> _connections = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _matchNames = new(StringComparer.Ordinal);
    private string? _matchId;

    public void ObserveMatch(string? matchId)
    {
        if (matchId == _matchId) return;
        _matchId = matchId;
        _matchNames.Clear();
    }

    public void Prune(IReadOnlySet<string> connected)
    {
        foreach (var key in _connections.Keys.Where(id => !connected.Contains(id)).ToArray())
            _connections.Remove(key);
    }

    public string Resolve(string id, uint handle, string current, bool enabled, bool locked, string? candidate)
    {
        var previous = _connections.GetValueOrDefault(id);
        var sameConnection = previous?.Handle == handle;
        var original = sameConnection && current == previous!.Override ? previous.Original : current;
        if (locked && !enabled) return current;
        var desired = enabled ? (locked ? _matchNames.GetValueOrDefault(id) ?? candidate : candidate) : null;
        if (desired is not null && (string.IsNullOrWhiteSpace(desired) || Encoding.UTF8.GetByteCount(desired) > 127 ||
                                    desired.Any(char.IsControl))) desired = null;
        if (desired is not null)
        {
            _matchNames[id] = desired;
            _connections[id] = new Connection(handle, original, desired);
            return desired;
        }
        if (!locked && enabled) _matchNames[id] = original;
        else if (!locked) _matchNames.Remove(id);
        _connections[id] = new Connection(handle, original, null);
        return original;
    }
}

public sealed partial class CaorenCupPlugin
{
    private readonly PlayerProfileNames _profileNames = new();
    private sealed record AccountSnapshot(Dictionary<string, string?> Accounts, long Expires);
    private volatile AccountSnapshot? _skinAccounts;

    private (bool Known, string? IdentityId) ReadSkinAccount(ulong steamId)
    {
        var snapshot = _skinAccounts;
        return snapshot is not null && Environment.TickCount64 <= snapshot.Expires &&
               snapshot.Accounts.TryGetValue(steamId.ToString(), out var id)
            ? (true, id)
            : (false, null);
    }

    private void ApplyPlayerProfilesOnGameThread(PluginHeartbeatResponse? state, bool locallyLive)
    {
        var packet = state?.PlayerProfiles;
        _skinAccounts = packet?.SkinAccounts is { } accounts
            ? new AccountSnapshot(accounts, Environment.TickCount64 + Math.Max(15_000L, (long)(_config.HeartbeatSeconds * 3_000)))
            : null;

        var players = Utilities.GetPlayers().Where(player => player.IsValid && !player.IsBot && !player.IsHLTV).ToArray();
        _profileNames.ObserveMatch(state?.MatchId);
        _profileNames.Prune(players.Select(player => player.SteamID.ToString()).ToHashSet(StringComparer.Ordinal));
        var locked = packet?.NamesLocked == true || (locallyLive && state?.Phase != "Scoreboard");
        foreach (var player in players)
        {
            var id = player.SteamID.ToString();
            var current = player.PlayerName;
            var enabled = packet?.Enabled == true && state?.BindingStatus?.GetValueOrDefault(id) == true;
            var candidate = locked && packet?.NamesLocked != true ? null : packet?.Names.GetValueOrDefault(id);
            var desired = _profileNames.Resolve(id, player.EntityHandle.Raw, current, enabled,
                locked, candidate);
            if (desired == current) continue;
            try
            {
                player.PlayerName = desired;
                Utilities.SetStateChanged(player, "CBasePlayerController", "m_iszPlayerName");
            }
            catch (InvalidOperationException ex)
            {
                Logger.LogWarning(ex, "[草台杯] 比赛服未能更新玩家昵称。");
            }
        }
    }
}
