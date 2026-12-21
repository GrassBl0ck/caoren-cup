using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCupPlugin;

public partial class CaorenCupPlugin
{
    private const double BindingReminderInterval = 8;
    private readonly Dictionary<string, bool> _bindingStatus = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _nextBindingReminder = new(StringComparer.Ordinal);
    private string? _bindingReminderMatchId;

    private static string DescribeLobbyReminder(LobbyReminderMode mode) => mode switch
    {
        LobbyReminderMode.Off => "关闭",
        LobbyReminderMode.Remind => "软提醒",
        LobbyReminderMode.RequireBinding => "绑定后可以加入队伍",
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    private void SetLobbyReminderMode(LobbyReminderMode mode)
    {
        _lobbyReminderMode = mode;
        if (mode == LobbyReminderMode.RequireBinding)
        {
            TickBindingAdmission();
            RequestMatchStateHeartbeat();
            return;
        }

        _nextBindingReminder.Clear();
        EnforceTeamAssignments();
    }

    private void StartFormalBindingAdmission(string? matchId)
    {
        if (string.IsNullOrWhiteSpace(matchId) ||
            string.Equals(_bindingReminderMatchId, matchId, StringComparison.Ordinal)) return;
        _bindingReminderMatchId = matchId;
        SetLobbyReminderMode(LobbyReminderMode.RequireBinding);
    }

    private void FinishFormalBindingAdmission()
    {
        if (_bindingReminderMatchId is not null) SetLobbyReminderMode(LobbyReminderMode.Off);
    }

    private bool IsBindingAdmissionRequired(CCSPlayerController player) =>
        _lobbyReminderMode == LobbyReminderMode.RequireBinding &&
        (!_bindingStatus.TryGetValue(player.SteamID.ToString(), out var bound) || !bound);

    private void ApplyBindingStatus(Dictionary<string, bool>? checks)
    {
        if (checks is null) return;

        var connected = GetConnectedRealPlayerSteamIds();
        foreach (var cached in _bindingStatus.Keys.Where(id => !connected.Contains(id)).ToArray())
            _bindingStatus.Remove(cached);
        foreach (var (id, bound) in checks)
            if (connected.Contains(id)) _bindingStatus[id] = bound;
    }

    private void TickBindingAdmission()
    {
        if (_isUnloading || _lobbyReminderMode != LobbyReminderMode.RequireBinding) return;
        var bindingCompleted = false;
        foreach (var player in Utilities.GetPlayers().Where(IsRealPlayer))
        {
            var steamId = player.SteamID.ToString();
            if (!IsBindingAdmissionRequired(player))
            {
                if (_nextBindingReminder.Remove(steamId))
                {
                    CaorenCupChat.PrintToChat(player, "CS 游戏身份已确认。");
                    bindingCompleted = true;
                }
                continue;
            }

            if (player.Team != CsTeam.Spectator) player.ChangeTeam(CsTeam.Spectator);
            if (!_bindingStatus.ContainsKey(steamId)) continue;
            var now = Server.EngineTime;
            if (now < _nextBindingReminder.GetValueOrDefault(steamId)) continue;
            _nextBindingReminder[steamId] = now + BindingReminderInterval;
            CaorenCupChat.PrintToChat(player, "请在客户端点「绑定此账号」，再从客户端进入服务器。确认后就能加入队伍。");
        }
        if (bindingCompleted) EnforceTeamAssignments();
    }
}
