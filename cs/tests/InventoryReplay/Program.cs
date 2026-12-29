var plugin = new CaorenCupPlugin();
var config = new CaorenCupConfig();
var ammo = new AmmoFeature();
var armor = new ArmorFeature();
var money = new MoneyFeature();
var loadout = new LoadoutFeature();
ammo.Init(plugin);
ammo.OnConfigParsed(config);
armor.Init(plugin);
money.Init(plugin);
money.OnConfigParsed(config);
loadout.Init(plugin);

var a = new CCSPlayerController(1);
var b = new CCSPlayerController(2) { TeamNum = 3 };
Utilities.Players = [a, b];
var wallet = a.InGameMoneyServices!;
var other = b.InGameMoneyServices!;
void Check(string name, bool passed)
{
    Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name}");
    if (!passed) Environment.ExitCode = 1;
}

void Throw() => plugin.Emit(new EventGrenadeThrown(a, "flashbang"));
plugin.Run("css_ammo t 100 100");
plugin.Emit(new EventWeaponFire(a, "ak47"));
plugin.Emit(new EventWeaponFire(a, "knife"));
plugin.Emit(new EventWeaponFire(b, "ak47"));
Check("ammo.fire", a.PlayerPawn.Clip == 1 && b.PlayerPawn.Clip == 0);
Throw();
plugin.Emit(new EventGrenadeThrown(b, "weapon_hegrenade"));
Check("ammo.delay", a.Grenades.Count == 0);
plugin.Drain();
Check("ammo.target", a.Grenades.SequenceEqual(["weapon_flashbang"]) && b.Grenades.Count == 0);

void CancelGrenade(string name, Action change)
{
    a.Grenades.Clear();
    Throw();
    change();
    plugin.Drain();
    Check("ammo." + name, a.Grenades.Count == 0);
}
CancelGrenade("respawn", () => a.PlayerPawn = new(31));
CancelGrenade("personal", () => a.Personal = true);
a.Personal = false;
CancelGrenade("restart", () => plugin.Emit(new EventRoundStart()));
CancelGrenade("reopen", () =>
{
    plugin.Run("css_ammo 0");
    plugin.Run("css_ammo t 100 100");
});
a.Grenades.Clear();
Throw();
plugin.Drain();
Check("ammo.fresh", a.Grenades.Count == 1);

CancelGrenade("modeRestore", () =>
{
    ammo.OnConfigParsed(new());
    ammo.OnConfigParsed(config);
});
CancelGrenade("switchTeam", () => a.TeamNum = 3);
a.TeamNum = 2;
CancelGrenade("mapEnd", plugin.EndMap);
CancelGrenade("unload", ammo.OnUnload);

void Buy() => plugin.Emit(new EventItemPurchase(a, "item_kevlar"));
plugin.Run("css_armor t 150");
plugin.Emit(new EventItemPurchase(b, "item_assaultsuit"));
plugin.Emit(new EventItemPurchase(a, "item_helmet"));
Check("armor.target", a.PlayerPawn.ArmorValue == 100 && b.PlayerPawn.ArmorValue == 100);
Buy();
a.PlayerPawn.ArmorValue = 100;
plugin.Drain();
Check("armor.retry", a.PlayerPawn.ArmorValue == 150);
Buy();
plugin.Run("armor ct 80");
plugin.Drain();
Check("armor.retarget", a.PlayerPawn.ArmorValue == 150);
plugin.Run("armor all 150");
Buy();
a.PlayerPawn.ArmorValue = 135;
plugin.Drain();
Check("armor.wear", a.PlayerPawn.ArmorValue == 135);
Buy();
a.PlayerPawn.ArmorValue = 100;
plugin.Emit(new EventRoundStart());
plugin.Drain();
Check("armor.restart", a.PlayerPawn.ArmorValue == 100);
Buy();
a.PlayerPawn = new(41);
plugin.Drain();
Check("armor.respawn", a.PlayerPawn.ArmorValue == 100);

Buy();
armor.SetEnabled(false);
armor.SetEnabled(true);
a.PlayerPawn.ArmorValue = 100;
plugin.Drain();
Check("armor.reopen", a.PlayerPawn.ArmorValue == 100);
Buy();
a.PlayerPawn.ArmorValue = 100;
plugin.EndMap();
plugin.Drain();
Check("armor.mapEnd", a.PlayerPawn.ArmorValue == 100);

