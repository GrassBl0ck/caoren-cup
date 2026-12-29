global using CaorenCup;
global using CaorenCup.Features;
global using CounterStrikeSharp.API;
global using CounterStrikeSharp.API.Core;
global using CounterStrikeSharp.API.Modules.Commands;

// The real modules dispatch into a command log, never a game server.
namespace CounterStrikeSharp.API
{
    public static class Server
    {
        public static readonly List<string> Commands = [];
        public static string? FailOnce;
        public static readonly Dictionary<string, string> Values = new(StringComparer.OrdinalIgnoreCase);

        public static void ExecuteCommand(string line)
        {
            Commands.Add(line);
            var parts = line.Split(' ', 2);
            if (parts[0] == FailOnce)
            {
                FailOnce = null;
                throw new InvalidOperationException("simulated write failure");
            }
            if (parts.Length == 2) Values[parts[0]] = parts[1];
        }
    }
}

namespace CounterStrikeSharp.API.Core
{
    public sealed class CCSPlayerController;
    public static class NativeAPI
    {
        public static int GetConvarAccessIndexByName(string name) => Server.Values.Keys.ToList().IndexOf(name) + 1;
    }
}

namespace CounterStrikeSharp.API.Modules.Cvars
{
    public sealed class ConVarBase(int index)
    {
        public string ValueAsString => Server.Values.Values.ElementAt(index - 1);
    }
}

namespace CounterStrikeSharp.API.Modules.Commands
{
    public sealed class CommandInfo(string[] args)
    {
        public int ArgCount => args.Length;
        public string GetArg(int index) => args[index];
    }
}

namespace CounterStrikeSharp.API.Modules.Admin
{
    public static class AdminManager
    {
        public static bool PlayerHasPermissions(CCSPlayerController player, string permission) => false;
    }
}

namespace CounterStrikeSharp.API.Modules.Utils
{
    public static class ChatColors
    {
        public const string Red = "", Green = "", Olive = "", Default = "";
    }
}

namespace CaorenCup.Contracts
{
    public static class CaorenCupChat
    {
        public static void Reply(CCSPlayerController? player, string text) => PrintToConsole(text);
        public static void PrintToConsole(string message) => CaorenCupUtils.Messages.Add(message);
    }

    public static class CaorenCupCommandHelp
    {
        public static void Reply(CCSPlayerController? player, string name) => CaorenCupUtils.Messages.Add(name);
    }
}

namespace CaorenCup
{
    public static class CaorenCupUtils
    {
        public static readonly List<string> Messages = [];
        public static void PrintToChat(CCSPlayerController player, string text) => Messages.Add(text);
        public static void PrintToChatAll(string text) => Messages.Add(text);
    }

    public sealed class CaorenCupConfig
    {
        public PresetSettings Preset { get; set; } = new();
    }

    public sealed class PresetSettings
    {
        public bool Enabled = true;
        public string PresetFileName = "presets.grass.json";
        public string DefaultPlayablePermission = "@css/changemap";
        public string DefaultRestrictedPermission = "@css/root";
        public bool ApplyResetBeforePreset = true;
        public int MaxCommandsPerPreset = 200;
        public bool LogExecutedCommands;
    }

    internal sealed class ScopedRules
    {
        public ClassicPresetRules Active { get; } = new();
        public void Apply(CCSPlayerController? player, ClassicRule rule, string target)
        {
            if (target == "0") Active.Remove(rule);
            else if (ClassicTarget.TryGroup(target, out var side)) Active.Set(rule, side, 0);
        }

        public void ClearAuthorized(Func<ClassicRule, bool> allowed)
        {
            foreach (var rule in ClassicPresetRules.Catalog.Where(allowed)) Active.Remove(rule);
        }

        public void ResetRules() => Active.Clear();
    }

    public sealed class CaorenCupPlugin(string folder)
    {
        private readonly Dictionary<string, Action<CCSPlayerController?, CommandInfo>> _commands = [];
        public string ConfigModulesDirectory => folder;
        internal ScopedRules ClassicPresets { get; } = new();
        public ManagedCvarScope ManagedCvars { get; } = new();
        public void SaveConfig() { }
        public void AddCommand(string name, string help, Action<CCSPlayerController?, CommandInfo> handler) =>
            _commands.Add(name, handler);

        public void Run(string command, CCSPlayerController? player = null)
        {
            Server.Commands.Clear();
            CaorenCupUtils.Messages.Clear();
            var args = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            _commands[args[0]](player, new CommandInfo(args));
        }
    }
}
