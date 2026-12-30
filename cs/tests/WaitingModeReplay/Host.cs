// Isolated managed replay: model only the engine surface consumed by the two waiting providers.
global using CounterStrikeSharp.API;
global using CounterStrikeSharp.API.Core;
global using CounterStrikeSharp.API.Modules.Utils;
global using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
global using CaotaiCup.Contracts;

namespace CaotaiCup.Contracts
{
    public record EntertainmentSnapshot;
    public record WarmupPlan(Action[] Actions, params Type[] Types)
    {
        public void PrepareImmediately() => Array.ForEach(Actions, action => action());
    }
    public static class CaotaiCupChat
    {
        public static void PrintToChat(CCSPlayerController player, string message) => player.Messages.Add(message);
    }
}

namespace Microsoft.Extensions.Logging
{
    public class ReplayLogger
    {
        public void LogWarning(Exception error, string message) => throw new Exception(message, error);
    }
}
namespace CounterStrikeSharp.API.Modules.Cvars
{
    public class ConVarBase(int index)
    {
        public string ValueAsString => index == 1 ? "5" : throw new ArgumentOutOfRangeException(nameof(index));
    }
    public enum ConVarType { Int32 }
    public class ConVar<T>
    {
        public static ConVar<T>? Ammo = new();
        public static ConVar<T>? Find(string name) => name == "sv_infinite_ammo" ? Ammo : null;
        public ConVarType Type => ConVarType.Int32;
        public T Value = default!;
    }
}
namespace CounterStrikeSharp.API.Modules.Timers { public enum TimerFlags { REPEAT } }
namespace CounterStrikeSharp.API.Modules.Memory.DynamicFunctions
{
    public class DynamicHook(AcquireMethod method, ushort item, AcquireResult result)
    {
        public T GetParam<T>(int index) => (T)(index == 2 ? (object)method : new CEconItemView(item));
        public T GetReturn<T>() => (T)(object)result;
        public void SetReturn(AcquireResult value) => result = value;
    }
}
namespace CounterStrikeSharp.API.Modules.Memory
{
    public static class VirtualFunctions
    {
        public static readonly HookPoint CCSPlayer_ItemServices_CanAcquireFunc = new();
        public static WeaponData? GetCSWeaponDataFromKey(int key, string id) =>
            id == "7" ? new(gear_slot_t.GEAR_SLOT_RIFLE) : new(gear_slot_t.GEAR_SLOT_KNIFE);
        public class HookPoint
        {
            public Func<DynamicHook, HookResult>? Callback;
            public void Hook(Func<DynamicHook, HookResult> callback, HookMode mode) => Callback += callback;
            public void Unhook(Func<DynamicHook, HookResult> callback, HookMode mode) => Callback -= callback;
        }
    }
}
namespace CounterStrikeSharp.API.Modules.Utils
{
    public enum CsTeam { Terrorist, CounterTerrorist, Spectator }
    public record Vector(float X, float Y, float Z);
    public record QAngle(float Pitch, float Yaw, float Roll);
    public enum Masks { PlayerSolid, Shot }
    public static class Contents
    {
        public const Masks BlockLos = (Masks)2, Player = (Masks)4, Npc = (Masks)8, Hitbox = (Masks)16, Window = (Masks)32;
    }
    public class TraceOptions { public Masks InteractsWith, InteractsExclude; }
    public record TraceResult(float Fraction, Vector EndPos)
    {
        public bool IsAllSolid => false;
        public Vector Normal => new(0, 0, 1);
        public Entity? HitEntity() => null;
    }
    public static class Trace
    {
        public static TraceResult TraceEndShape(Vector start, Vector end, CCSPlayerPawn? pawn, TraceOptions options)
            => new(.5f, new(start.X, start.Y, 0));
        public static TraceResult TraceHullShape(Vector start, Vector end, Vector min, Vector max,
            CCSPlayerPawn? pawn, TraceOptions options) => new(1, end);
    }
}
namespace CounterStrikeSharp.API
{
    public static class Server
    {
        public static List<string> Commands = [];
        public static Queue<Action> Frames = new(), Worlds = new();
        public static void NextFrame(Action action) => Frames.Enqueue(action);
        public static void NextWorldUpdate(Action action) => Worlds.Enqueue(action);
        public static void ExecuteCommand(string command) => Commands.Add(command);
        public static void Drain(Queue<Action> queue)
        {
            while (queue.TryDequeue(out var action)) action();
        }
    }
    public static class Utilities
    {
        public static List<CCSPlayerController> Players = [];
        public static List<string> Updates = [];
        public static CCSGameRulesProxy Proxy = new();
        public static List<CCSPlayerController> GetPlayers() => Players;
        public static IEnumerable<T> FindAllEntitiesByDesignerName<T>(string name)
            => name == "cs_gamerules" ? [(T)(object)Proxy] : [];
        public static void SetStateChanged(object entity, string type, string member) => Updates.Add(member);
    }
}
namespace CounterStrikeSharp.API.Core
{
    public enum HookMode { Post }
    public enum HookResult { Continue, Handled }
    public enum AcquireMethod { Buy, BuyWithCtrl, PickUp }
    public enum AcquireResult { Allowed, NotAllowedByProhibition, Denied }
    public enum gear_slot_t { GEAR_SLOT_RIFLE, GEAR_SLOT_PISTOL, GEAR_SLOT_KNIFE }
    public static class NativeAPI
    {
        public static int GetConvarAccessIndexByName(string name) => name == "mp_limitteams" ? 1 : 0;
    }
    public record CEconItemView(ushort ItemDefinitionIndex) { public int Handle => 1; }
    public record EventPlayerDeath(CCSPlayerController Userid, CCSPlayerController? Attacker);
    public record EventPlayerSpawn(CCSPlayerController Userid);
    public record EventItemPurchase(CCSPlayerController Userid, string Weapon);
    public record GameEventInfo;
    public static class Listeners
    {
        public delegate void OnMapStart(string map);
        public delegate void OnMapEnd();
    }
    public abstract class BasePlugin
    {
        public abstract string ModuleName { get; }
        public abstract string ModuleVersion { get; }
        public abstract string ModuleAuthor { get; }
        public abstract void Load(bool hotReload);
        public abstract void Unload(bool hotReload);
        protected Microsoft.Extensions.Logging.ReplayLogger Logger = new();
        private readonly Dictionary<Type, Delegate> callbacks = [];
        protected void RegisterListener<T>(T handler) where T : Delegate => callbacks.Add(typeof(T), handler);
        protected void RegisterEventHandler<T>(Func<T, GameEventInfo, HookResult> handler) => callbacks.Add(typeof(T), handler);
        public T Listener<T>() where T : Delegate => (T)callbacks[typeof(T)];
        public void Fire<T>(T ev) => ((Func<T, GameEventInfo, HookResult>)callbacks[typeof(T)])(ev, new());
        public Action Tick = () => { };
        protected void AddTimer(float delay, Action callback, Modules.Timers.TimerFlags flags) => Tick += callback;
    }
    public record CHandle<T>(uint Raw) where T : Entity
    {
        public T? Value => Entity.All.GetValueOrDefault(Raw) as T;
    }
    public class Entity
    {
        public static Dictionary<uint, Entity> All = [];
        public CHandle<Entity> EntityHandle;
        public bool IsValid = true;
        public string DesignerName = "";
        public Entity()
        {
            EntityHandle = new((uint)All.Count + 1);
            All.Add(EntityHandle.Raw, this);
        }
        public T As<T>() => (T)(object)this;
    }
    public record CCSNavArea(Vector Center)
    {
        public int Width => 100;
        public int Height => 100;
        public static int Reads;
        public static List<CCSNavArea> Areas = [];
        public static IEnumerable<CCSNavArea> GetAllNavAreas() { Reads++; return Areas; }
    }
    public class SpawnPoint : Entity { public bool Enabled = true; public Vector? AbsOrigin; }
    public class Rules { public bool WarmupPeriod; public int RoundTime = 90; }
    public class CCSGameRulesProxy : Entity { public Rules GameRules = new(); }
    public class CBasePlayerPawn : Entity { public uint HideHUD; }
    public class CCSPlayer_ItemServices : Entity { public bool HasHelmet; }
    public record WeaponData(gear_slot_t GearSlot) { public int Handle => 1; public int MaxClip1 => 30; }
    public class CBasePlayerWeapon : Entity { public WeaponData? VData; public int Clip1; }
    public class CCSWeaponBase : CBasePlayerWeapon { }
    public class Inventory
    {
        public List<CHandle<CCSWeaponBase>> MyWeapons = [];
        public CHandle<CCSWeaponBase> ActiveWeapon = new(0);
    }
    public class CCSPlayerPawn : CBasePlayerPawn
    {
        public int Health = 100, MaxHealth = 100, ArmorValue, Moves;
        public Vector AbsOrigin = new(0, 0, 0), ViewOffset = new(0, 0, 64);
        public Inventory WeaponServices = new();
        public CCSPlayer_ItemServices ItemServices = new();
        public void Teleport(Vector pos, QAngle angles, Vector velocity) { Moves++; AbsOrigin = pos; }
    }
    public class Money { public int Account; }
    public class CCSPlayerController(ulong id) : Entity
    {
        public ulong SteamID = id;
        public bool IsBot, IsHLTV, PawnIsAlive = true;
        public CsTeam Team = CsTeam.Terrorist;
        public List<string> Messages = [];
        public Money InGameMoneyServices = new();
        public CHandle<CCSPlayerPawn> PlayerPawn = new(new CCSPlayerPawn().EntityHandle.Raw);
        public CCSPlayerPawn Pawn => PlayerPawn.Value!;
        public int Strips;
        public void RemoveWeapons() { Strips++; Pawn.WeaponServices.MyWeapons.Clear(); }
        public void GiveNamedItem(string name)
        {
            var slot = name switch {
                "weapon_knife" => gear_slot_t.GEAR_SLOT_KNIFE,
                "weapon_glock" or "weapon_deagle" => gear_slot_t.GEAR_SLOT_PISTOL,
                _ => gear_slot_t.GEAR_SLOT_RIFLE
            };
            var weapon = new CCSWeaponBase { DesignerName = name, VData = new(slot) };
            var inventory = Pawn.WeaponServices;
            inventory.ActiveWeapon = new(weapon.EntityHandle.Raw);
            inventory.MyWeapons.Add(inventory.ActiveWeapon);
        }
    }
}
