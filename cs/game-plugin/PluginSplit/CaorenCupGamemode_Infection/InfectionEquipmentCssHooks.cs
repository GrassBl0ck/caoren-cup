using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Infection;

// One instance for the plugin lifetime. CSS removes plugin-owned listeners on unload;
// the two dynamic function hooks must be unhooked explicitly.
internal sealed class InfectionEquipmentCssHooks(BasePlugin plugin, Func<InfectionEquipmentCss?> equipment,
    Func<bool> modeOwnsBuying, Func<bool> canUseWorld, Action<Action> guard) : IDisposable
{
    private bool _canUse, _canAcquire;

    internal void Attach()
    {
        if (_canUse || _canAcquire) throw new InvalidOperationException("装备钩子已注册。");
        try
        {
            VirtualFunctions.CCSPlayer_WeaponServices_CanUseFunc.Hook(OnCanUse, HookMode.Pre);
            _canUse = true;
            VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Hook(OnCanAcquire, HookMode.Pre);
            _canAcquire = true;
            foreach (var name in new[] { "buy", "buymenu", "autobuy", "rebuy", "buyammo1", "buyammo2", "sellback" })
                plugin.AddCommandListener(name, OnBuy, HookMode.Pre);
            plugin.AddCommandListener("drop", OnDrop, HookMode.Pre);
            new WarmupPlan([], typeof(InfectionEquipmentCssHooks))
                .LimitTo(typeof(InfectionEquipmentCssHooks), nameof(OnDamage)).PrepareImmediately();
            plugin.RegisterListener<Listeners.OnEntityTakeDamagePre>(OnDamage);
            plugin.RegisterListener<Listeners.OnEntityDeleted>(e => guard(() => equipment()?.Deleted(e)));
            plugin.RegisterListener<Listeners.OnPlayerButtonsChanged>((p, pressed, _) =>
            {
                if ((pressed & CounterStrikeSharp.API.PlayerButtons.Reload) != 0) guard(() => equipment()?.UsedWeapon(p));
            });
            plugin.RegisterEventHandler<EventWeaponFire>((ev, _) => canUseWorld() ? ObservedUse(ev.Userid) : HookResult.Continue);
            plugin.RegisterEventHandler<EventWeaponReload>((ev, _) => canUseWorld() ? ObservedUse(ev.Userid) : HookResult.Continue);
        }
        catch { Dispose(); throw; }
    }

    private HookResult OnBuy(CCSPlayerController? player, CommandInfo _) => !canUseWorld() || !modeOwnsBuying() || player is null ||
        equipment()?.MayPurchase(player) == true ? HookResult.Continue : HookResult.Handled;

    private HookResult OnDrop(CCSPlayerController? player, CommandInfo _)
    {
        var result = HookResult.Continue;
        guard(() => result = equipment()?.Drop(player) ?? HookResult.Continue);
        return result;
    }

    private HookResult OnCanUse(DynamicHook hook)
    {
        if (!canUseWorld() || equipment() is not { } current) return HookResult.Continue;
        var result = HookResult.Stop;
        guard(() => result = current.CanUse(hook));
        if (result == HookResult.Stop) hook.SetReturn(false);
        return result;
    }

    private HookResult OnCanAcquire(DynamicHook hook)
    {
        if (!canUseWorld()) return HookResult.Continue;
        var current = equipment();
        bool mode = modeOwnsBuying();
        if (current is null && !mode) return HookResult.Continue;
        var result = HookResult.Stop;
        bool ok = false;
        guard(() =>
        {
            result = current?.CanAcquire(hook, mode) ?? (hook.GetParam<AcquireMethod>(2) == AcquireMethod.PickUp
                ? HookResult.Continue : InfectionEquipmentCss.DenyPurchase(hook));
            ok = true;
        });
        return ok ? result : InfectionEquipmentCss.DenyPurchase(hook);
    }

    private HookResult OnDamage(CBaseEntity _, CTakeDamageInfo info)
    {
        guard(() => equipment()?.Damage(info));
        return HookResult.Continue;
    }
    private HookResult ObservedUse(CCSPlayerController? player)
    {
        guard(() => equipment()?.UsedWeapon(player));
        return HookResult.Continue;
    }

    public void Dispose()
    {
        if (_canAcquire) { VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Unhook(OnCanAcquire, HookMode.Pre); _canAcquire = false; }
        if (_canUse) { VirtualFunctions.CCSPlayer_WeaponServices_CanUseFunc.Unhook(OnCanUse, HookMode.Pre); _canUse = false; }
    }
}
