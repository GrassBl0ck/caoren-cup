using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.ValveConstants.Protobuf;

namespace CaorenCup.Core;

internal static class ModeBotCleanup
{
    [ThreadStatic] private static bool _clearing;

    internal static bool Eligible(bool isBot, bool isTv, int team) => isBot && !isTv && team is 2 or 3;

    private static bool Target(CCSPlayerController? player) =>
        player is { IsValid: true, Connected: PlayerConnectedState.Connected } &&
        Eligible(player.IsBot, player.IsHLTV, player.TeamNum);

    private static bool ClearRequest(string command)
    {
        const string quota = "bot_quota";
        var text = command.AsSpan().Trim();
        if (text.Equals("bot_kick", StringComparison.OrdinalIgnoreCase)) return true;
        if (text.Length <= quota.Length || !text.StartsWith(quota, StringComparison.OrdinalIgnoreCase)
            || !char.IsWhiteSpace(text[quota.Length])) return false;
        var value = text[quota.Length..].Trim();
        return value.SequenceEqual("0") || value.SequenceEqual("\"0\"");
    }

    internal static void ApplyStartupPolicy(Func<int?> readQuota, Action<string> execute, Action<string> warn)
    {
        // Initial suppression is best-effort. The scheduled waiting-mode setup
        // will run the guarded cleanup again after the map has initialized.
        try
        {
            if (readQuota() > 0) execute("bot_quota 0");
        }
        catch (Exception ex)
        {
            warn(ex.Message);
        }
    }

    internal static void Execute(string command) =>
        Route(command, Server.ExecuteCommand, RemoveGameplayBots, ZeroQuotaNow);

    internal static void Route(string command, Action<string> send, Func<bool> clear, Action zeroQuotaNow)
    {
        if (!ClearRequest(command))
        {
            send(command);
            return;
        }
        // A disconnect may synchronously raise a round-end callback. A nested
        // cleanup must not lower the quota while the outer one is still draining.
        if (_clearing) return;
        _clearing = true;
        try
        {
            if (!clear())
                throw new InvalidOperationException("仍有非电视台机器人在线，已保留配额，请重试。");

            // An already queued mp_warmup_end can refill bots before a buffered
            // quota change runs. Zero immediately, then keep the normal queued
            // write in order with other settings and any later rollback.
            zeroQuotaNow();
            send("bot_quota 0");
        }
        finally
        {
            _clearing = false;
        }
    }

    private static void ZeroQuotaNow()
    {
        var quota = ConVar<int>.Find("bot_quota")
            ?? throw new InvalidOperationException("无法读取机器人配额。");
        if (quota.Value != 0) quota.Value = 0;
    }

    private static bool RemoveGameplayBots()
    {
        // Clear dead bots before the living ones can end the round. A disconnect
        // can invalidate another slot; never target a replacement by slot alone.
        var targets = Utilities.GetPlayers().Where(Target)
            .Select(player => (player.Slot, Handle: player.EntityHandle.Raw, Alive: player.PawnIsAlive))
            .OrderBy(target => target.Alive)
            .ToArray();
        foreach (var target in targets)
        {
            var player = Utilities.GetPlayerFromSlot(target.Slot);
            if (!Target(player) || player!.EntityHandle.Raw != target.Handle) continue;
            player.Disconnect(NetworkDisconnectionReason.NETWORK_DISCONNECT_KICKED);
        }

        // Re-read all connected bots, including replacements or unassigned ones.
        // Do not drop the quota if the native disconnect has not completed.
        return !Utilities.GetPlayers().Any(player => player.IsValid &&
            player.Connected == PlayerConnectedState.Connected && player.IsBot && !player.IsHLTV);
    }
}
