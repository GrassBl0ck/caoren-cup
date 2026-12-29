using System.Net.Http.Json;
using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging;

namespace CaorenCupPlugin;

public sealed partial class CaorenCupPlugin : IGameAbilityMenuBridge
{
    private GameAbilityMenuSnapshot? _gameAbilityMenu;
    private DateTimeOffset _gameAbilityMenuReceivedAt;
    private readonly HashSet<string> _pendingGameAbilityActions = new(StringComparer.Ordinal);

    GameAbilityMenuView? IGameAbilityMenuBridge.Read(CCSPlayerController player)
    {
        var menu = _gameAbilityMenu;
        if (!IsRealPlayer(player) || menu is null || menu.MatchId != _currentMatchId
            || DateTimeOffset.UtcNow - _gameAbilityMenuReceivedAt > TimeSpan.FromSeconds(12)) return null;
        var steamId = player.SteamID.ToString();
        var seat = menu.Seats.FirstOrDefault(entry => entry.SteamId == steamId);
        if (seat is not null && _pendingGameAbilityActions.Contains(steamId))
            seat = seat with { CanAct = false };
        return new(menu.MatchId, menu.Turn, menu.Phase, menu.Banned, menu.Catalog, seat);
    }

    bool IGameAbilityMenuBridge.Submit(CCSPlayerController player, GameAbilityMenuView view, GameAbilityMenuAction action)
    {
        var current = ((IGameAbilityMenuBridge)this).Read(player);
        if (_isUnloading || current?.Seat is not { CanAct: true } seat || current.MatchId != view.MatchId
            || current.Turn != view.Turn || !_pendingGameAbilityActions.Add(seat.SteamId)) return false;
        var userId = player.UserId;
        _ = SendGameAbilityActionAsync(seat.SteamId, userId, view, action);
        return true;
    }

    private async Task SendGameAbilityActionAsync(string steamId, int? userId, GameAbilityMenuView view, GameAbilityMenuAction action)
    {
        var message = "异能选择未确认，请查看当前状态后重试。";
        try
        {
            using var response = await _http.PostAsJsonAsync("api/plugin/ability-bp-action", new
            {
                steamId, host = _heartbeatInstanceId, matchId = view.MatchId, turn = view.Turn,
                action = action.Action, abilityId = action.AbilityId, selected = action.Selected,
                expectedSelection = action.ExpectedSelection,
            }, _jsonOptions, _outboundCts.Token);
            var result = await response.Content.ReadFromJsonAsync<GameAbilityActionReply>(_jsonOptions, _outboundCts.Token);
            if (!string.IsNullOrWhiteSpace(result?.Message)) message = result.Message;
        }
        catch (Exception ex)
        {
            if (!_isUnloading) Logger.LogDebug(ex, "Unable to submit game ability draft action.");
        }

        if (_isUnloading) return;
        await GameThreadApplicationScheduler.ScheduleAsync(GameThreadApplicationScheduler.HibernationSafeServerSchedule, () =>
        {
            _pendingGameAbilityActions.Remove(steamId);
            if (_isUnloading) return;
            if (_currentMatchId == view.MatchId && FindPlayerBySteamId(steamId) is { } player && player.UserId == userId)
                CaorenCupChat.PrintToChat(player, message);
            RequestMatchStateHeartbeat();
        });
    }

    private sealed record GameAbilityActionReply(string? Message);
}
