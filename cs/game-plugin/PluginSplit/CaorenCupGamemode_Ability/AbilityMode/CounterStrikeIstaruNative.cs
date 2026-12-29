using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Utils;

namespace Caoren.AbilityMode;

internal sealed class CounterStrikeIstaruNative
{
    private const string WindowsImage = "45FDDE774C52DD04A1A65D669BD47D909FB993996C31577A60EEEE07F8601C28";
    private const string Windows27459479 = "C30C577958C46DACB8558A0187494E40AD1E1131B0B77EA561DE143E12A98026";

    private const string Linux27459479 = "DD8056DE261EA692F7B7B9FFF26A0591EE13DB3CD126FC851321DFD86AD29942";
    private const string LinuxImage = "03A9BF867F1582024E13F59810229F51BBC1158EA57DE05421ACF61980310A84";

    internal readonly record struct Entry(int Offset, string Signature);

    internal sealed record Profile(string ImageSha256, Entry Pawn, Entry Pickup, Entry Equip, Entry Drop,
        Entry Select, Entry Clock, Entry Eyes);

    private static readonly Profile Windows = new(WindowsImage,
        new(0xb73cb0, "44 88 4C 24 ? 53 57 41 54"),
        new(0xb19910, "40 55 53 57 48 8D AC 24 70 FF FF FF 48 81 EC 90 01 00 00 48 83 79 38 00 48 8B DA 48 8B F9 75 05"),
        new(0xb035b0, "48 89 5C 24 10 57 48 83 EC 20 48 83 79 38 00 48 8B FA 48 8B D9 75 05 E8 D4 F0 17 00 48 8B 53 38"),
        new(0xb025e0, "48 85 D2 0F 84 ? ? ? ? 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 30"),
        new(0xb21550, "48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 20 41 8B E8 48 8B DA 48 8B F9 E8"),
        new(0x95eb80, "F3 0F 11 4C 24 10 57 48 83 EC 30 48 8B F9 E8 ED 79 2F 00 84 C0 0F 85 9D 00 00 00 38 87 D9 00 00"),
        new(0xd0a050, "48 89 7C 24 20 55 48 8B EC 48 81 EC 80 00 00 00 48 8B F9 48 8D 4D A0 E8 C4 A5 F0 FF F2 0F 10 87 C8 0B"));

    // Windows 1.42.0.2 moved two entries and adjusted two relative calls.
    private static readonly Profile WindowsUpdated = Windows with
    {
        ImageSha256 = Windows27459479,
        Pawn = new(0xb73ce0, "44 88 4C 24 20 53 57 41 54 41 56 41 57 48 83 EC 30 4C 8B 15"),
        Equip = new(Windows.Equip.Offset, "48 89 5C 24 10 57 48 83 EC 20 48 83 79 38 00 48 8B FA 48 8B D9 75 05 E8 04 F1 17 00 48 8B 53 38"),
        Clock = new(Windows.Clock.Offset, "F3 0F 11 4C 24 10 57 48 83 EC 30 48 8B F9 E8 1D 7A 2F 00 84 C0 0F 85 9D 00 00 00 38 87 D9 00 00"),
        Eyes = new(0xd0a080, Windows.Eyes.Signature),
    };

    // These are the Linux weapon services methods and the actual destinations of the
    // script bindings, not the script wrappers or the ItemServices drop virtual call.
    private static readonly Profile Linux = new(LinuxImage,
        new(0x164c170, "55 48 8D 87 C0 07 00 00 48 89 E5 41 57 41 56 41 89 CE 41 55 45 89 CD 41 54 49 89 F4"),
        new(0x15eff90, "55 48 89 E5 41 57 41 56 41 55 49 89 F5 41 54 53 48 89 FB 48 81 EC 68 01 00 00 48 8B 7F 38"),
        new(0x15efd20, "55 48 89 E5 41 55 41 54 49 89 FC 53 48 89 F3 48 83 EC 08 48 8B 77 38 48 85 F6 0F 84 B0 01 00 00"),
        new(0x15ebb90, "48 85 F6 0F 84 7F 02 00 00 55 48 89 E5 41 57 41 56 41 55 41 54 53 48 89 F3 48 81 EC 68 01 00 00"),
        new(0x15df710, "55 48 89 E5 41 57 41 56 41 89 D6 41 55 49 89 FD 41 54 49 89 F4 53 48 83 EC 08 E8 31 48 1F 00"),
        new(0x1368350, "55 48 89 E5 41 55 66 41 0F 7E C5 41 54 53 48 89 FB 48 83 EC 58 E8 C6 A7 41 00 84 C0"),
        new(0x187eaa0, "55 48 89 E5 41 57 49 89 FF 48 89 F7 41 56 41 55 41 54 53 48 81 EC B8 00 00 00 E8 C1 EB E9 FF"));

