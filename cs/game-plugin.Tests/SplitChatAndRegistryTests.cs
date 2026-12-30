using CaotaiCup.Contracts;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class SplitChatAndRegistryTests
{
    [Theory]
    [InlineData("提示")]
    [InlineData("[草人杯] 提示")]
    [InlineData("  [草人杯] 提示  ")]
    public void SharedChatFormatterKeepsExistingColorsAndPrefix(string message)
    {
        Assert.Equal(CaotaiCupUtils.FormatPrivateMessage(message),
            CaotaiCupChat.FormatPrivateMessage(message));
        Assert.Equal(CaotaiCupUtils.FormatGlobalMessage(message),
            CaotaiCupChat.FormatGlobalMessage(message));
    }

    [Fact]
    public void ModuleRegistryRemovesOnlyTheUnloadedOwnersEntries()
    {
        var first = new object();
        var second = new object();
        string oneKey = "split-test-one-" + Guid.NewGuid().ToString("N");
        string twoKey = "split-test-two-" + Guid.NewGuid().ToString("N");
        var one = Create(first, oneKey, "测试模块一");
        var two = Create(second, twoKey, "测试模块二");
        try
        {
            CaotaiCupModuleRegistry.Register(one);
            CaotaiCupModuleRegistry.Register(two);
            Assert.Same(one, CaotaiCupModuleRegistry.Find("测试模块一"));
            CaotaiCupModuleRegistry.Unregister(first);
            Assert.DoesNotContain(one, CaotaiCupModuleRegistry.Snapshot());
            Assert.Contains(two, CaotaiCupModuleRegistry.Snapshot());
        }
        finally
        {
            CaotaiCupModuleRegistry.Unregister(first);
            CaotaiCupModuleRegistry.Unregister(second);
        }
    }

    private static CaotaiCupModuleDescriptor Create(object owner, string key, string name) =>
        new(owner, key, name, key, () => name, () => "已开启", () => name, () => null, null);
}
