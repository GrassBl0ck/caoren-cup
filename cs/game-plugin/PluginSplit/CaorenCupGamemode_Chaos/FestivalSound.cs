using System.Buffers.Binary;
using System.Text;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.UserMessages;

namespace CaorenCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin
{
    // Surface event names from the stock game_sounds_footsteps and game_sounds_player resources.
    private static readonly string[] StepSurfaces =
    [
        "Concrete", "Ceiling_Tile", "Default", "Wood", "Wood_Solid", "SolidMetal", "ChainLink", "MetalGrate",
        "Ladder", "MetalVent", "MetalVehicle", "MetalBarrel", "Snow", "Dirt", "Mud", "Slime", "Grass", "Tile",
        "Water", "Wood_Basket", "Glass", "Gravel", "Flesh", "Sand", "GlassBottle", "Drywall", "Cardboard",
        "Plastic_Barrel", "Plastic_Box", "Rubber", "Grenade", "WoodBox", "Wood_Crate", "Wood_Panel", "Weapon",
        "Foliage", "Carpet", "SlipperySlime", "Silent", "WetTile", "PlayerFlesh", "Wood_Ladder", "WaterVol",
        "Wet_Sand", "Plastic_milkCrate", "Plastic_autoCover", "MetalRailing", "WetConcrete", "WetMud"
    ];

    private static readonly HashSet<uint> LandingSounds = StepSurfaces
        .SelectMany(surface => new[] { $"Land_{surface}.StepLeft", $"Land_{surface}.StepRight" })
        .Concat(["Base.Land", "Land.Thud", "Gear.JumpLand.CT", "Gear.JumpLand.T"])
        .Select(SoundEventHash).ToHashSet();

    private static readonly HashSet<uint> MovementSounds = StepSurfaces
        .SelectMany(surface => new[] { "CT_", "T_", "Land_" }.SelectMany(prefix =>
            new[] { "StepLeft", "StepRight" }.Select(step => $"{prefix}{surface}.{step}")))
        .Concat(["Base.Footstep", "Base.Land", "Heavy.Step", "Default.WalkJump", "ct_wade.StepLeft", "t_wade.StepLeft",
            "ct_wade.StepRight", "t_wade.StepRight", "Player.Wade", "Land.Thud", "Gear.JumpLand.CT", "Gear.JumpLand.T",
            "Gear.CT", "Gear.T", "Wet.Splash", "WetPuddle.Splash", "WetTile.Splash"])
        .Select(SoundEventHash).ToHashSet();

    // SOS event names use the same Source 2 event token as the PlaySound backend.
    internal static uint SoundEventHash(string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name).AsSpan();
        const uint mix = 0x5bd1e995;
        unchecked
        {
            var hash = 0x53524332u ^ (uint)bytes.Length;
            while (bytes.Length >= 4)
            {
                var word = BinaryPrimitives.ReadUInt32LittleEndian(bytes) * mix;
                hash = (hash * mix) ^ ((word ^ (word >> 24)) * mix);
                bytes = bytes[4..];
            }
            if (bytes.Length >= 3) hash ^= (uint)bytes[2] << 16;
            if (bytes.Length >= 2) hash ^= (uint)bytes[1] << 8;
            if (bytes.Length >= 1) hash = (hash ^ bytes[0]) * mix;
            hash = (hash ^ (hash >> 13)) * mix;
            return hash ^ (hash >> 15);
        }
    }

    private void RegisterCloakSounds()
    {
        HookUserMessage((int)EBaseGameEvents.GE_SosStartSoundEvent, FilterCloakSound, HookMode.Pre);
    }

    private HookResult FilterCloakSound(UserMessage message)
    {
        if (_festival?.Id != 16 && _modules.Length == 0) return HookResult.Continue;
        uint hash = message.ReadUInt("soundevent_hash");
        if (!MovementSounds.Contains(hash)) return HookResult.Continue;
        int index = message.ReadInt("source_entity_index");
        if (index <= 0 || Utilities.GetEntityFromIndex<CBaseEntity>(index) is not { IsValid: true } source)
            return HookResult.Continue;
        var p = source.DesignerName switch
        {
            "player" => source.As<CCSPlayerPawn>().Controller.Value?.As<CCSPlayerController>(),
            "cs_player_controller" => source.As<CCSPlayerController>(),
            _ => null
        };
        if (p is not { IsValid: true }) return HookResult.Continue;
        if (_festival is { Id: 16 } cloak && cloak.MuteMovement(p)) return HookResult.Handled;
        return _modules.Any(m => m.MuteMovement(p, LandingSounds.Contains(hash)))
            ? HookResult.Handled : HookResult.Continue;
    }
}
