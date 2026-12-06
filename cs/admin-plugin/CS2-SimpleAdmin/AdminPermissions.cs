using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CS2_SimpleAdmin.Managers;
using Microsoft.Extensions.Logging;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace CS2_SimpleAdmin;

public partial class CS2_SimpleAdmin
{
    private readonly SemaphoreSlim _permissionReloadGate = new(1);
    private int _permissionReloadRevision;
    private bool _permissionUnloading;
    private Timer? _permissionExpiry;
    private AdminPermissionSnapshot? _activePermissions;

    public void ReloadAdmins(CCSPlayerController? caller)
    {
        if (DatabaseProvider is null || _permissionUnloading) return;
        var actor = caller?.SteamID;
        var revision = Interlocked.Increment(ref _permissionReloadRevision);
        var nativeGroups = Path.Combine(Server.GameDirectory, "csgo", "addons", "counterstrikesharp", "configs", "admin_groups.json");
        var moduleDirectory = ModuleDirectory;
        _ = Task.Run(async () =>
        {
            await _permissionReloadGate.WaitAsync();
            try
            {
                if (revision != Volatile.Read(ref _permissionReloadRevision)) return;
                var snapshot = await PermissionManager.ReadPermissions(nativeGroups, Time.ActualDateTime());
                await PermissionManager.WritePermissionFiles(snapshot, moduleDirectory);
                await Server.NextWorldUpdateAsync(() =>
                {
                    if (_permissionUnloading || revision != _permissionReloadRevision) return;
                    ApplyPermissionSnapshot(snapshot);
                    Logger.LogInformation("Loaded {Admins} database admins and {Groups} database admin groups.",
                        snapshot.Players.Count, snapshot.DatabaseGroups.Count);
                    if (caller is not null)
                        ReplyToPermissionActor(caller, actor, "管理员和权限组已重新加载。");
                });
            }
            catch (Exception error)
            {
                Logger.LogError(error, "Unable to reload database permissions.");
                Server.NextWorldUpdate(() => ReplyToPermissionActor(caller, actor, "管理员权限加载失败，请检查服务器日志。"));
            }
            finally
            {
                _permissionReloadGate.Release();
            }
        });
    }

    private void RunPermissionChange(CCSPlayerController? caller, Func<Task<bool>> mutate, string success, string failure)
    {
        var actor = caller?.SteamID;
        _ = Task.Run(async () =>
        {
            bool changed;
            try { changed = await mutate(); }
            catch (Exception error)
            {
                Logger.LogError(error, "Unable to save a database permission change.");
                changed = false;
            }

            await Server.NextWorldUpdateAsync(() =>
            {
                if (_permissionUnloading) return;
                if (changed) ReloadAdmins(null);
                ReplyToPermissionActor(caller, actor, changed ? success : failure);
            });
        });
    }

    private void ApplyPermissionSnapshot(AdminPermissionSnapshot snapshot)
    {
        var now = Time.ActualDateTime();
        if (snapshot.NextExpiration <= now) snapshot = snapshot.At(now);
        PermissionManager.ApplyPermissions(snapshot);
        _activePermissions = snapshot;
        _permissionExpiry?.Kill();
        _permissionExpiry = null;
        if (snapshot.NextExpiration is not { } expiration) return;
        var delay = (float)Math.Clamp((expiration - now).TotalSeconds, .05, 24 * 60 * 60);
        _permissionExpiry = AddTimer(delay, () =>
        {
            _permissionExpiry = null;
            if (!_permissionUnloading && ReferenceEquals(_activePermissions, snapshot))
                ApplyPermissionSnapshot(snapshot.At(Time.ActualDateTime()));
        });
    }

    private void ExpirePermissionsIfDue()
    {
        if (!_permissionUnloading && _activePermissions is { } snapshot &&
            snapshot.NextExpiration <= Time.ActualDateTime())
            ApplyPermissionSnapshot(snapshot.At(Time.ActualDateTime()));
    }

    private void StopPermissionReloads()
    {
        _permissionUnloading = true;
        Interlocked.Increment(ref _permissionReloadRevision);
        _permissionExpiry?.Kill();
        _permissionExpiry = null;
        _activePermissions = null;
        PermissionManager?.ClearAppliedPermissions();
    }

    private static void ReplyToPermissionActor(CCSPlayerController? caller, ulong? identity, string message)
    {
        if (caller is null || (caller.IsValid && caller.SteamID == identity))
            CaorenCupChat.Reply(caller, message);
    }
}
