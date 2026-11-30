using CaorenCup.WeaponPaints.Core;

namespace CaorenCup.WeaponPaints.Persistence;

public sealed class LoadoutMutationService
{
    private readonly ILoadoutRepository _repository;
    private readonly PlayerLoadoutCache _cache;
    private readonly Func<string, SkinLoadoutScope?, bool>? _canWrite;

    public LoadoutMutationService(ILoadoutRepository repository, PlayerLoadoutCache cache,
        Func<string, SkinLoadoutScope?, bool>? canWrite = null)
    {
        _repository = repository;
        _cache = cache;
        _canWrite = canWrite;
    }

    public async Task SaveWeaponAsync(
        string steamId,
        TeamSide team,
        WeaponSelection selection,
        CancellationToken cancellationToken = default)
    {
        var loadout = _cache.GetOrCreate(steamId);
        AssertWriter(steamId, loadout.Scope);
        if (loadout.Scope is not null && _repository is MySqlLoadoutRepository grouped)
        {
            int? expectedCount;
            lock (loadout) expectedCount = loadout.GetWeapon(team, selection.WeaponDefIndex)?.StatTrakCount;
            await grouped.SaveScopedWeaponAsync(steamId, loadout.Scope, team, selection, expectedCount ?? 0, cancellationToken).ConfigureAwait(false);
        }
        else await _repository.SaveWeaponAsync(steamId, team, selection, cancellationToken).ConfigureAwait(false);

        lock (loadout)
        {
            loadout.SetWeapon(team, selection);
        }
    }

    public async Task SaveCosmeticAsync(
        string steamId,
        TeamSide team,
        CosmeticKind kind,
        string itemKey,
        CancellationToken cancellationToken = default)
    {
        var loadout = _cache.GetOrCreate(steamId);
        AssertWriter(steamId, loadout.Scope);
        if (loadout.Scope is not null && _repository is MySqlLoadoutRepository grouped)
            await grouped.SaveScopedCosmeticAsync(steamId, loadout.Scope, team, kind, itemKey, cancellationToken).ConfigureAwait(false);
        else await _repository.SaveCosmeticAsync(steamId, team, kind, itemKey, cancellationToken).ConfigureAwait(false);

        lock (loadout)
        {
            loadout.SetCosmetic(team, kind, itemKey);
        }
    }

    private void AssertWriter(string steamId, SkinLoadoutScope? scope)
    {
        if (_canWrite?.Invoke(steamId, scope) == false)
            throw new InvalidOperationException("暂时无法确认皮肤组归属，请稍后刷新配置。");
    }
}
