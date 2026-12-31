using Caoren;
using Caoren.AbilityMode;
using CaotaiCup.Gamemodes.Ability;
using System.Text.Json;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class AbilityRoleRegistryTests
{
    private const string Digest = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Fact]
    public void All_thirteen_roles_are_available_without_a_settings_file()
    {
        var registry = AbilityRoleRegistry.Create(null);

        Assert.Equal(13, AbilityCatalogContract.Roles.Count);
        Assert.Equal(AbilityCatalogContract.Roles.Select(role => role.Id), registry.RegisteredRoleIds);
        Assert.All(AbilityCatalogContract.Roles, role => Assert.True(registry.ValidateSelectedRoles(Config(role.Id)).Ok));
    }

    [Fact]
    public void Older_partial_settings_do_not_turn_off_new_roles()
    {
        var settings = JsonSerializer.Deserialize<AbilityRoleSettings>("""{"tankEnabled":false,"medicEnabled":true}""");
        var registry = AbilityRoleRegistry.Create(settings);

        Assert.Equal(12, registry.RegisteredRoleIds.Count());
        Assert.False(registry.IsEnabled("tank"));
        Assert.True(registry.IsEnabled("istaru"));
    }

    [Fact]
    public void Selected_disabled_role_rejects_runtime_with_explicit_role_id()
    {
        var settings = new AbilityRoleSettings { MedicEnabled = false };
        var registry = AbilityRoleRegistry.Create(settings);

        var result = registry.ValidateSelectedRoles(Config("medic"));

        Assert.False(result.Ok);
        Assert.DoesNotContain("medic", registry.RegisteredRoleIds);
        Assert.Equal("ROLE_DISABLED", result.Code);
        Assert.Contains("medic", result.Message);
    }

    [Theory]
    [InlineData("assassin", "assassinEnabled")]
    [InlineData("istaru", "istaruEnabled")]
    [InlineData("glass_cannon", "glassCannonEnabled")]
    [InlineData("utility_specialist", "utilitySpecialistEnabled")]
    [InlineData("sky_courier", "skyCourierEnabled")]
    [InlineData("snow_golem", "snowGolemEnabled")]
    [InlineData("witch", "witchEnabled")]
    public void Explicit_opt_out_only_blocks_the_selected_role(string id, string flag)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, bool> { [flag] = false });
        var registry = AbilityRoleRegistry.Create(JsonSerializer.Deserialize<AbilityRoleSettings>(json));
        Assert.Equal(12, registry.RegisteredRoleIds.Count());
        Assert.Equal("ROLE_DISABLED", registry.ValidateSelectedRoles(Config(id)).Code);
    }

    [Fact]
    public void Unknown_role_remains_unavailable()
    {
        Assert.Equal("UNKNOWN_ROLE", AbilityRoleRegistry.Create(null).ValidateSelectedRoles(Config("unknown")).Code);
    }

    [Fact]
    public void Shared_role_catalog_covers_every_game_role_with_the_matching_charge_model_and_description()
    {
        var definitions = AbilityDefinitionCatalog.CreateProduction().All.ToDictionary(role => role.Id);
        Assert.Equal(definitions.Keys.Order(StringComparer.Ordinal),
            AbilityCatalogContract.Roles.Select(role => role.Id).Order(StringComparer.Ordinal));
        Assert.All(AbilityCatalogContract.Roles, role =>
        {
            Assert.Equal(definitions[role.Id].ReleaseModel.ToString(), role.ChargeModel);
            Assert.False(string.IsNullOrWhiteSpace(role.Name));
            Assert.False(string.IsNullOrWhiteSpace(role.PassiveDescription));
            Assert.False(string.IsNullOrWhiteSpace(role.ActiveDescription));
            Assert.Equal(role.ActiveDescription, definitions[role.Id].ActiveDescription);
        });
        Assert.Equal("istaru", Assert.Single(AbilityCatalogContract.Roles, role => role.GlobalUnique).Id);
    }

    private static AbilitySyncConfig Config(string abilityId) => new()
    {
        ProtocolVersion = 1,
        SyncId = "sync-1",
        MatchId = "match-1",
        Revision = 1,
        CatalogVersion = "ability-catalog-v1",
        AbilityModeEnabled = true,
        ContentDigest = Digest,
        Seats = [new()
        {
            PlayerId = "A1",
            SteamId = "76561198000000001",
            RosterTeam = "A",
            InitialSide = "CT",
            AbilityId = abilityId,
        }],
    };
}
