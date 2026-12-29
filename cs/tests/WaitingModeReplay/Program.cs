using CaorenCup.Gamemodes.Deathmatch;
using CaorenCup.Gamemodes.Warmup;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Memory;

var dm = new DeathmatchPlugin();
var warmup = new WarmupPlugin();
var context = new GameModeRuntimeContext
{
    ExecuteServerCommand = Server.ExecuteCommand,
    GetCurrentMap = () => "test",
    Notify = _ => { }
};
var player = new CCSPlayerController(1);
var victim = new CCSPlayerController(2);
var hook = VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc;
var ammo = ConVar<int>.Ammo!;
var wallet = player.InGameMoneyServices;
var rules = Utilities.Proxy.GameRules;
Utilities.Players.AddRange([player, victim]);
var failures = 0;
void Check(string name, bool ok)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}");
    if (!ok) failures++;
}
void Frame() => Server.Drain(Server.Frames);
void World() => Server.Drain(Server.Worlds);
void Spawn() => dm.Fire(new EventPlayerSpawn(player));
void Buy(string name) => dm.Fire(new EventItemPurchase(player, name));
void Death() => dm.Fire(new EventPlayerDeath(victim, player));
void MapEnd() => dm.Listener<Listeners.OnMapEnd>()();
void MapStart() => dm.Listener<Listeners.OnMapStart>()("test");
bool Blocked(ushort item, AcquireMethod method = AcquireMethod.Buy)
{
    var query = new DynamicHook(method, item, AcquireResult.Allowed);
    return hook.Callback!(query) == HookResult.Handled &&
        query.GetReturn<AcquireResult>() == AcquireResult.NotAllowedByProhibition;
}

dm.Load(false);
warmup.Load(false);
Check("registration and waiting descriptors", CaorenCupGameModeRegistry.Snapshot().ToHashSet().SetEquals([dm, warmup])
    && dm.Descriptor.WaitingOnly && warmup.Descriptor.WaitingOnly && Server.Commands.Count == 0);
Check("validate without changing state", dm.ValidateStart(new(dm.Descriptor.Id, "test", 0, new Dictionary<string, string>()), context).Success &&
    warmup.ValidateStart(new(warmup.Descriptor.Id, "test", 0, new Dictionary<string, string>()), context).Success && ammo.Value == 0 && !Blocked(1));
