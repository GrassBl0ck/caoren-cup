using System.Text.Json;
using CaotaiCup.Gamemodes.Ability;

namespace Caoren.AbilityMode;

public sealed record AbilityRoleValidationResult(bool Ok, string Code = "OK", string Message = "");

public sealed class AbilityRoleRegistry
{
    private readonly IReadOnlyDictionary<string, bool> _enabled;
    private static readonly IReadOnlyDictionary<string, string> ReleasedRoles = LoadReleasedRoles();

    private AbilityRoleRegistry(AbilityRoleSettings settings)
    {
        var configured = JsonSerializer.SerializeToElement(settings);
        _enabled = ReleasedRoles.ToDictionary(role => role.Key,
            role => configured.GetProperty(role.Value).GetBoolean(), StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, string> LoadReleasedRoles()
    {
        using var resource = typeof(AbilityRoleRegistry).Assembly.GetManifestResourceStream("CaotaiCup.ReleasedAbilityRoles.json")
            ?? throw new InvalidOperationException("缺少异能放行名单。");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(resource)
            ?? throw new InvalidOperationException("异能放行名单无效。");
    }

    public IEnumerable<string> RegisteredRoleIds => _enabled.Where(pair => pair.Value).Select(pair => pair.Key);

    public static AbilityRoleRegistry Create(AbilityRoleSettings? settings) => new(settings ?? new AbilityRoleSettings());

    public bool IsEnabled(string abilityId) => _enabled.TryGetValue(abilityId, out var enabled) && enabled;

    public AbilityRoleValidationResult ValidateSelectedRoles(AbilitySyncConfig config)
    {
        foreach (var roleId in config.Seats.Select(seat => seat.AbilityId).Distinct(StringComparer.Ordinal))
        {
            if (_enabled.TryGetValue(roleId, out var enabled))
            {
                if (!enabled)
                    return new(false, "ROLE_DISABLED", $"职业 {roleId} 已在服务器配置中关闭，拒绝启动异能比赛。");
                continue;
            }

            if (AbilityCatalogContract.Roles.Any(role => role.Id == roleId))
                return new(false, "ROLE_NOT_IMPLEMENTED", $"职业 {roleId} 尚未在当前运行时实现，拒绝启动异能比赛。");
            return new(false, "UNKNOWN_ROLE", $"无法识别职业 {roleId}。");
        }

        return new(true);
    }
}
