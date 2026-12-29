global using CaorenCup;
global using CaorenCup.Features;
global using CounterStrikeSharp.API;
global using CounterStrikeSharp.API.Core;
global using CounterStrikeSharp.API.Modules.Commands;
global using CounterStrikeSharp.API.Modules.Utils;

namespace CounterStrikeSharp.API.Core
{
    public static class Listeners { public delegate void OnMapEnd(); }
    enum HookMode { Pre, Post }
    enum HookResult { Continue }
    class GameEventInfo;
    class EventRoundStart;
    record EventRoundEnd(int Winner);
    record EventPlayerDeath(CCSPlayerController Attacker, CCSPlayerController Userid);
    record EventWeaponFire(CCSPlayerController Userid, string Weapon);
    record EventGrenadeThrown(CCSPlayerController Userid, string Weapon);
    record EventItemPurchase(CCSPlayerController Userid, string Weapon);
    class CCSPlayerController(uint id)
    {
        public uint Id = id;
        public (uint Raw, bool Valid) EntityHandle => (Id, IsValid);
        public ulong SteamID => Id;
        public bool IsValid = true, PawnIsAlive = true, IsBot = false, Personal = false;
        public byte TeamNum = 2;
        public CsTeam Team => (CsTeam)TeamNum;
        public Pawn PlayerPawn = new(id + 10);
        public Wallet? InGameMoneyServices = new();
        public List<string> Grenades = [];
    }
    class Wallet { public int Account; }
    class Pawn(uint id)
    {
        public uint Raw => id;
        public (uint Raw, bool Valid) EntityHandle => (id, true);
        public Pawn Value => this;
        public Pawn WeaponServices => this;
        public Pawn ActiveWeapon => this;
        public bool IsValid => true;
        public int ArmorValue = 100, Clip = 0;
    }
}
namespace CounterStrikeSharp.API
{
    static class Utilities
    {
        public static List<CCSPlayerController> Players = [];
        public static List<CCSPlayerController> GetPlayers() => Players;
        public static void SetStateChanged(object entity, string name, string field) { }
    }
    static class Server
    {
        public static Dictionary<string, string> Values = [];
        public static string? Fail;
        public static void ExecuteCommand(string command)
        {
            var parts = command.Split(' ', 2);
            if (parts[0] == Fail) throw new InvalidOperationException(command);
            Values[parts[0]] = parts[1];
        }
    }
    static class NativeAPI
    {
        public static int GetConvarAccessIndexByName(string name) => Server.Values.Keys.ToList().IndexOf(name) + 1;
    }
}
namespace CounterStrikeSharp.API.Modules.Cvars
{
    public class ConVarBase(int index) { public string ValueAsString => Server.Values.Values.ElementAt(index - 1); }
    class ConVar<T> { public static ConVar<T>? Find(string name) => null; public T Value => default!; }
}
namespace CounterStrikeSharp.API.Modules.Events { }
namespace CounterStrikeSharp.API.Modules.Utils
{
    enum CsTeam { Terrorist = 2, CounterTerrorist }
    static class ChatColors { public const string Red = "", Green = "", Default = ""; }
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
        public static bool PlayerHasPermissions(CCSPlayerController player, string permission) => false;
    }
}
namespace CaorenCup.Contracts
{
    static class CaorenCupPlayerEffectsAccess
    {
        public static object? Get(CCSPlayerController player) => player.Personal ? player : null;
    }
    static class CaorenCupGrenadeSupply
    {
        public static bool TryGive(CCSPlayerController player, string weapon)
        {
            player.Grenades.Add(weapon);
            return true;
        }
    }
    static class CaorenCupWeaponAmmo { public static void AddClip(Pawn weapon, int amount) => weapon.Clip += amount; }
    static class CaorenCupCommandHelp
    {
        public static void Reply(CCSPlayerController? player, string help) { }
        public static void ReplyLine(CCSPlayerController? player, string text) { }
    }
    static class CaorenCupChat
    {
        public static string Last = "";
        public static void Reply(CCSPlayerController? player, string text) => PrintToConsole(text);
        public static void PrintToConsole(string text) => Last = text;
    }
}
namespace CaorenCup
{
    public interface ICaorenFeature;
    public class CaorenCupConfig
    {
        internal MoneySettings Money = new();
        internal AmmoSettings Ammo = new();
    }
    class MoneySettings
    {
        public bool Enabled, EnableRoundBonus;
        public string Target = "all";
        public float Multiplier = 1;
    }
    class AmmoSettings
    {
        public bool Enabled;
        public string Target = "all";
        public float BulletChance, GrenadeChance;
    }
    static class CaorenCupUtils
    {
        public static bool TryParseOptionalFloat(string arg, float fallback, out float result) => TryParseFiniteFloat(arg, out result);
        public static bool TryParseFiniteFloat(string arg, out float result) => float.TryParse(arg, out result) && float.IsFinite(result);
        public static bool TryParseOptionalInt(string arg, int fallback, out int result) => int.TryParse(arg, out result);
        public static string FormatChangeMessage(string type, string name, string message) => message;
        public static void PrintToChat(CCSPlayerController player, string text) { }
        public static void PrintToChatAll(string text) { }
    }
    public class CaorenCupPlugin
    {
        internal ManagedCvarScope ManagedCvars = new();
        internal Shots ClassicPresets = new();
        readonly Dictionary<string, Action<CCSPlayerController?, CommandInfo>> commands = [];
        readonly Dictionary<(Type, HookMode), Delegate> handlers = [];
        readonly List<(float Delay, Action Run)> timers = [];
        internal void AddCommand(string command, string help, Action<CCSPlayerController?, CommandInfo> callback)
            => commands[command] = callback;
        internal void Run(string line, CCSPlayerController? player = null)
        {
            var args = line.Split(' ');
            commands[args[0]](player, new(args));
        }
        internal void RegisterEventHandler<T>(Func<T, GameEventInfo, HookResult> callback, HookMode mode = HookMode.Post)
        {
            var key = (typeof(T), mode);
            handlers[key] = Delegate.Combine(handlers.GetValueOrDefault(key), callback);
        }
        internal void Emit<T>(T evt, HookMode mode = HookMode.Post)
        {
            if (handlers.TryGetValue((typeof(T), mode), out var handler))
                ((Func<T, GameEventInfo, HookResult>)handler)(evt, new());
        }
        internal void TakeOverTemporary(string name) { }
        internal void SaveConfig() { }
        internal void RegisterListener<T>(T action) where T : Delegate
        {
            var key = (typeof(T), HookMode.Post);
            handlers[key] = Delegate.Combine(handlers.GetValueOrDefault(key), action);
        }