for (int round = 1; round <= 2; round++)
{
    Server.Commands.Clear();
    warmup.OnLiveStarted(context);
    warmup.OnStopped(context);
    warmup.OnWarmupStarted(context);
    warmup.OnStopped(context);
    Check($"warmup {round} both entry points and stop", Server.Commands.SequenceEqual(
        Enumerable.Repeat(new[] { "bot_kick", "mp_warmup_start", "mp_warmup_end" }, 2).SelectMany(x => x)));
    Server.Commands.Clear();
    MapStart();
    MapEnd();
    MapStart();
    CCSNavArea.Areas = [new(new(800 * round, 0, 0))];
    World();
    Check("obsolete map read discarded", CCSNavArea.Reads == round);
    Check("deathmatch start", dm.OnLiveStarted(context).Success && ammo.Value == 2 &&
        Server.Commands.SequenceEqual(["bot_kick","mp_warmup_end","mp_restartgame 1"]));
    Check("native purchase filter", Blocked(1) && Blocked(1, AcquireMethod.BuyWithCtrl)
        && !Blocked(7) && !Blocked(1, AcquireMethod.PickUp));
    player.PlayerPawn = new(new CCSPlayerPawn().EntityHandle.Raw);
    var pawn = player.Pawn;
    pawn.HideHUD = 4;
    player.GiveNamedItem("weapon_knife");
    player.GiveNamedItem("weapon_glock");
    wallet.Account = 100;
    Spawn();
    Check("spawn deferred", wallet.Account == 100 && pawn.Moves == 0);
    Frame();
    Check("spawn placement, wallet, armor, HUD, message", pawn.AbsOrigin == new Vector(800*round,0,1)
        && pawn.Moves == 1 && wallet.Account == 160000 && pawn.ArmorValue == 100
        && pawn.ItemServices.HasHelmet && pawn.HideHUD == 36 && player.Messages.Count == round);
    dm.Tick();
    Check("round clock hidden", rules.RoundTime == 0);
    wallet.Account = 9;
    Buy("m4a1");
    Buy("hegrenade");
    Frame();
    Check("wrong side and grenade ignored", wallet.Account == 9);
    Buy("weapon_ak47");
    Buy("deagle");
    Frame();
    Check("buy wallet", wallet.Account == 160000);
    player.PawnIsAlive = false;
    pawn.Health = 0;
    dm.Fire(new EventPlayerDeath(player,player));
    Spawn();
    Frame();
    Check("dead pawn untouched", pawn.Health == 0 && pawn.Moves == 1);
    player.PawnIsAlive = true;
    player.PlayerPawn = new(new CCSPlayerPawn().EntityHandle.Raw);
    player.GiveNamedItem("weapon_knife");
    player.GiveNamedItem("weapon_glock");
    Spawn();
    Frame();
    var alive = player.Pawn;
    Check("respawn restores chosen guns once", alive.WeaponServices.MyWeapons.Select(h=>h.Value!.DesignerName)
        .SequenceEqual(["weapon_knife","weapon_deagle","weapon_ak47"]) && player.Messages.Count == round);
    var gun = alive.WeaponServices.ActiveWeapon.Value!;
    alive.Health = 61;
    alive.ArmorValue = 12;
    alive.ItemServices.HasHelmet = false;
    gun.Clip1 = 3;
    Utilities.Updates.Clear();
    dm.Fire(new EventPlayerDeath(player,player));
    victim.IsBot = true;
    Death();
    victim.IsBot = false;
    Check("suicide and bot excluded", alive.Health == 61 && Utilities.Updates.Count == 0);
    Death();
    Check("kill and sync", alive.Health == 86 && alive.ArmorValue == 100 && alive.ItemServices.HasHelmet
        && gun.Clip1 == 30 && Utilities.Updates.SequenceEqual(["m_iHealth","m_ArmorValue","m_iClip1"]));
    Death();
    Check("health capped", alive.Health == 100);
    Spawn();
    player.Team = CsTeam.CounterTerrorist;
    Frame();
    Check("side changed before callback", alive.Moves == 1);
    player.Team = CsTeam.Terrorist;
    wallet.Account = 28;
    Spawn();
    Buy("ak47");
    player.SteamID = 99;
    Frame();
    Check("reused controller ignores previous player", alive.Moves == 1 && wallet.Account == 28);
    player.SteamID = 1;
    Spawn();
    Buy("ak47");
    wallet.Account = 30;
    dm.OnStopped(context);
    warmup.OnLiveStarted(context);
    Frame();
    dm.Tick();
    Check("exit restores HUD, clock, ammo; no callback", alive.HideHUD == 0 && pawn.HideHUD == 4
        && rules.RoundTime == 90 && ammo.Value == 0 && wallet.Account == 30 && alive.Moves == 1 && !Blocked(1));
    warmup.OnStopped(context);
}
dm.OnLiveStarted(context);
Spawn();
Buy("deagle");
dm.OnStopped(context);
dm.OnLiveStarted(context);
wallet.Account = 33;
Frame();
Check("stop and immediate restart cancels previous frame", wallet.Account == 33 && player.Pawn.Moves == 1);
Spawn();
Buy("deagle");
MapEnd();
Frame();
Check("pre-map-end frame cancelled", wallet.Account == 33 && player.Pawn.Moves == 1);
rules.WarmupPeriod = true;
Server.Commands.Clear();
dm.Tick();
Check("no clock or warmup writes in map gap", player.Pawn.HideHUD == 0 && Server.Commands.Count == 0);
Spawn();
Buy("ak47");
Frame();
Check("no new spawn or wallet work in map gap", wallet.Account == 33 && player.Pawn.Moves == 1);
MapStart();
CCSNavArea.Areas = [];
World();
ConVar<int>.Ammo = null;
Check("failed map reapply reported", !dm.OnLiveStarted(context).Success);
player.Pawn.Health = 43;
Death();
Check("failed reapply leaves rewards and restrictions off", player.Pawn.Health == 43 && !Blocked(1));
ConVar<int>.Ammo = ammo;
Check("successful retry", dm.OnLiveStarted(context).Success && Blocked(1));
rules.WarmupPeriod = false;
player.PlayerPawn = new(new CCSPlayerPawn().EntityHandle.Raw);
player.Team = CsTeam.CounterTerrorist;
player.GiveNamedItem("weapon_knife");
Spawn();
Frame();
Check("empty map keeps native spawn and CT does not inherit T purchases",
    player.Pawn.Moves == 0 && player.Pawn.ArmorValue == 100 && player.Pawn.WeaponServices.MyWeapons.Count == 1);
