global using CounterStrikeSharp.API;
global using CounterStrikeSharp.API.Core;
global using CounterStrikeSharp.API.Modules.Utils;
global using CounterStrikeSharp.API.Modules.Commands;
global using CaotaiCup;
global using CaotaiCup.Features;
using CounterStrikeSharp.API.Modules.Timers;
using CaotaiCup.Contracts;
using GameTimer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace CounterStrikeSharp.API
{
    public static class Server { public static float CurrentTime; }
    public static class Utilities
    {
        public static List<CCSPlayerController> Players = [];
        public static IEnumerable<CCSPlayerController> GetPlayers() => Players;
        public static IEnumerable<T> FindAllEntitiesByDesignerName<T>(string name) => [];
        public static void SetStateChanged(object pawn, string type, string field) { }
    }
}

namespace CounterStrikeSharp.API.Modules.Utils
{
    public enum CsTeam : byte { Terrorist = 2, CounterTerrorist = 3 }
    public static class ChatColors { public const string Red="", Green="", Blue="", Default=""; }
    public class Vector(float x, float y, float z)
    {
        public float X = x, Y = y, Z = z;
        public static Vector operator -(Vector a, Vector b) => new(a.X-b.X, a.Y-b.Y, a.Z-b.Z);
        public float Length() => MathF.Sqrt(X*X + Y*Y + Z*Z);
    }
    public class QAngle(float x, float y, float z) : Vector(x,y,z);
    public class CHandle<T>(uint raw) where T : CEntityInstance
    {
        public uint Raw => raw;
        public T? Value => CEntityInstance.Registry.GetValueOrDefault(raw) as T;
    }
}

namespace CounterStrikeSharp.API.Core
{
    public enum PlayerConnectedState { Connected, Disconnected }
    public enum HookMode { Pre, Post }
    public enum HookResult { Continue }
    public class GameEventInfo;
    public class EventRoundStart;
    public class EventRoundEnd;
    public record EventPlayerDeath(CCSPlayerController Userid);
    public record EventPlayerSpawn(CCSPlayerController Userid);
    public record EventPlayerHurt(CCSPlayerController Userid);
    public static class Listeners
    {
        public delegate void OnMapEnd();
        public delegate HookResult OnPlayerTakeDamagePre(CCSPlayerPawn pawn, CTakeDamageInfo hit);
        public delegate HookResult OnEntityTakeDamagePre(CEntityInstance pawn, CTakeDamageInfo hit);
    }

    public class CEntityInstance
    {
        static uint serial;
        public static readonly Dictionary<uint,CEntityInstance> Registry = [];
        public uint Handle = ++serial;
        public CHandle<CEntityInstance> EntityHandle => new(Handle);
        public bool IsValid = true;
        public string DesignerName = "player";
        public CEntityInstance() => Registry[Handle] = this;
        public virtual T As<T>() => (T)(object)this;
    }
    // CSS may return a base wrapper, not the derived managed controller.
    public class ControllerView(CCSPlayerController owner) : CEntityInstance
    {
        public override T As<T>() => (T)(object)owner;
    }
    public class CBaseEntity : CEntityInstance
    {
        public Vector? AbsOrigin = new(0,0,0);
        public QAngle? AbsRotation = new(0,0,0);
    }
    public class CCSPlayerPawn : CBaseEntity
    {
        public int Health = 100, MaxHealth = 100, ArmorValue;
        public float VelocityModifier = 1;
        public CHandle<CEntityInstance> Controller = new(0), OriginalController = new(0);
        public void Teleport(Vector pos, QAngle angle, Vector velocity) => AbsOrigin = pos;
    }
    public class CCSPlayerController(uint index) : CEntityInstance
    {
        public uint Index => index;
        public byte TeamNum = 2;
        public CsTeam Team => (CsTeam)TeamNum;
        public bool PawnIsAlive, IsHLTV;
        public PlayerConnectedState Connected;
        public CHandle<CCSPlayerPawn> PlayerPawn = new(0);
        public CCSPlayerPawn Body => PlayerPawn.Value!;
        public int Spawns, Items;
        public Action? SpawnEvent;
        public void Respawn()
        {
            Spawns++;
            PawnIsAlive = true;
            var pawn = new CCSPlayerPawn { Controller = EntityHandle };
            PlayerPawn = new(pawn.Handle);
            SpawnEvent?.Invoke();
        }
        public void RemoveWeapons() => Items = 0;
        public void GiveNamedItem(string name) => Items++;
        public void CommitSuicide(bool a, bool b) => PawnIsAlive = false;
    }
    public class CTakeDamageInfo(float damage, CCSPlayerPawn source)
    {
        public float Damage = damage;
        public CHandle<CEntityInstance> Attacker = source.EntityHandle, Ability = new(0);
    }
}

namespace CounterStrikeSharp.API.Modules.Commands
{
    public class CommandInfo(string[] args)
    {
        public int ArgCount => args.Length;
        public string GetArg(int i) => args[i];
    }
}
namespace CounterStrikeSharp.API.Modules.Admin
{
    public static class AdminManager
    {
        public static bool PlayerHasPermissions(CCSPlayerController player, string permission) => false;
    }
}
namespace CounterStrikeSharp.API.Modules.Timers
{
    [Flags] public enum TimerFlags { REPEAT = 1, STOP_ON_MAPCHANGE = 2 }
    public class Timer(float delay, Action run, TimerFlags flags)
    {
        public float Due = Server.CurrentTime + delay;
        public bool Dead;
        public void Kill() => Dead = true;
        public void MapEnd()
        {
            if (flags.HasFlag(TimerFlags.STOP_ON_MAPCHANGE)) Kill();
        }
        public void Fire()
        {
            if (flags.HasFlag(TimerFlags.REPEAT)) Due += delay;
            else Kill();
            run();
        }
    }
}