        internal void EndMap()
        {
            if (handlers.TryGetValue((typeof(Listeners.OnMapEnd), HookMode.Post), out var callback))
                ((Listeners.OnMapEnd)callback)();
        }

        internal void AddTimer(float delay, Action callback) => timers.Add((delay, callback));
        internal void Drain()
        {
            var pending = timers.OrderBy(timer => timer.Delay).ToArray();
            timers.Clear();
            foreach (var timer in pending) timer.Run();
        }
    }
}
namespace CaorenCup.Features
{
    public partial class ArmorFeature
    {
        readonly Dictionary<uint, (int, int)>? _leasedArmor = null;
    }
    public partial class MoneyFeature
    {
        readonly object? _bonus = null;
        void TrackBonus(CCSPlayerController player, int current, int delta) => throw new NotSupportedException();
    }
    enum ClassicShotKind { Heal, Regen, Immune, Resist }
    static class ClassicTarget
    {
        public static bool TryGroup(string target, out string group)
        {
            group = target;
            return target is "all" or "ct" or "t";
        }
    }
    class Shots
    {
        public string? Last;
        public void ClearShots() => Last = null;
        public void GiveShots(CCSPlayerController? player, ClassicShotKind kind, string group, string target) => Last = target + kind;
        public void GiveShots(CCSPlayerController? player, CommandInfo info) => Last = info.GetArg(1);
    }
}
