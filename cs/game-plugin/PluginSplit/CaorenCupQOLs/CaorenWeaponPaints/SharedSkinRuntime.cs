using CaorenCup.Contracts;
using CaorenCup.WeaponPaints.Core;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Menu;
using Microsoft.Extensions.Logging;

namespace CaorenCup.WeaponPaints;

public partial class CaorenWeaponPaintsPlugin
{
    // These dictionaries are only read or written on the game thread.
    private readonly Dictionary<string, long> _sharedRequests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PlayerLoadout> _pendingShared = new(StringComparer.Ordinal);
    private readonly HashSet<string> _sharedUnknown = new(StringComparer.Ordinal);
    private long _sharedRequestSequence;

    private bool CanWriteScope(string steamId, SkinLoadoutScope? scope)
    {
        if (!Config.EnableSharedSkinGroups) return scope is null;
        if (!ulong.TryParse(steamId, out var id)) return false;
        var binding = SkinAccountDirectory.Resolve(id);
        return binding.Known && string.Equals(binding.IdentityId, scope?.AccountId, StringComparison.Ordinal);
    }

    private void RefreshSharedAccountBindings()
    {
        if (!_runtimeActive || !_schemaReady || !Config.EnableSharedSkinGroups) return;
        foreach (var player in Utilities.GetPlayers().Where(WeaponPaintsUtility.IsPlayerValid))
        {
            var id = player.SteamID.ToString();
            var binding = SkinAccountDirectory.Resolve(player.SteamID);
            if (!binding.Known)
            {
                _sharedUnknown.Add(id);
                continue;
            }
            if (_sharedRequests.ContainsKey(id)) continue;
            var recovered = _sharedUnknown.Remove(id);
            var loaded = _pendingShared.GetValueOrDefault(id) ?? _loadoutCache.Get(id);
            if (recovered || loaded is null || !string.Equals(loaded.Scope?.AccountId, binding.IdentityId, StringComparison.Ordinal))
                _ = LoadSharedPlayerAsync(player, false);
        }
    }

    private async Task LoadSharedPlayerAsync(CCSPlayerController player, bool force, bool notify = false, bool atSpawn = false)
    {
        if (_repository is null || !_runtimeActive || !WeaponPaintsUtility.IsPlayerValid(player)) return;
        var steamId = player.SteamID.ToString();
        var binding = SkinAccountDirectory.Resolve(player.SteamID);
        if (!binding.Known)
        {
            if (notify) Print(player, "暂时无法确认皮肤组归属，请稍后刷新配置。");
            return;
        }
        var request = ++_sharedRequestSequence;
        _sharedRequests[steamId] = request;
        var controller = player.EntityHandle.Raw;
        var pawn = player.PlayerPawn.Raw;
        try
        {
            var loadout = await _repository.LoadForAccountAsync(steamId, binding.IdentityId).ConfigureAwait(false);
            _databaseConnected = true;
            Server.NextFrame(() =>
            {
                if (!_sharedRequests.TryGetValue(steamId, out var latest) || latest != request) return;
                _sharedRequests.Remove(steamId);
                if (!_runtimeActive || !WeaponPaintsUtility.IsPlayerValid(player) || player.EntityHandle.Raw != controller ||
                    player.SteamID.ToString() != steamId || !CanWriteScope(steamId, loadout.Scope)) return;
                var stillSpawning = atSpawn && player.PlayerPawn.Raw == pawn;
                var decision = RefreshPolicy.Decide(new RefreshContext(Config.Enabled, true, player.PawnIsAlive,
                    IsWarmup(), _officialRoundActive, force || stillSpawning));
                if (decision == RefreshDecision.QueueForSpawn)
                {
                    _pendingShared[steamId] = loadout;
                    if (notify) Print(player, "已读取配置，将在下次出生时应用。");
                    return;
                }
                if (decision != RefreshDecision.ApplyNow) return;
                _pendingShared.Remove(steamId);
                ApplySharedLoadout(player, loadout);
                if (player.PawnIsAlive) ApplyAll(player);
                if (notify) Print(player, "皮肤已刷新。");
            });
        }
        catch (Exception ex)
        {
            _databaseConnected = false;
            Logger.LogWarning("读取共享换肤配置失败：{Message}", ex.Message);
            Server.NextFrame(() =>
            {
                if (_sharedRequests.TryGetValue(steamId, out var latest) && latest == request) _sharedRequests.Remove(steamId);
                if (notify && WeaponPaintsUtility.IsPlayerValid(player) && player.EntityHandle.Raw == controller)
                    Print(player, "读取换肤配置失败，请稍后重试。");
            });
        }
    }

    private void ApplySharedLoadout(CCSPlayerController player, PlayerLoadout loadout)
    {
        var previous = _loadoutCache.Get(loadout.SteamId);
        if (previous?.Scope != loadout.Scope)
        {
            _menus?.CancelInput(player.SteamID);
            MenuManager.CloseActiveMenu(player);
        }
        _loadoutCache.Set(loadout);
        _loadedPlayers[loadout.SteamId] = 0;
        LegacyLoadoutAdapter.ApplyToRuntime(player.Slot, loadout);
    }

    private void ApplyPendingSharedAtSpawn(CCSPlayerController player)
    {
        var id = player.SteamID.ToString();
        if (_pendingShared.Remove(id, out var pending) && CanWriteScope(id, pending.Scope)) ApplySharedLoadout(player, pending);
        // Re-read the active pointer as an offline or missed refresh notification is possible.
        _ = LoadSharedPlayerAsync(player, false, atSpawn: true);
    }

    private async Task IncrementSharedStatTrakAsync(CCSPlayerController player, CBasePlayerWeapon weapon, PlayerLoadout used,
        TeamSide team, WeaponSelection selection)
    {
        if (_repository is null || used.Scope is not { GroupId: not null } scope || !CanWriteScope(used.SteamId, scope)) return;
        var controller = player.EntityHandle.Raw;
        var weaponHandle = weapon.EntityHandle.Raw;
        try
        {
            var count = await _repository.IncrementGroupStatTrakAsync(scope, team, selection.WeaponDefIndex, selection.PaintId).ConfigureAwait(false);
            if (count is null) return;
            Server.NextFrame(() =>
            {
                if (!WeaponPaintsUtility.IsPlayerValid(player) || player.EntityHandle.Raw != controller ||
                    player.SteamID.ToString() != used.SteamId || !ReferenceEquals(_loadoutCache.Get(used.SteamId), used)) return;
                int updatedCount;
                lock (used)
                {
                    var saved = used.GetWeapon(team, selection.WeaponDefIndex);
                    if (saved?.StatTrakEnabled != true || saved.PaintId != selection.PaintId) return;
                    updatedCount = saved.StatTrakCount = Math.Max(saved.StatTrakCount, count.Value);
                    LegacyLoadoutAdapter.ApplyToRuntime(player.Slot, used);
                }
                if (!weapon.IsValid || weapon.EntityHandle.Raw != weaponHandle) return;
                CAttributeListSetOrAddAttributeValueByName.Invoke(
                    weapon.AttributeManager.Item.NetworkedDynamicAttributes.Handle, "kill eater", ViewAsFloat((uint)updatedCount));
                CAttributeListSetOrAddAttributeValueByName.Invoke(
                    weapon.AttributeManager.Item.AttributeList.Handle, "kill eater", ViewAsFloat((uint)updatedCount));
            });
        }
        catch (Exception ex)
        {
            Logger.LogWarning("保存共享皮肤组 StatTrak 失败：{Message}", ex.Message);
        }
    }
}
