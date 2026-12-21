using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;

namespace CaorenCupPlugin;

public partial class CaorenCupPlugin
{
    // Only a new connect-full event may create a check. Never infer arrivals from the roster.
    private readonly Dictionary<int, DesktopArrival> _arrivals = new();

    private void TrackDesktopArrival(CCSPlayerController player)
    {
        if (_isUnloading || string.IsNullOrWhiteSpace(_config.PluginToken) ||
            _config.PluginToken == "CHANGE_ME_PLUGIN_TOKEN") return;
        try
        {
            if (player.UserId is not int userId || userId < 0) return;
            var slot = player.Slot;
            var handle = player.EntityHandle.Raw;
            if (_arrivals.TryGetValue(slot, out var previous) && previous.SameConnection(userId, handle)) return;

            var arrival = new DesktopArrival(userId, handle, player.SteamID, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            _arrivals[slot] = arrival;
            CheckDesktopArrival(slot, arrival);
        }
        catch (InvalidOperationException) { } // Player left during the callback.
    }

    private void CheckDesktopArrival(int slot, DesktopArrival arrival)
    {
        if (_isUnloading || !_arrivals.TryGetValue(slot, out var current) || current != arrival) return;
        try
        {
            var player = Utilities.GetPlayerFromSlot(slot);
            if (!IsRealPlayer(player) || player!.Connected != PlayerConnectedState.Connected ||
                !arrival.SameConnection(player.UserId, player.EntityHandle.Raw)) return;

            var decision = arrival.Check(player.SteamID, player.AuthorizedSteamID?.SteamId64,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            if (decision == ArrivalDecision.Wait)
            {
                AddTimer(1.0f, () => CheckDesktopArrival(slot, arrival), TimerFlags.STOP_ON_MAPCHANGE);
                return;
            }

            if (decision != ArrivalDecision.Confirmed ||
                DesktopArrival.RemoteAddress(player.IpAddress) is not { } address) return;

            _ = arrival.NotifyAsync(_http, address, Environment.GetEnvironmentVariable("CAOREN_FORMAL_MATCH_ID"),
                _outboundCts.Token);
        }
        catch (InvalidOperationException) { } // A disconnected slot must not be retried.
    }
}

internal enum ArrivalDecision { Ignore, Wait, Confirmed }

internal sealed class DesktopArrival(int userId, uint handle, ulong steamId, long connectedAt)
{
    private const int MaxWaitSeconds = 10;
    private int _attempts;
    private ArrivalDecision _state = ArrivalDecision.Wait;

    internal bool SameConnection(int? currentUserId, uint currentHandle) =>
        userId == currentUserId && handle == currentHandle;

    internal ArrivalDecision Check(ulong currentId, ulong? authorizedId, long now)
    {
        if (_state != ArrivalDecision.Wait) return ArrivalDecision.Ignore;
        if (steamId == 0) steamId = currentId; // Steam may not have populated the controller yet.
        var elapsed = now - connectedAt;
        if (elapsed is >= 0 and <= MaxWaitSeconds * 1000 && currentId == steamId)
        {
            if (steamId != 0 && authorizedId is > 0)
            {
                _state = authorizedId == steamId ? ArrivalDecision.Confirmed : ArrivalDecision.Ignore;
                return _state;
            }
            if (++_attempts <= MaxWaitSeconds && elapsed < MaxWaitSeconds * 1000) return ArrivalDecision.Wait;
        }
        _state = ArrivalDecision.Ignore;
        return _state;
    }

    internal static string? RemoteAddress(string? endpoint)
    {
        if (string.IsNullOrEmpty(endpoint) || endpoint.Contains('%')) return null;
        if (!IPAddress.TryParse(endpoint, out var ip))
        {
            if (!IPEndPoint.TryParse(endpoint, out var parsed)) return null;
            ip = parsed.Address;
        }
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
            ip.ToString() != endpoint.Split(':')[0]) return null;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) ||
            ip.IsIPv6Multicast || ip.GetAddressBytes() is [>= 224, _, _, _]) return null;
        return ip.ToString();
    }

    internal async Task NotifyAsync(HttpClient http, string address, string? formalHostMatchId, CancellationToken stop)
    {
        if (_state != ArrivalDecision.Confirmed) return;
        _state = ArrivalDecision.Ignore;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var fields = new Dictionary<string, object>
            {
                ["steamId"] = steamId.ToString(CultureInfo.InvariantCulture),
                ["address"] = address,
                ["connectedAt"] = connectedAt,
            };
            if (!string.IsNullOrWhiteSpace(formalHostMatchId)) fields["formalHostMatchId"] = formalHostMatchId;
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/plugin/desktop-arrival")
            {
                Content = JsonContent.Create(fields),
            };
            // Old sites may return an error page. Admission still comes from the normal heartbeat.
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            // No retries or logging of personal data. The next connection can verify again.
        }
    }
}
