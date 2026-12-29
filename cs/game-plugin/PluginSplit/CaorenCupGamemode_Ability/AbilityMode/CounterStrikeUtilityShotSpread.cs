using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using static CounterStrikeSharp.API.Modules.Memory.DataType;

namespace Caoren.AbilityMode;

internal sealed class CounterStrikeUtilityShotSpread : IDisposable
{
    private const string WindowsImage = "45FDDE774C52DD04A1A65D669BD47D909FB993996C31577A60EEEE07F8601C28";
    private const string Windows27459479 = "C30C577958C46DACB8558A0187494E40AD1E1131B0B77EA561DE143E12A98026";
    private const string WindowsFireSignature =
        "4C 89 4C 24 20 55 53 56 41 54 41 55 48 8D AC 24 80 FD FF FF 48 81 EC A0 03 00 00 0F 29 BC 24 70";
    private const string Linux27459479 = "DD8056DE261EA692F7B7B9FFF26A0591EE13DB3CD126FC851321DFD86AD29942";
    private const string LinuxImage = "03A9BF867F1582024E13F59810229F51BBC1158EA57DE05421ACF61980310A84";
    private const string LinuxFireSignature =
        "55 48 89 E5 41 57 49 89 D7 41 56 49 89 CE 41 55 4D 89 C5 41 54 53 89 FB 48 81 EC F8 02 00 00 8B 45 10 48 89";
    private const int WeaponArgument = 1;
    private const int InaccuracyArgument = 7;
    private const int SpreadArgument = 8;
    private const float FlashMultiplier = 4f;

    private readonly FireFunction _function;
    private readonly Func<CCSWeaponBase, bool> _shouldScale;
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;

    internal sealed record FireProfile(string ImageSha256, string Signature, int Offset);

    // Both inputs have finished weapon-specific calculations but have not been used for a trace.
    private sealed class FireFunction(string signature) : BaseMemoryFunction(signature, DATA_TYPE_VOID,
    [
        DATA_TYPE_INT, DATA_TYPE_POINTER, DATA_TYPE_POINTER, DATA_TYPE_POINTER, DATA_TYPE_POINTER,
        DATA_TYPE_INT, DATA_TYPE_INT, DATA_TYPE_FLOAT, DATA_TYPE_FLOAT, DATA_TYPE_POINTER, DATA_TYPE_POINTER,
        DATA_TYPE_INT, DATA_TYPE_FLOAT, DATA_TYPE_INT, DATA_TYPE_BOOL, DATA_TYPE_BOOL, DATA_TYPE_POINTER,
        DATA_TYPE_INT, DATA_TYPE_INT, DATA_TYPE_POINTER,
    ]);

    private CounterStrikeUtilityShotSpread(FireFunction function, Func<CCSWeaponBase, bool> shouldScale)
    {
        _function = function;
        _shouldScale = shouldScale;
        _function.Hook(OnFire, HookMode.Pre);
    }

    public static CounterStrikeUtilityShotSpread? Install(Func<CCSWeaponBase, bool> shouldScale)
    {
        OSPlatform platform = OperatingSystem.IsLinux() ? OSPlatform.Linux
            : OperatingSystem.IsWindows() ? OSPlatform.Windows : default;

        var library = Path.GetFullPath(Addresses.ServerPath);
        using var process = Process.GetCurrentProcess();
        var comparison = platform == OSPlatform.Windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var module = process.Modules.Cast<ProcessModule>().FirstOrDefault(entry =>
            string.Equals(entry.FileName, library, comparison));
        if (module is null) return null;

        using var image = File.OpenRead(module.FileName);
        var profile = SelectProfile(platform, RuntimeInformation.ProcessArchitecture,
            typeof(BasePlugin).Assembly.GetName().Version, Convert.ToHexString(SHA256.HashData(image)));
        if (profile is null
            || NativeAPI.FindSignature(library, profile.Signature) != module.BaseAddress + profile.Offset)
            return null;

        var function = new FireFunction(profile.Signature);
        return function.Handle == nint.Zero ? null : new CounterStrikeUtilityShotSpread(function, shouldScale);
    }

    internal static FireProfile? SelectProfile(OSPlatform platform, Architecture architecture, Version? frameworkVersion, string imageSha256)
    {
        if (architecture != Architecture.X64 || frameworkVersion != new Version(1, 0, 381, 0)) return null;
        if (platform == OSPlatform.Windows && imageSha256 is WindowsImage or Windows27459479)
            return new(imageSha256, WindowsFireSignature, 0x2a28f0);
        if (platform == OSPlatform.Linux && imageSha256 is LinuxImage or Linux27459479)
            return new(imageSha256, LinuxFireSignature, 0xbc0060);
        return null;
    }

    private HookResult OnFire(DynamicHook hook)
    {
        if (Environment.CurrentManagedThreadId != _ownerThread) return HookResult.Continue;
        var entity = hook.GetParam<nint>(WeaponArgument);
        if (entity == nint.Zero || new CCSWeaponBase(entity) is not { IsValid: true } weapon || !_shouldScale(weapon))
            return HookResult.Continue;

        var inaccuracy = hook.GetParam<float>(InaccuracyArgument);
        var spread = hook.GetParam<float>(SpreadArgument);
        var newInaccuracy = inaccuracy * FlashMultiplier;
        var newSpread = spread * FlashMultiplier;
        if (!float.IsFinite(newInaccuracy) || !float.IsFinite(newSpread) || inaccuracy < 0f || spread < 0f)
            return HookResult.Continue;

        hook.SetParam(InaccuracyArgument, newInaccuracy);
        hook.SetParam(SpreadArgument, newSpread);
        return HookResult.Changed;
    }

    public void Dispose() => _function.Unhook(OnFire, HookMode.Pre);
}
