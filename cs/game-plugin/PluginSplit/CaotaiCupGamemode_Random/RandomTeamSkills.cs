using CaotaiCup.Contracts;

namespace CaotaiCup.Gamemodes.Random;

public sealed partial class RandomMatch
{
    private sealed class TeamSkill(string buyer)
    {
        public string Buyer { get; } = buyer;
        public string Caster { get; set; } = buyer;
    }

    private readonly Dictionary<(int Team, string Key), TeamSkill> _teamCasters = [];

    private void SetTeamCaster(Player player, string key, int level)
    {
        if (level == 0)
        {
            _teamCasters.Remove((player.Team, key));
            foreach (var member in _players.Values.Where(p => p.Team == player.Team))
                UpdateActiveSlot(member, key, 0);
        }
        else if (_teamCasters.TryAdd((player.Team, key), new(player.Id)))
            UpdateActiveSlot(player, key, level);
    }

    private void SyncTeamSlots(Player player)
    {
        foreach (var key in player.ActiveSlots)
        {
            if (key == null || LevelCard(key)?.Scope != "团队") continue;
            if (!_teamCasters.TryGetValue((player.Team, key), out var skill) ||
                (skill.Buyer != player.Id && skill.Caster != player.Id))
                UpdateActiveSlot(player, key, 0);
        }
        foreach (var (key, skill) in _teamCasters)
            if (key.Team == player.Team && (skill.Buyer == player.Id || skill.Caster == player.Id))
                UpdateActiveSlot(player, key.Key, 1);
    }

    private bool CanCast(Player player, BuffDefinition card) =>
        player.ActiveSlots.Contains(card.Key) && Level(player, card) > 0 &&
        (card.Scope != "团队" || _teamCasters.TryGetValue((player.Team, card.Key), out var skill) &&
            skill.Caster == player.Id);

    public GameModeResult SwapSlots(string id, int first, int second, long revision, bool freeze)
    {
        lock (_gate)
        {
            if (!CanTrade(freeze) || first is < 1 or > 3 || second is < 1 or > 3 || first == second)
                return GameModeResult.Fail("请在冻结期选择两个不同的主动槽位。");
            var player = Get(id);
            if (player.Revision != revision || player.PendingActiveKey != null) return Stale();
            var slots = player.ActiveSlots;
            if (slots[first - 1] == null && slots[second - 1] == null)
                return GameModeResult.Fail("没有可移动的技能。");
            (slots[first - 1], slots[second - 1]) = (slots[second - 1], slots[first - 1]);
            player.Revision = ++_revision;
            return GameModeResult.Ok($"主动槽 {first}、{second} 已交换。");
        }
    }

    public string? TransferRadar(string fallen, IEnumerable<string> survivors)
    {
        lock (_gate)
        {
            const string key = ReferenceBuffs.Insight;
            if (!RoundOpen || !_players.TryGetValue(fallen, out var source) ||
                !_teamCasters.TryGetValue((source.Team, key), out var skill) || skill.Caster != fallen ||
                Usage(fallen, key) is { Used: > 0 } or { Pending: > 0 }) return null;

            if (skill.Caster != skill.Buyer) UpdateActiveSlot(source, key, 0);
            source.Revision = ++_revision;
            foreach (var id in survivors)
            {
                if (id == fallen || !_players.TryGetValue(id, out var next) || next.Team != source.Team ||
                    next.Round != Round || (!next.ActiveSlots.Contains(key) && !next.ActiveSlots.Contains(null))) continue;
                skill.Caster = id;
                UpdateActiveSlot(next, key, 1);
                next.Revision = ++_revision;
                return id;
            }
            // No handoff: the buyer may respawn. Activation still requires a live pawn.
            skill.Caster = skill.Buyer;
            if (fallen != skill.Buyer && _players.TryGetValue(skill.Buyer, out var buyer) && buyer.Team == source.Team)
                buyer.Revision = ++_revision;
            return null;
        }
    }
}