    // 1.42.0.2 changed two call displacements and moved the view-angle setter.
    private static readonly Profile LinuxUpdated = Linux with
    {
        ImageSha256 = Linux27459479,
        Select = new(Linux.Select.Offset, "55 48 89 E5 41 57 41 56 41 89 D6 41 55 49 89 FD 41 54 49 89 F4 53 48 83 EC 08 E8 71 48 1F 00"),
        Clock = new(Linux.Clock.Offset, "55 48 89 E5 41 55 66 41 0F 7E C5 41 54 53 48 89 FB 48 83 EC 58 E8 06 A8 41 00 84 C0"),
        Eyes = new(0x187eae0, Linux.Eyes.Signature),
    };

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SetPawnFunction(nint controller, nint pawn, byte one, byte two, byte three, byte four);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int PickupFunction(nint services, nint weapon);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void EquipFunction(nint services, nint weapon);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void DropFunction(nint services, nint weapon, nint position, nint velocity);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool SelectFunction(nint services, nint weapon, int selectionMode);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SetClockFunction(nint rules, float secondsRemaining);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SetEyeAnglesFunction(nint pawn, nint angles);

    private readonly SetPawnFunction _setPawn;
    private readonly PickupFunction _pickup;
    private readonly EquipFunction _equip;
    private readonly DropFunction _drop;
    private readonly SelectFunction _select;
    private readonly SetClockFunction _setClock;
    private readonly SetEyeAnglesFunction _setEyeAngles;

    private CounterStrikeIstaruNative(nint pawn, nint pickup, nint equip, nint drop, nint select, nint clock, nint eyes)
    {
        _setPawn = Marshal.GetDelegateForFunctionPointer<SetPawnFunction>(pawn);
        _pickup = Marshal.GetDelegateForFunctionPointer<PickupFunction>(pickup);
        _equip = Marshal.GetDelegateForFunctionPointer<EquipFunction>(equip);
        _drop = Marshal.GetDelegateForFunctionPointer<DropFunction>(drop);
        _select = Marshal.GetDelegateForFunctionPointer<SelectFunction>(select);
        _setClock = Marshal.GetDelegateForFunctionPointer<SetClockFunction>(clock);
        _setEyeAngles = Marshal.GetDelegateForFunctionPointer<SetEyeAnglesFunction>(eyes);
    }

    public static CounterStrikeIstaruNative? TryBind()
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
        if (profile is null) return null;

        var pawn = VerifiedEntry(profile.Pawn);
        var pickup = VerifiedEntry(profile.Pickup);
        var equip = VerifiedEntry(profile.Equip);
        var drop = VerifiedEntry(profile.Drop);
        var select = VerifiedEntry(profile.Select);
        var clock = VerifiedEntry(profile.Clock);
        var eyes = VerifiedEntry(profile.Eyes);
        return pawn == 0 || pickup == 0 || equip == 0 || drop == 0 || select == 0 || clock == 0 || eyes == 0
            ? null : new(pawn, pickup, equip, drop, select, clock, eyes);

        nint VerifiedEntry(Entry entry)
        {
            var pointer = NativeAPI.FindSignature(library, entry.Signature);
            return pointer == module.BaseAddress + entry.Offset ? pointer : nint.Zero;
        }
    }

    internal static Profile? SelectProfile(OSPlatform platform, Architecture architecture, Version? frameworkVersion, string imageSha256)
    {
        if (architecture != Architecture.X64 || frameworkVersion != new Version(1, 0, 381, 0)) return null;
        if (platform == OSPlatform.Windows && imageSha256 == WindowsImage) return Windows;
        if (platform == OSPlatform.Windows && imageSha256 == Windows27459479) return WindowsUpdated;
        if (platform == OSPlatform.Linux && imageSha256 == LinuxImage) return Linux;
        if (platform == OSPlatform.Linux && imageSha256 == Linux27459479) return LinuxUpdated;
        return null;
    }

    // The ordinary death path passes its final flag; the framework's convenience wrapper does not.
    public void BindPawn(CCSPlayerController controller, CBasePlayerPawn pawn) =>
        _setPawn(controller.Handle, pawn.Handle, 1, 0, 0, 1);

    public bool Pickup(CPlayer_WeaponServices services, CBasePlayerWeapon weapon) =>
        _pickup(services.Handle, weapon.Handle) == 1;

    // Pickup uses this inventory attach after the ordinary interaction checks.
    public void Equip(CPlayer_WeaponServices services, CBasePlayerWeapon weapon) =>
        _equip(services.Handle, weapon.Handle);

    public void Drop(CPlayer_WeaponServices services, CBasePlayerWeapon weapon) =>
        _drop(services.Handle, weapon.Handle, 0, 0);

    public bool Select(CPlayer_WeaponServices services, CBasePlayerWeapon weapon) =>
        _select(services.Handle, weapon.Handle, 0);

    public void SetRoundRemaining(CCSGameRules rules, float seconds) => _setClock(rules.Handle, seconds);

    // Use the map script's view snap path, not just the teleport's body rotation.
    public void SetEyeAngles(CCSPlayerPawn pawn, QAngle angles) => _setEyeAngles(pawn.Handle, angles.Handle);
}
