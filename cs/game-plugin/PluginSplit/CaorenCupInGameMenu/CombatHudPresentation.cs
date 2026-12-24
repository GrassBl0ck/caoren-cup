using CaorenCup.Contracts;

namespace CaorenCup.Features.InGameMenu;

public sealed record CombatHudItem(string Key, string Icon, string Quality, string Caption, string Name,
    string Hint, string Detail)
{
    public bool ColorNumbers { get; init; }
    public int Slot { get; init; }
    public string KeyLabel { get; init; } = "";
    public RandomHudReadout? Reading { get; init; }
}

public sealed record CombatHudContent(string Mode, IReadOnlyList<CombatHudItem> Buffs, IReadOnlyList<CombatHudItem> Skills,
    CombatHudItem? Intel)
{
    public const int CompactBuffCount = 6;
    public bool Empty => Buffs.Count == 0 && Skills.Count == 0 && Intel is null;

    public static CombatHudContent FromRandom(RandomPlayerView player, RandomDescriptionMode descriptions = RandomDescriptionMode.Detailed) =>
        FromSnapshot(new(player, new Dictionary<string, RandomHudReadout>(), 0), descriptions, []);

    public static CombatHudContent FromSnapshot(RandomCombatSnapshot snapshot, RandomDescriptionMode descriptions, string[] pins)
    {
        var player = snapshot.Player;
        var states = player.Skills.ToDictionary(s => s.Key);
        var slots = player.ActiveBindings.ToDictionary(binding => binding.Card.Key, binding => binding.Slot);
        var buffs = new List<CombatHudItem>();
        var skills = new List<CombatHudItem>();
        foreach (var buff in player.Owned.OrderByDescending(b => "DCBAS".IndexOf(b.Quality, StringComparison.Ordinal))
                     .ThenBy(b => CardNumber(b.DisplayId)).ThenBy(b => b.Key, StringComparer.Ordinal))
        {
            var level = $"{buff.Level}级";
            var title = RandomMenuPresentation.CardTitle(buff);
            var status = states.GetValueOrDefault(buff.Key)?.Status;
            var caption = buff.Active ? Join(title, status) : level;
            if (buff.Active && slots.TryGetValue(buff.Key, out var slot))
                caption = $"[{player.SkillKeys.Label(slot)}] {caption}";
            var reading = snapshot.Values.GetValueOrDefault(buff.Key);
            if (reading != null)
            {
                if (buff.Active && slots.TryGetValue(buff.Key, out var index))
                {
                    var value = reading.Feedback != "" ? reading.Feedback : Join(reading.Label, reading.Counter);
                    caption = $"[{player.SkillKeys.Label(index)}] {value}";
                }
                else caption = reading.Label;
            }
            var description = buff.Description(descriptions);
            var item = new CombatHudItem(buff.Key, buff.Key, buff.Quality, caption, title, description, Join(status, description))
                { ColorNumbers = descriptions != RandomDescriptionMode.Simple,
                    Slot = slots.GetValueOrDefault(buff.Key), Reading = reading,
                    KeyLabel = slots.TryGetValue(buff.Key, out var assigned) ? player.SkillKeys.Label(assigned) : "" };
            (buff.Active ? skills : buffs).Add(item);
        }
        int Pinned(CombatHudItem buff)
        {
            int index = Array.IndexOf(pins, buff.Key);
            return index < 0 ? int.MaxValue : index;
        }
        var ordered = buffs.OrderBy(Pinned).ThenByDescending(b => b.Reading != null).ToArray();
        return new("random", ordered, skills.OrderBy(skill => slots.GetValueOrDefault(skill.Key, int.MaxValue)).ToArray(), null);
    }

    public static CombatHudContent FromAbility(CombatAbilityView view)
    {
        var charge = $"充能 {view.Charge}";
        var info = Join(view.Preview, view.Countdown, view.Prompt);
        var skill = new CombatHudItem("role:" + view.Role, "", "", Join(view.Role, charge, view.Status, info),
            view.Role, Join(view.Effect, view.Status), Join(view.Effect, view.ChargeRule, charge, view.Status, info));
        var intel = string.IsNullOrWhiteSpace(view.Intel) ? null : new CombatHudItem("intel", "", "",
            view.Intel, view.Role + " · 职业情报", view.Intel, view.Intel);
        return new("ability", [], [skill], intel);
    }

    private static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    private static int CardNumber(string id) => int.TryParse(id.AsSpan(id.LastIndexOf('-') + 1), out var n) ? n : int.MaxValue;
}