namespace CaotaiCup.Contracts
{
    public class VisualEffect;
    public static class CaotaiCupCommandHelp { public static void Reply(object? player, string name) { } }
    public static class CaotaiCupChat
    {
        public static List<string> Messages { get; } = [];
        public static void Reply(CCSPlayerController? player, string text) => Messages.Add(text);
        public static void PrintToConsole(string message) => Messages.Add(message);
    }
    public static class CaotaiCupPlayerMovement
    {
        public static void SetMultiplier(CCSPlayerPawn pawn, float speed) => pawn.VelocityModifier = speed;
    }
    public class WarmupPlan
    {
        public WarmupPlan(Type[] types, Type feature) { }
        public WarmupPlan LimitTo(Type t, params string[] names) => this;
        public void PrepareImmediately() { }
    }
}

namespace CaotaiCup
{
    public interface ICaorenFeature;
    public class TemporaryVisuals
    {
        public VisualEffect Start(string key, object player, string kind, float end, float speed=0, bool world=false) => new();
        public void End(VisualEffect? effect, bool world=false) { }
    }
    public static class ModifierVisualEffects
    {
        public const int Explosion=1, ArmorSpark=2;
        public static void Flash(int effect, Vector pos) { }
    }
    public class FriendlyFireSettings
    {
        public bool Enabled, AllowKill;
        public float Multiplier;
        public string Target = "all";
    }
    public class LifeSettings
    {
        public bool Enabled;
        public int Mode;
        public string Target = "all";
        public float Arg1, Arg2, Arg3, Arg4;
    }
    public class CaotaiCupConfig
    {
        public LifeSettings OneHp = new();
        public FriendlyFireSettings FriendlyFire = new();
    }
    public static class CaotaiCupUtils
    {
        public static void PrintToChat(object player, string message) { }
        public static void PrintToChatAll(string message) { }
        public static string FormatChangeMessage(params string[] parts) => string.Join(" ", parts);
        public static bool TryParseOptionalInt(string text, int fallback, out int n)
        {
            n = fallback;
            return text == "-" || int.TryParse(text, out n);
        }
        public static bool TryParseOptionalFloat(string text, float fallback, out float n)
        {
            n = fallback;
            return text == "-" ? float.IsFinite(n) : TryParseFiniteFloat(text, out n);
        }
        public static bool TryParseFiniteFloat(string text, out float n) => float.TryParse(text,out n) && float.IsFinite(n);
        public static int GetHpCapMax(object plugin, int hp) => hp;
        public static bool IsHpCapEnabled(object plugin) => false;
        public static float ClampModuleDamageByHpCap(object plugin, object pawn, float damage) => damage;
        public static int ClampModuleSetHealth(object plugin, int hp) => hp;
        public static void ApplyModuleHealth(object plugin, CCSPlayerPawn pawn, int hp) => pawn.Health = hp;
        public static void ApplyModuleSetHealth(object plugin, CCSPlayerPawn pawn, int hp) => pawn.Health = hp;
    }
    public class CaotaiCupPlugin
    {
        public TemporaryVisuals? Visuals;
        public FriendlyFireSettings? RoundMedic;
        readonly Dictionary<Type,Delegate> hooks = [];
        readonly Dictionary<string,Action<CCSPlayerController?,CommandInfo>> commands = [];
        readonly List<GameTimer> timers = [];
        public int LiveTimers => timers.Count(t => !t.Dead);
        private void AddHook(Type key, Delegate action)
        {
            hooks[key] = Delegate.Combine(hooks.GetValueOrDefault(key), action)!;
        }

        public void RegisterListener<T>(T action) where T : Delegate => AddHook(typeof(T), action);
        public T Listener<T>() where T : Delegate => (T)hooks[typeof(T)];
        public void RegisterEventHandler<T>(Func<T,GameEventInfo,HookResult> action, HookMode mode=HookMode.Post)
            => AddHook(typeof(T), action);
        public void Emit<T>(T evt)
        {
            if (hooks.TryGetValue(typeof(T), out var action))
                ((Func<T,GameEventInfo,HookResult>)action)(evt,new());
        }
        public void MapEnd()
        {
            if (hooks.TryGetValue(typeof(Listeners.OnMapEnd), out var action))
                ((Listeners.OnMapEnd)action)();
            foreach (var timer in timers) timer.MapEnd();
        }
        public void AddCommand(string name, string help, Action<CCSPlayerController?,CommandInfo> action) => commands[name] = action;
        public void Command(string text)
        {
            var args = text.Split(' ');
            commands[args[0]](null,new(args));
        }
        public void SaveConfig() { }
        public void TakeOverTemporary(string key) { }
        public void MeasurePerformance(string key, Action run) => run();
        public HookResult MeasurePerformance(string key, Func<HookResult> run) => run();
        public GameTimer AddTimer(float delay, Action run, TimerFlags flags=0)
        {
            var timer = new GameTimer(delay,run,flags);
            timers.Add(timer);
            return timer;
        }
        public void Advance(float seconds)
        {
            var end = Server.CurrentTime + seconds;
            while (timers.Where(t => !t.Dead && t.Due <= end).MinBy(t => t.Due) is { } next)
            {
                Server.CurrentTime = next.Due;
                next.Fire();
            }
            Server.CurrentTime = end;
        }
    }
}
namespace CaotaiCup.Features
{
    public partial class OneHpFeature
    {
        private int _lifeEpoch = 0;
        private object? _temporaryKit = null;
        private void GiveTemporaryKit(object player, object pawn) => throw new NotSupportedException();
    }
}
