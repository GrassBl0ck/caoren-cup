using CaotaiCup.Contracts;
using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging;

namespace CaotaiCup.InterfaceProbe;

/// <summary>仅用于本地验证独立插件之间的共享接口，不进入发布包。</summary>
public sealed class CaotaiCupInterfaceProbePlugin : BasePlugin
{
    public override string ModuleName => "CaotaiCup Interface Probe (local only)";
    public override string ModuleVersion => "0.1.0";
    public override string ModuleAuthor => "Graslock + AI";

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        var core = CaotaiCupCoreAccess.TryGet();
        if (core is null)
        {
            Logger.LogError("CaotaiCup Core capability unavailable after plugin loading.");
            return;
        }

        Logger.LogInformation("CaotaiCup Core capability resolved; contract version {Version}.",
            core.ContractVersion);
    }
}
