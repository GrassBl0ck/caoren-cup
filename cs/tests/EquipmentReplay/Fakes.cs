global using CounterStrikeSharp.API;
global using CounterStrikeSharp.API.Core;
global using CounterStrikeSharp.API.Modules.Commands;
global using CounterStrikeSharp.API.Modules.Utils;
global using CaotaiCup.Features;

namespace CounterStrikeSharp.API
{
    static class Server { public static int TickCount; }
    static class Utilities
    {
        public static List<CCSPlayerController> Players = [];
        public static List<CCSPlayerController> GetPlayers() => Players;
        public static void SetStateChanged(CEntityInstance entity, string name, string field) { }
    }
}
namespace CounterStrikeSharp.API.Core
{
    public class CEntityInstance(uint id)
    {
        public static Dictionary<uint, CEntityInstance> Entities = [];
        public (uint Raw, bool Valid) EntityHandle => (id, IsValid);
        public nint Handle => (nint)id * 100;
        public bool IsValid = true;
        public string DesignerName = "weapon_ak47";
        public T As<T>() => (T)(object)this;
    }
    class CHandle<T>(uint id) where T : CEntityInstance
    {
        public T? Value => CEntityInstance.Entities.GetValueOrDefault(id) as T;
    }
    class Ref<T> { public T? Value; }
    class CBasePlayerWeapon(uint id) : CEntityInstance(id)
    {
        public int NextPrimaryAttackTick, NextSecondaryAttackTick;
    }
    class CCSWeaponBase(uint id) : CBasePlayerWeapon(id)
    {
        public Ref<CEntityInstance> OwnerEntity = new();
        public Data VData => throw new NotSupportedException();
        public class Data
        {
            public nint Handle => 1;
            public Data InaccuracyCrouch => this;
            public Data InaccuracyStand => this;
            public float[] Values => [];
        }
    }
    class CCSPlayerController(uint id) : CEntityInstance(id)
    {
        public int Slot = (int)id;
        public bool IsHLTV = false, IsBot = false, PawnIsAlive = true, Admin = false;
        public byte TeamNum = 2;
        public PlayerConnectedState Connected = PlayerConnectedState.Connected;
        public Ref<CCSPlayerPawn> PlayerPawn = new() { Value = new(id + 10) };
        public CaotaiCup.Contracts.Effect? Effect = null;
    }
    class CCSPlayerPawn(uint id) : CEntityInstance(id)
    {
        public Ref<CEntityInstance> Controller = new();
        public uint Flags => 0;
        public bool IsScoped => false;
        public CCSPlayerPawn WeaponServices => this;
        public Ref<CBasePlayerWeapon> ActiveWeapon = new();
        public CCSPlayerPawn AimPunchServices => this;
        public QAngle PredictableBaseAngle = new(0,0,0);
        public QAngle PredictableBaseAngleVel = new(0,0,0);
        public QAngle UnpredictableBaseAngle = new(0,0,0);
    }
    enum PlayerConnectedState { Connected, Disconnected }
    enum PlayerFlags { FL_DUCKING = 2 }
    enum HookMode { Post }
    enum HookResult { Continue, Handled }
    class GameEventInfo;
    class EventWeaponFire(CCSPlayerController player) { public CCSPlayerController Userid => player; }
    class EventPlayerSpawn(CCSPlayerController player) : EventWeaponFire(player);
    class EventPlayerDisconnect(CCSPlayerController player) : EventWeaponFire(player);
    class EventRoundStart;
    static class Listeners
    {
        public delegate void OnTick();
        public delegate void OnMapEnd();
    }
}
namespace CounterStrikeSharp.API.Modules.Utils
{
    enum CsTeam { Terrorist = 2, CounterTerrorist }
    class QAngle(float x, float y, float z) { public float X = x, Y = y, Z = z; }
    static class ChatColors { public const string Red="", Green="", LightRed="", Yellow="", Default=""; }
}
namespace CounterStrikeSharp.API.Modules.Commands
{
    class CommandInfo(string[] args)
    {
        public int ArgCount => args.Length;
        public string GetArg(int i) => args[i];
    }
}
namespace CounterStrikeSharp.API.Modules.Admin
{
    static class AdminManager
    {
        public static bool PlayerHasPermissions(CCSPlayerController player, string permission) => player.Admin;
    }
}
namespace CounterStrikeSharp.API.Modules.Memory
{
    static class Schema
    {
        public static int GetSchemaOffset(string type, string field) => field switch
        {
            "m_fAccuracyPenalty" => 4,
            "m_flRecoilIndex" => 8,
            "m_iRecoilIndex" => 12,
            _ => throw new NotSupportedException()
        };
    }
}
namespace CounterStrikeSharp.API.Modules.Memory.DynamicFunctions
{
    class DynamicHook
    {
        public T GetParam<T>(int i) => throw new NotSupportedException();
        public void SetReturn(float value) => throw new NotSupportedException();
    }
    class MemoryFunctionWithReturn<A,B,C,R>(string signature)
    {
        public void Hook(Func<DynamicHook, HookResult> callback, HookMode mode) => throw new NotSupportedException(signature);
        public void Unhook(Func<DynamicHook, HookResult> callback, HookMode mode) { }
    }
}
namespace CaotaiCup.Contracts
{
    record Effect(float SwitchSpeedPercent = 100, float FireSpeedPercent = 100, float RecoilMultiplier = 1,
        string Identity = "test", int Round = 1, bool NoSpread = false, float MovePenaltyMultiplier = 1,
        float AirPenaltyMultiplier = 1, float SniperPenaltyMultiplier = 1);
    static class CaotaiCupPlayerEffectsAccess { public static Effect? Get(CCSPlayerController player) => player.Effect; }
    static class CaotaiCupCommandHelp { public static void Reply(CCSPlayerController? player, string help) { } }
    static class CaotaiCupChat { public static void PrintToConsole(string message) { } }
    static class CaotaiCupDamageSources { public static bool IsGun(string name) => false; }
    static class CaotaiCupNativeEngine
    {
        public static bool Available => false;
        public static bool OnOwnerThread => false;
        public static bool InaccuracyQueryInProgress => false;
        public static string InaccuracySignature => throw new NotSupportedException();
        public static (float Total, float Air, float Movement) WeaponInaccuracy(CCSWeaponBase weapon, float scale)
            => throw new NotSupportedException();
    }
}
namespace CaotaiCup.Features
{
    // Shadow Marshal in the linked production source. Handles are just keys, never pointers.
    static class Marshal
    {
        public static Dictionary<nint, object> Fields = [];
        public static nint FailWrite;
        public static T PtrToStructure<T>(nint key) => (T)Fields[key];
        public static void StructureToPtr<T>(T value, nint key, bool destroy) where T : notnull
        {
            if (FailWrite == key) throw new InvalidOperationException();
            Fields[key] = value;
        }
        public static int ReadInt32(nint key) => PtrToStructure<int>(key);
        public static void WriteInt32(nint key, int value) => StructureToPtr(value, key, false);
    }
    public interface ICaorenFeature;
    public class CaotaiCupConfig;
    static class CaotaiCupUtils
    {
        public static bool TryParseOptionalFloat(string arg, float fallback, out float result)
            => float.TryParse(arg, System.Globalization.CultureInfo.InvariantCulture, out result);
        public static void PrintToChat(CCSPlayerController player, string text) { }
        public static void PrintToChatAll(string text) => CaotaiCupPlugin.LastAnnouncement = text;
    }
    public class CaotaiCupPlugin
    {
        internal static string LastAnnouncement = "";
        internal static bool MayHavePersonalEffects => Utilities.Players.Any(p => p.Effect != null);
        readonly Dictionary<string, Action<CCSPlayerController?, CommandInfo>> commands = [];
        readonly Dictionary<Type, Delegate> handlers = [];
        readonly List<Action> timers = [];
        Listeners.OnTick? tick;
        internal void AddCommand(string command, string help, Action<CCSPlayerController?, CommandInfo> callback)
            => commands[command] = callback;
        internal void Run(string line, CCSPlayerController? player = null)
        {
            var args = line.Split(' ');
            commands[args[0]](player, new(args));
        }
        Listeners.OnMapEnd? mapEnd;
        internal void EndMap() => mapEnd?.Invoke();
        internal void RegisterListener<T>(T listener) where T : Delegate
        {
            if (listener is Listeners.OnMapEnd end) mapEnd += end;
            else tick += (Listeners.OnTick)(Delegate)listener;
        }
        internal void RemoveListener<T>(T listener) where T : Delegate
        {
            if (listener is Listeners.OnMapEnd end) mapEnd -= end;
            else tick -= (Listeners.OnTick)(Delegate)listener;
        }
        internal void RegisterEventHandler<T>(Func<T, GameEventInfo, HookResult> callback, HookMode mode = HookMode.Post)
            => handlers[typeof(T)] = Delegate.Combine(handlers.GetValueOrDefault(typeof(T)), callback);
        internal void DeregisterEventHandler<T>(Func<T, GameEventInfo, HookResult> callback, HookMode mode)
            => handlers.Remove(typeof(T));
        internal void Emit<T>(T evt)
        {
            if (handlers.TryGetValue(typeof(T), out var handler))
                ((Func<T, GameEventInfo, HookResult>)handler)(evt, new());
        }
        internal void MeasurePerformance(string name, Action action) => action();
        internal void TakeOverTemporary(string name) { }
        internal void AddTimer(float delay, Action callback)
        {
            if (delay != 0.01f) throw new NotSupportedException();
            timers.Add(callback);
        }
        internal void Tick() => tick?.Invoke();
        internal void Advance()
        {
            Server.TickCount++;
            var due = timers.ToArray();
            timers.Clear();
            foreach (var callback in due) callback();
            Tick();
        }
    }
}