void Kill(int amount)
{
    var death = new EventPlayerDeath(a, b);
    plugin.Emit(death, HookMode.Pre);
    wallet.Account += amount;
    plugin.Emit(death);
}
void Round()
{
    plugin.Emit(new EventRoundEnd(2), HookMode.Pre);
    wallet.Account += 1000;
    other.Account += 500;
}
plugin.Run("css_cash all 2 1");
Round();
plugin.Drain();
Check("cash.twoPlayers", wallet.Account == 2000 && other.Account == 1000);
wallet.Account = 0;
Kill(300);
Kill(300);
plugin.Drain();
Check("cash.doubleKill", wallet.Account == 1200);
wallet.Account = 0;
Kill(300);
Round();
plugin.Drain();
Check("cash.lastKill", wallet.Account == 2600);
plugin.Run("css_cash t 2 0");
wallet.Account = 0;
Kill(300);
Round();
plugin.Drain();
Check("cash.killOnly", wallet.Account == 1600);
plugin.Run("css_cash all 2 1");
wallet.Account = 0;
Round();
plugin.Run("css_cash off");
plugin.Drain();
Check("cash.disabled", wallet.Account == 1000);
plugin.Run("css_cash t 2 1");
wallet.Account = 0;
Kill(300);
plugin.Run("css_cash t 3 1");
plugin.Drain();
Check("cash.change", wallet.Account == 300);
wallet.Account = 0;
Round();
plugin.Emit(new EventRoundStart());
wallet.Account = 800;
plugin.Drain();
Check("cash.restart", wallet.Account == 800);
wallet.Account = 0;
Round();
a.Id = 101;
plugin.Drain();
Check("cash.reconnect", wallet.Account == 1000);
wallet.Account = 0;
Kill(300);
a.InGameMoneyServices = null;
plugin.Drain();
a.InGameMoneyServices = wallet;
Kill(300);
plugin.Drain();
Check("cash.retry", wallet.Account == 1200);
wallet.Account = 15900;
Kill(50);
plugin.Drain();
Check("cash.cap", wallet.Account == 16000);

plugin.Run("css_cash all 100000000 1");
wallet.Account = 0;
Kill(300);
plugin.Drain();
Check("cash.large", wallet.Account == 16000);

plugin.Run("css_cash all 2 1");
wallet.Account = 0;
Kill(300);
money.OnConfigParsed(new());
money.OnConfigParsed(config);
plugin.Drain();
Check("cash.modeRestore", wallet.Account == 300);
wallet.Account = 0;
Kill(300);
Round();
Kill(300);
plugin.Drain();
Check("cash.postRoundKill", wallet.Account == 3200);
wallet.Account = 0;
Kill(300);
plugin.EndMap();
plugin.Drain();
Check("cash.mapEnd", wallet.Account == 300);
wallet.Account = 0;
Kill(300);
money.OnUnload();
plugin.Drain();
Check("cash.unload", wallet.Account == 300);

Server.Values["mp_t_default_primary"] = "weapon_aug";
plugin.Run("css_loadout weapon all primary weapon_ak47", a);
plugin.Run("css_loadout weapon all primary weapon_ak47;");
Check("loadout.reject", plugin.ManagedCvars.Count == 0);
plugin.Run("loadout weapon all primary weapon_ak47");
plugin.Run("css_loadout weapon t primary weapon_awp");
Check("loadout.teams", Server.Values["mp_t_default_primary"] == "weapon_awp" &&
    Server.Values["mp_ct_default_primary"] == "weapon_ak47");
plugin.Run("css_loadout healthshot ct regen");
Check("loadout.shotRoute", plugin.ClassicPresets.Last == "ctRegen");
Server.Fail = "mp_ct_default_primary";
bool threw = false;
try { plugin.Run("css_loadout reset"); }
catch (InvalidOperationException) { threw = true; }
Check("loadout.noException", !threw);
Check("loadout.feedback", CaorenCup.Contracts.CaorenCupChat.Last.Contains("/loadout reset"));
Check("loadout.partial", plugin.ManagedCvars.Count == 1 && loadout.GetPublicConfigInfo() != null);
Server.Fail = null;
plugin.Run("css_loadout reset");
Check("loadout.retry", plugin.ManagedCvars.Count == 0 && plugin.ClassicPresets.Last == null &&
    Server.Values["mp_t_default_primary"] == "weapon_aug" && Server.Values["mp_ct_default_primary"] == "1");
plugin.Run("css_loadout armor all 2");
loadout.OnUnload();
Check("loadout.unload", Server.Values["mp_free_armor"] == "0");
Check("loadout.help", loadout.GetFeatureDescription().Contains("armor <all/0>"));
