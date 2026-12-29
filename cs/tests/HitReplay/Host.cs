global using CounterStrikeSharp.API;
global using CounterStrikeSharp.API.Core;
global using CounterStrikeSharp.API.Modules.Utils;
global using CounterStrikeSharp.API.Modules.Commands;
global using CaorenCup;
global using CaorenCup.Features;

// The linked feature handlers run with a manual clock. No native calls or persistence.
namespace CounterStrikeSharp.API
{
    public static class Server
    {
        public static float CurrentTime;
        public static readonly List<string> Commands = [];
        public static void ExecuteCommand(string text) => Commands.Add(text);
    }
    public static class Utilities
    {
        public static List<CCSPlayerController> GetPlayers() => Players;
        public static CCSPlayerController? GetPlayerFromUserid(int id) => Players.Find(player => player.Index == id);
        public static readonly List<CCSPlayerController> Players = [];
        public static readonly Dictionary<uint, CSmokeGrenadeProjectile> Smokes = [];
        public static T? GetEntityFromIndex<T>(int index) where T : class => Smokes.GetValueOrDefault((uint)index) as T;
        public static IEnumerable<T> FindAllEntitiesByDesignerName<T>(string name) => Smokes.Values.Cast<T>();
    }
}
namespace CounterStrikeSharp.API.Modules.Events { }
namespace CounterStrikeSharp.API.Modules.Timers
{
    public enum TimerFlags { None, REPEAT, STOP_ON_MAPCHANGE }
    public sealed class Timer(float seconds, Action callback, TimerFlags flags)
    {
        public float Seconds => seconds;
        public bool Active { get; private set; } = true;
        public void Kill() => Active = false;

