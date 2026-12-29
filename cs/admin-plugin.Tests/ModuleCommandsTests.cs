using CounterStrikeSharp.API.Modules.Commands;
using CS2_SimpleAdmin;
using Xunit;

namespace CaorenCup.Admin.Tests;

public sealed class ModuleCommandsTests
{
    private readonly Dictionary<string, CommandInfo.CommandCallback> _routes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ModuleCommands _commands;

    public ModuleCommandsTests()
    {
        _commands = new ModuleCommands(
            (name, _, callback) => _routes.Add(name, callback),
            (name, callback) => Assert.True(_routes.Remove(name, out var current) && current == callback));
    }

    [Fact]
    public void Independent_reload_removes_the_old_callback_and_registers_once()
    {
        CommandInfo.CommandCallback old = (_, _) => throw new InvalidOperationException();
        CommandInfo.CommandCallback current = (_, _) => { };
        _commands.Add("css_hp", "", old);
        _commands.Remove("css_hp");
        _commands.Start([]);
        Assert.Empty(_routes);

        _commands.Add("css_hp", "", old);
        _commands.Remove("CSS_HP");
        _commands.Remove("css_hp");
        _commands.Add("css_hp", "", current);
        _commands.Add("CSS_HP", "", current);
        _commands.Start([]);
        Assert.Same(current, Assert.Single(_routes).Value);
    }

    [Fact]
    public void Legacy_size_follows_resize_without_overriding_explicit_bindings()
    {
        CommandInfo.CommandCallback resize = (_, _) => { };
        CommandInfo.CommandCallback custom = (_, _) => { };
        _commands.Add("css_resize", "", resize);
        _commands.Start(["css_resize", "css_size"]);
        Assert.Same(resize, _routes["css_size"]);

        _commands.Add("css_size", "", custom);
        Assert.Same(custom, _routes["css_size"]);
        _commands.Remove("css_size");
        Assert.Same(resize, _routes["css_size"]);
        _commands.Remove("css_resize");
        Assert.Empty(_routes);

        _commands.Add("css_resize", "", resize);
        Assert.Same(resize, _routes["css_size"]);
    }

    [Fact]
    public void Removing_size_from_configuration_is_respected()
    {
        _commands.Start(["css_resize"]);
        _commands.Add("css_resize", "", (_, _) => { });
        Assert.Equal("css_resize", Assert.Single(_routes).Key);
    }
}
