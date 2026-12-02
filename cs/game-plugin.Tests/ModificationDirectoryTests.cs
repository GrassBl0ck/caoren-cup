using CaorenCup.Contracts;
using CaorenCup.Core;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class ModificationDirectoryTests
{
    [Fact]
    public void Directory_lists_installed_modifiers_and_core_but_not_unrelated_plugins()
    {
        static CaorenCupModuleDescriptor Module(string key, string help)
            => new(new object(), key, key, key, () => help, () => "", () => "", () => null, null);
        var lines = ModificationDirectory.Render([Module("ModifierFeature", "/combat headshot 0|1"),
            Module("BombQuizFeature", "/bq")]).ToArray();

        Assert.Contains("/combat headshot 0|1", lines);
        Assert.Contains(lines, line => line.StartsWith("/hpcap "));
        Assert.DoesNotContain("/bq", lines);
    }
}