        // An engine callback that was already queued may arrive after Kill.
        public void Dispatch(bool alreadyQueued = false)
        {
            if (!Active && !alreadyQueued) return;
            if (flags != TimerFlags.REPEAT) Active = false;
            callback();
        }
    }
}
namespace CounterStrikeSharp.API.Modules.Admin
{
    public static class AdminManager
    {
        public static bool PlayerHasPermissions(CCSPlayerController player, string permission) => false;
    }
}
namespace CounterStrikeSharp.API.Modules.Commands
{
    public record CommandInfo(string[] Args)
    {
        public int ArgCount => Args.Length;
        public string GetArg(int index) => Args[index];
    }
}
namespace CounterStrikeSharp.API.Modules.Utils
{
    public enum CsTeam { Terrorist = 2, CounterTerrorist = 3 }
    public readonly record struct CHandle<T>(uint Raw) where T : class
    {
        public T? Value => Utilities.GetEntityFromIndex<T>((int)Raw);
    }
    public enum PlayerButtons { Attack2 = 1 }
    public enum PlayerFlags { FL_DUCKING = 2 }
    public record Vector(float X, float Y, float Z);
    public static class ChatColors { public const string Red = "", Green = "", Default = ""; }
}
namespace CounterStrikeSharp.API.Core
{
    public enum HookResult { Continue }
    public enum HookMode { Post }
    public class GameEventInfo;
    public record EventRoundStart;
    public record EventRoundEnd;
    public record EventRoundFreezeEnd;
    public record EventSmokegrenadeDetonate(CCSPlayerController Userid, int Entityid, float X = 0, float Y = 0, float Z = 0);
    public class CSmokeGrenadeProjectile(uint id, CCSPlayerController owner) : CEntityInstance("smokegrenade_projectile")
    {
        public CHandle<CSmokeGrenadeProjectile> EntityHandle = new(id);
        public Handle<CCSPlayerPawn> Thrower = owner.PlayerPawn;
        public bool DidSmokeEffect = true;
        public Vector AbsOrigin = new(0, 0, 0);
        public void Remove() => IsValid = false;
    }
    public record EventBombPlanted;
    public record EventBombDefused;
    public record EventBombExploded;
    public record EventPlayerChat(int Userid, string Text);
    public record EventPlayerDeath;
    public record EventPlayerSpawn(CCSPlayerController Userid);
    public record EventPlayerHurt(CCSPlayerController Userid, CCSPlayerController Attacker, int DmgHealth);
    public record EventWeaponFire(CCSPlayerController Userid, string Weapon);
    public static class Listeners
    {
        public delegate void OnTick();
        public delegate void OnMapEnd();
        public delegate HookResult OnEntityTakeDamagePre(CEntityInstance entity, CTakeDamageInfo damage);
    }
    public class CEntityInstance(string name)
    {
        public string DesignerName => name;
        public bool IsValid = true;
        public T As<T>() => (T)(object)this;
    }
    public class CTakeDamageInfo(float damage, string source)
    {
        public float Damage = damage;
        public Handle<CEntityInstance> Inflictor = new(new(source));
    }
    public record Handle<T>(T Value, uint Raw = 0);
    public class CCSPlayerPawn(CCSPlayerController owner, float x) : CEntityInstance("player")
    {
        public Handle<CCSPlayerController> Controller = new(owner);
        public Vector? AbsOrigin = new(x, 0, 0);
        public Vector EyeAngles = new(0, 180, 0);
        public uint Flags;
        public int Health = 100, MaxHealth = 100;
        public void CommitSuicide(bool explode, bool force) => Health = 0;
        public List<Vector> Pushes = [];
        public void Teleport(object? position, object? angles, Vector velocity) => Pushes.Add(velocity);
    }
    public class CCSPlayerController : CEntityInstance
    {
        public uint Index;
        public byte TeamNum;
        public CsTeam Team => (CsTeam)TeamNum;
        public bool PawnIsAlive = true;
        public string PlayerName => $"Player-{Index}";
        public Action? OnRespawn;
        public void Respawn()
        {
            PawnIsAlive = true;
            OnRespawn?.Invoke();
        }
        public PlayerButtons Buttons;
        public float? FireScale;
        public List<string> Notices = [];
        public Handle<CCSPlayerPawn> PlayerPawn;
        public CCSPlayerPawn Pawn => PlayerPawn.Value;
        public CCSPlayerController(byte team, float x) : base("controller")
        {
            TeamNum = team;
            Index = (uint)Utilities.Players.Count + 1;
            PlayerPawn = new(new(this, x), Index);
            Utilities.Players.Add(this);
        }
        public void PrintToCenterHtml(string message) => Notices.Add(message);
    }
}
namespace CaorenCup.Contracts
{
    public static class CaorenCupPlayerEffectsAccess
    {
        public static CCSPlayerController? Get(CCSPlayerController player) => player.FireScale.HasValue ? player : null;
    }
    public static class CaorenCupCommandHelp
    {
        public static void Reply(CCSPlayerController? player, string text) { }
        public static void ReplyLine(CCSPlayerController? player, string text) { }
    }
    public static class CaorenCupChat
    {
        public static void Reply(CCSPlayerController? player, string text) { }
        public static void PrintToGroup(IEnumerable<CCSPlayerController> players, string text)
        {
            foreach (var player in players) player.Notices.Add(text);
        }
    }
    public static class CaorenCupAudioAccess
    {
        public static void Play(string cue, CCSPlayerPawn source) { }
        public static void Play(string cue, CCSPlayerController[] targets) { }
    }
    public static class CaorenCupPlayerMovement
    {
        public static void Knockback(CCSPlayerPawn pawn, CCSPlayerPawn attacker, float horizontal, float vertical)
            => pawn.Pushes.Add(new(horizontal, 0, vertical));
    }
}
namespace CaorenCup.Features
{
    public partial class KbFeature { private float _hitCooldown = .05f; } // TemporaryWorldSettings
    public static class ModifierVisualEffects
    {
        public static void Blade(Vector origin, Vector direction, float yaw, bool heavy) { }
    }
}
namespace CaorenCup
{
    using CounterStrikeSharp.API.Modules.Timers;
    using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;
    public class BombQuizSettings
    {
        public bool Enabled;
        public int QuizType = 1;
        public float OverrideTime;
        public float CtDelay;
        public float SurvivalTimeoutSeconds = 45;
        public int TDrainDamage = 1;
    }
    public class Settings
    {
        public bool Enabled;
        public string Target = "all";
    }
    public class FireHealSettings : Settings { public float Scale = -1; }
    public class AuraSettings : Settings { public bool AllowKb; public float DecayRate = .5f; public int MinDamage = 15; }
    public class KbSettings : Settings { public bool Friendly; public float Horizontal = 400, Vertical = 250, Multiplier = 2; }
    public class IncDmgSettings : Settings { public float Rate = .01f; }
    public class HpCapSettings : Settings { public int Min = 1, Max = 100; }
    public class BleedSettings
    {
        public bool Enabled, PlaySound;
        public string TargetTeam = "all";
        public float Interval = 1;
        public int Amount = -1;
    }
    public class SmokeSettings : Settings
    {
        public float Duration = -1, BaseRadius = 144;
        public int HealthChangePerSecond;
        public bool PlaySound;
    }
    public class CaorenCupConfig
    {
        public SmokeSettings Smoke = new();
        public BleedSettings Bleed = new();
        public FireHealSettings FireHeal = new();
        public BombQuizSettings BombQuiz = new();
        public AuraSettings Aura = new();
        public KbSettings Kb = new();
        public IncDmgSettings IncDmg = new();
        public HpCapSettings HpCap = new();
    }
    public class Visuals
    {
        public List<(float, float)> Clocks = [];
        public string Rule(string key) => "H08";
        public void Clock(string key, string label, float end, float amount) => Clocks.Add((end, amount));
        public void KnockUp(CCSPlayerController player) { }
        public void Smoke(CSmokeGrenadeProjectile smoke, float remaining) { }
        public void SmokeContact(CCSPlayerController player, int amount) { }
    }
    public class CaorenCupPlugin
    {
        public CaorenCupConfig Config = new();
        public Visuals Visuals = new();
        public CaorenCupPlugin ClassicPresets => this;
        public bool Immune;
        public bool HasRoundShotImmunity(CCSPlayerPawn pawn, float now) => Immune;
        public void MeasurePerformance(string label, Action callback) => callback();
        public List<Timer> Timers = [];
        public Timer AddTimer(float seconds, Action callback, TimerFlags flags = TimerFlags.None)
        {
            var timer = new Timer(seconds, callback, flags);
            Timers.Add(timer);
            return timer;
        }
        private readonly Dictionary<Type, Delegate> handlers = [];
        private readonly Dictionary<string, Action<CCSPlayerController?, CommandInfo>> commands = [];
        public void RegisterEventHandler<T>(Func<T, GameEventInfo, HookResult> handler, HookMode mode = HookMode.Post)
            => handlers.Add(typeof(T), handler);
        public void RegisterListener<T>(T listener) where T : Delegate => handlers.Add(typeof(T), listener);
        public void Emit<T>(T data)
        {
            if (handlers.TryGetValue(typeof(T), out var handler))
                ((Func<T, GameEventInfo, HookResult>)handler)(data, new());
        }
        public T Listener<T>() where T : Delegate => (T)handlers[typeof(T)];
        public void EndMap()
        {
            if (handlers.TryGetValue(typeof(Listeners.OnMapEnd), out var callback))
                ((Listeners.OnMapEnd)callback)();
        }
        public void AddCommand(string key, string help, Action<CCSPlayerController?, CommandInfo> action)
            => commands.Add(key, action);
        public void Run(params string[] args) => commands["css_" + args[0]](null, new(args));
        public void TakeOverTemporary(string key) { }
        public void SaveConfig() { }
    }
    public static class CaorenCupUtils
    {
        public static void PrintToChatAll(string text) { }
        public static bool TryParseFiniteFloat(string text, out float value) =>
            float.TryParse(text, out value) && float.IsFinite(value);
        public static void ApplyModuleSetHealth(CaorenCupPlugin plugin, CCSPlayerPawn pawn, int value) =>
            ApplyModuleHealth(plugin, pawn, value);
        public static void PrintToChat(CCSPlayerController player, string text) { }
        public static string FormatChangeMessage(string a, string b, string c) => c;
        public static bool TryParseOptionalSwitch(string raw, bool current, out bool value)
        {
            value = raw == "1";
            return raw is "0" or "1";
        }
        public static bool TryParseOptionalFloat(string raw, float current, out float value)
            => float.TryParse(raw, out value) && float.IsFinite(value);
        public static bool TryParseOptionalInt(string raw, int current, out int value) => int.TryParse(raw, out value);
        public static bool IsHpCapEnabled(CaorenCupPlugin plugin) => plugin.Config.HpCap.Enabled;
        public static int GetHpCapMin(CaorenCupPlugin plugin, int fallback)
            => IsHpCapEnabled(plugin) ? plugin.Config.HpCap.Min : fallback;
        public static int GetHpCapMax(CaorenCupPlugin plugin, int fallback)
            => IsHpCapEnabled(plugin) ? plugin.Config.HpCap.Max : fallback;
        public static bool ApplyModuleHealth(CaorenCupPlugin plugin, CCSPlayerPawn pawn, int desired)
        {
            int before = pawn.Health;
            if (IsHpCapEnabled(plugin))
            {
                var cap = plugin.Config.HpCap;
                desired = desired > before ? Math.Max(before, Math.Min(cap.Max, desired))
                    : Math.Min(before, Math.Max(cap.Min, desired));
            }
            pawn.Health = desired;
            return desired != before;
        }
    }
}
