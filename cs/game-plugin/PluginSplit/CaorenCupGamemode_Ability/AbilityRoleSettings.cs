using System.Text.Json.Serialization;

namespace CaorenCup.Gamemodes.Ability;

/// <summary>2.10 默认开放全部 13 个职业。配置只需列出要关闭的职业。</summary>
public sealed class AbilityRoleSettings
{
    [JsonPropertyName("medicEnabled")]
    public bool MedicEnabled { get; set; } = true;

    [JsonPropertyName("berserkerEnabled")]
    public bool BerserkerEnabled { get; set; } = true;

    [JsonPropertyName("tankEnabled")]
    public bool TankEnabled { get; set; } = true;

    [JsonPropertyName("capitalistEnabled")]
    public bool CapitalistEnabled { get; set; } = true;

    [JsonPropertyName("balanceEnabled")]
    public bool BalanceEnabled { get; set; } = true;

    [JsonPropertyName("commanderEnabled")]
    public bool CommanderEnabled { get; set; } = true;

    [JsonPropertyName("assassinEnabled")]
    public bool AssassinEnabled { get; set; } = true;

    [JsonPropertyName("istaruEnabled")]
    public bool IstaruEnabled { get; set; } = true;

    [JsonPropertyName("glassCannonEnabled")]
    public bool GlassCannonEnabled { get; set; } = true;

    [JsonPropertyName("utilitySpecialistEnabled")]
    public bool UtilitySpecialistEnabled { get; set; } = true;

    [JsonPropertyName("skyCourierEnabled")]
    public bool SkyCourierEnabled { get; set; } = true;

    [JsonPropertyName("snowGolemEnabled")]
    public bool SnowGolemEnabled { get; set; } = true;

    [JsonPropertyName("witchEnabled")]
    public bool WitchEnabled { get; set; } = true;
}
