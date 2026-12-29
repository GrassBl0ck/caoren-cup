using CounterStrikeSharp.API.Modules.Commands;

namespace CS2_SimpleAdmin;

// Modules can arrive either side of SimpleAdmin's delayed startup, or reload independently.
internal sealed class ModuleCommands(
    Action<string, string, CommandInfo.CommandCallback> register,
    Action<string, CommandInfo.CommandCallback> unregister)
{
    private sealed record Binding(string Name, string Description, CommandInfo.CommandCallback Callback);

    private readonly List<Binding> _commands = [];
    private readonly HashSet<Binding> _active = [];
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private bool _started;
    private bool _legacySize;

    public void Start(IEnumerable<string> resizeAliases)
    {
        _legacySize = resizeAliases.Contains("css_size", Names);
        _started = true;
        ApplyChanges();
    }

    public void Add(string name, string description, CommandInfo.CommandCallback callback)
    {
        if (_commands.Any(binding => Names.Equals(binding.Name, name) && binding.Callback == callback)) return;
        _commands.Add(new Binding(name, description, callback));
        ApplyChanges();
    }

    public void Remove(string name)
    {
        _commands.RemoveAll(binding => Names.Equals(binding.Name, name));
        ApplyChanges();
    }

    private void ApplyChanges()
    {
        if (!_started) return;

        var desired = _commands.ToHashSet();
        // An explicit module binding takes precedence over the old Commands.json alias.
        if (_legacySize && !_commands.Any(binding => Names.Equals(binding.Name, "css_size")))
        {
            foreach (var binding in _commands.Where(binding => Names.Equals(binding.Name, "css_resize")))
                desired.Add(binding with { Name = "css_size" });
        }

        foreach (var binding in _active.Except(desired).ToArray())
        {
            unregister(binding.Name, binding.Callback);
            _active.Remove(binding);
        }
        foreach (var binding in desired.Except(_active))
        {
            register(binding.Name, binding.Description, binding.Callback);
            _active.Add(binding);
        }
    }
}