Buy("m4a1_silencer");
Frame();
player.PlayerPawn = new(new CCSPlayerPawn().EntityHandle.Raw);
player.GiveNamedItem("weapon_knife");
player.Pawn.WeaponServices.MyWeapons.Add(new(0));
var strips = player.Strips;
Spawn();
Frame();
Check("invalid inventory never stripped", player.Strips == strips);
player.Pawn.WeaponServices.MyWeapons.RemoveAt(1);
Spawn();
Frame();
Check("valid CT inventory restored on retry", player.Pawn.WeaponServices.ActiveWeapon.Value!.DesignerName == "weapon_m4a1_silencer");
dm.Tick();
Spawn();
Buy("deagle");
wallet.Account = 74;
dm.Unload(true);
warmup.Unload(true);
Frame();
Check("unload restores resources", wallet.Account == 74 && hook.Callback == null && ammo.Value == 0
    && player.Pawn.HideHUD == 0 && rules.RoundTime == 90 && CaorenCupGameModeRegistry.Snapshot().Length == 0);
// Exercise retries through Core rather than calling the provider directly.
dm = new DeathmatchPlugin();
warmup = new WarmupPlugin();
dm.Load(false);
warmup.Load(false);
bool failRestore = false;
void Execute(string command)
{
    if (failRestore && command.StartsWith("mp_limitteams "))
    {
        failRestore = false;
        throw new InvalidOperationException("interrupted restore");
    }
    Server.ExecuteCommand(command);
}
var layers = new CaorenCup.Core.ModeCvarLayers(Execute)
{
    Load = _ => [],
    Read = name => name == "mp_buytime" ? "75" : null
};
var managed = new CaorenCup.Features.ManagedCvarScope();
var session = new CaorenCup.Core.WaitingModeSession(managed, new()
{
    ExecuteServerCommand = Execute,
    GetCurrentMap = () => "test",
    Notify = _ => { }
}, layers);
Check("Core starts deathmatch", session.SwitchTo(dm).Success && Blocked(1));
wallet.Account = 24;
Spawn();
Buy("deagle");
player.IsValid = false;
Frame();
player.IsValid = true;
Check("departed player does not receive delayed wallet updates", wallet.Account == 24);
failRestore = true;
Check("failed restore prevents warmup", !session.SwitchTo(warmup).Success && !failRestore
    && !Blocked(1) && ammo.Value == 0 && managed.Count > 0);
Check("reselect after interrupted stop actually restarts deathmatch", session.SwitchTo(dm).Success
    && Blocked(1) && ammo.Value == 2 && managed.Count == dm.Descriptor.Cvars.Count);
Check("clean stop before independent map case", session.Stop().Success && managed.Count == 0
    && Server.Commands.Last(c => c.StartsWith("mp_limitteams ")) == "mp_limitteams 5");
Check("fresh start before map change", session.SwitchTo(dm).Success && Blocked(1));
layers.CaptureMapEnd();
MapEnd();
MapStart();
World();
ConVar<int>.Ammo = null;
Check("Core reports failed map reapply", !session.Reapply().Success && !Blocked(1));
Check("same selection cannot report success while ammo is missing", !session.SwitchTo(dm).Success);
ConVar<int>.Ammo = ammo;
Check("same selection recovers after map failure", session.SwitchTo(dm).Success && Blocked(1)
    && Server.Commands.Last(c => c.StartsWith("mp_buytime ")) == "mp_buytime 75");
Server.Commands.Clear();
Check("healthy reselect remains a no-op", session.SwitchTo(dm).Success && Server.Commands.Count == 0);
Check("switch and stop release all settings", session.SwitchTo(warmup).Success && ammo.Value == 0
    && !Blocked(1) && session.Stop().Success && managed.Count == 0);
dm.Unload(true);
warmup.Unload(true);
return failures;
