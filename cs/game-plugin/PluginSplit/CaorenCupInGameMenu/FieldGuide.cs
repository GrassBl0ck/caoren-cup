using System.Text.Json;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Features.InGameMenu;

internal sealed class FieldGuide
{
    internal sealed record Level(string Detailed);
    internal sealed class Entry
    {
        public required string Id { get; init; }
        public required string Name { get; init; }
        public required string Category { get; init; }
        public required string Description { get; init; }
        public string? SecondaryCategory { get; init; }
        public string Key { get; init; } = "";
        public string Quality { get; init; } = "";
        public bool Active { get; init; }
        public string Scope { get; init; } = "";
        public int Cost { get; init; }
        public int Impact { get; init; }
        public Level[] Levels { get; init; } = [];
        public string[] Notes { get; init; } = [];
        public string[] Links { get; init; } = [];
        public bool Matches(string query) =>
            Id.Equals(query, StringComparison.OrdinalIgnoreCase) ||
            Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            Notes.Any(note => note.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
            Levels.Any(level => level.Detailed.Contains(query, StringComparison.OrdinalIgnoreCase));

        public string Kind => Key != "" ? "cards" : Id.StartsWith('F') ? "games" : "mods";
        public string Caption => Kind switch
        {
            "cards" => $"{Category}　{Scope} · {(Active ? "主动" : "被动")}　{Cost} 券",
            "games" => Category,
            _ => $"{Category}　影响力 {Impact}"
        };
    }

    private sealed record Book(string Version, Entry[] Cards, Entry[] Games, Entry[] Modifiers);
    private static readonly Lazy<Entry[]> Content = new(() =>
    {
        using var stream = typeof(FieldGuide).Assembly.GetManifestResourceStream("CaorenCup.InGameMenu.EntertainmentCatalog.json")
            ?? throw new InvalidDataException("缺少娱乐图鉴。");
        var data = JsonSerializer.Deserialize<Book>(stream, JsonSerializerOptions.Web);
        if (data == null || data.Version != "2.9.0") throw new InvalidDataException("图鉴版本不匹配。");
        return [.. data.Cards, .. data.Games, .. data.Modifiers];
    });

    internal const int Rows = 8;
    internal static IReadOnlyList<Entry> Entries => Content.Value;
    private sealed record Location(string Kind, string Filter, string Grade, string Query, int Page, string? Parent);
    private readonly Stack<Location> _trail = [];
    private Location _location;
    internal Entry[] List { get; private set; } = [];
    internal int Page => _location.Page;
    internal int Pages => Math.Max(1, (List.Length + Rows - 1) / Rows);
    internal Entry? Selected { get; private set; }
    internal string Kind => _location.Kind;
    internal string Filter => _location.Filter;
    internal string Query => _location.Query;
    internal string Grade => _location.Grade switch { "B" => "蓝色", "A" => "紫色", "S" => "金色", _ => "全部品质" };
    internal bool CanBack => _trail.Count != 0;

    internal FieldGuide(string kind, string query = "")
    {
        _location = new(kind, "全部分类", "", query.Trim(), 0, null);
        Reload();
    }

    private IEnumerable<Entry> Section => Entries.Where(row => row.Kind == Kind);
    private void Reload()
    {
        if (_location.Parent is { } id)
        {
            var parent = Entries.First(row => row.Id == id);
            List = parent.Links.Select(key => Entries.First(row => row.Id == key)).ToArray();
            Selected = parent;
        }
        else
        {
            List = Section.Where(row => (_location.Grade == "" || row.Quality == _location.Grade) &&
                (Filter == "全部分类" || row.Category == Filter || row.SecondaryCategory == Filter ||
                    row.Scope == Filter || (row.Active ? "主动" : "被动") == Filter) &&
                (Query.Length == 0 || row.Matches(Query))).ToArray();
            Selected = List.ElementAtOrDefault(Page * Rows);
        }
    }

    internal bool Navigate(string action)
    {
        switch (action)
        {
            case "cards" or "games" or "mods":
                _trail.Clear();
                _location = new(action, "全部分类", "", "", 0, null);
                break;
            case "back":
                if (!_trail.TryPop(out var previous)) return false;
                var from = _location.Parent;
                _location = previous;
                Reload();
                Selected = List.FirstOrDefault(row => row.Id == from) ?? Selected;
                return true;
            case "grade" when Kind == "cards" && _location.Parent == null:
                _location = _location with { Grade = _location.Grade switch { "" => "B", "B" => "A", "A" => "S", _ => "" }, Page = 0 };
                break;
            case "filter" when _location.Parent == null:
                string[] filters = ["全部分类", .. Section.Select(e => e.Category).Distinct()];
                if (Kind == "cards") filters = [.. filters, "主动", "被动", "团队"];
                _location = _location with { Filter = filters[(Array.IndexOf(filters, Filter) + 1) % filters.Length], Page = 0 };
                break;
            case "related" when Selected is { Links.Length: > 0 }:
                if (_trail.Count >= 12) return false;
                _trail.Push(_location);
                _location = _location with { Parent = Selected.Id, Page = 0 };
                break;
            case "prev" or "next":
                _location = _location with { Page = Math.Clamp(Page + (action == "next" ? 1 : -1), 0, Pages - 1) };
                break;
            default:
                if (!action.StartsWith("item", StringComparison.Ordinal) || !int.TryParse(action.AsSpan(4), out int n) ||
                    n is < 0 or >= Rows || List.ElementAtOrDefault(Page * Rows + n) is not { } row) return false;
                Selected = row;
                return true;
        }
        Reload();
        return true;
    }
}

public sealed partial class CaorenCupInGameMenuPlugin
{
    private readonly CustomHudMenuSurface _atlas = new("panorama/layout/custom_game/caoren_atlas.xml");
    private readonly Dictionary<ulong, (FieldGuide Guide, HudPaint Paint, bool FromMenu)> _atlases = [];

    private void RegisterAtlas()
    {
        AddCommand("css_atlas", "图鉴：/atlas [名称或效果]", (p, cmd) =>
        {
            if (p == null || !IsHuman(p)) return;
            var query = string.Join(" ", Enumerable.Range(1, cmd.ArgCount - 1).Select(i => cmd.GetArg(i)));
            OpenAtlas(p, query, false);
        });
        RegisterEventHandler<EventRoundFreezeEnd>((_, _) =>
        {
            foreach (var player in Utilities.GetPlayers().Where(IsHuman)) CloseAtlas(player);
            return HookResult.Continue;
        });
    }

    private void OpenAtlas(CCSPlayerController player, string query, bool fromMenu)
    {
        var sid = player.SteamID.ToString();
        if (!_enabled || FirstRoundGuideOwnsInput(player) || _chatRelays.ContainsKey(sid) || IsVoteDraftAwaitingInput(sid)) return;
        ClosePlayerMenu(player);
        ClosePersonalMenu(player);
        CloseVotePage(player);
        CloseHeldMatchMenu(sid, player);
        ForgetCombat(player);
        if (_resultViews.TryGetValue(player.EntityHandle.Raw, out var view)) HideResults(player, view);
        _atlas.EnsureEntity();
        if (!_atlas.IsAlive) { Chat(sid, "图鉴资源尚未就绪。"); return; }
        var first = query.Length > 0 ? FieldGuide.Entries.FirstOrDefault(e => e.Matches(query)) : null;
        string kind = first?.Kind ?? (ActiveGuideMode() == "chaos" ? "games" : "cards");
        var paint = _atlases.TryGetValue(player.SteamID, out var old) ? old.Paint : new HudPaint();
        _atlases[player.SteamID] = (new(kind, query), paint, fromMenu);
        PaintAtlas(player);
        _atlas.SetInputCapture(player, true);
    }

    private void CloseAtlas(CCSPlayerController p)
    {
        if (!_atlases.Remove(p.SteamID, out var session)) return;
        _atlas.SetClass(p, "dialog", "Open", false);
        if (_atlases.Count != 0) session.Paint.ClearStyles(_atlas, p);
        _atlas.ReleaseInput(p);
        if (_atlases.Count == 0) _atlas.RemoveEntity();
    }

    private bool ClickAtlas(CCSPlayerController player, CCSCustomHudLayout layout, string id)
    {
        if (!_atlas.IsOurLayout(layout)) return false;
        if (!_atlases.TryGetValue(player.SteamID, out var session)) return true;
        if (id == "close" || id == "back" && !session.Guide.CanBack)
        {
            CloseAtlas(player);
            if (id == "back" && session.FromMenu) OpenPersonalMenu(player);
        }
        else if (session.Guide.Navigate(id)) PaintAtlas(player);
        return true;
    }

    private void PaintAtlas(CCSPlayerController player)
    {
        var (guide, paint, _) = _atlases[player.SteamID];
        void Text(string id, string value) => paint.Text(_atlas, player, id, value);
        void Style(string id, string group, string value) => paint.Style(_atlas, player, id, group, value);
        void Icon(string id, FieldGuide.Entry? row)
        {
            Style(id, "art", row == null ? "" : row.Key == "" ? row.Id : "Icon_" + row.Key);
            Style(id, "color", row?.Quality.Length > 0 ? "Glyph_" + row.Quality : "");
        }
        Style("dialog", "tab", "Tab_" + guide.Kind);
        Style("dialog", "links", guide.CanBack ? "Following" : "");
        Text("gradeLabel", guide.Grade);
        Text("filterLabel", guide.Filter);
        Text("count", $"{guide.List.Length} 项    {guide.Page + 1} / {guide.Pages}");
        for (int n = 0; n < FieldGuide.Rows; n++)
        {
            var row = guide.List.ElementAtOrDefault(guide.Page * FieldGuide.Rows + n);
            Style("item" + n, "visible", row != null ? "Show" : "");
            Style("item" + n, "selected", row != null && row == guide.Selected ? "Chosen" : "");
            Text("name" + n, row?.Name ?? "");
            Icon("icon" + n, row);
        }
        var entry = guide.Selected;
        Text("title", entry?.Name ?? "没有匹配项");
        Text("caption", entry?.Caption ?? "切换分类或重新搜索");
        Icon("mainIcon", entry);
        Text("notes", entry == null ? "" : string.Join("\n", entry.Notes));
        Style("related", "on", entry?.Links.Length > 0 ? "Show" : "");
        for (int n = 0; n < 3; n++)
        {
            var level = entry?.Levels.ElementAtOrDefault(n);
            var body = level?.Detailed ?? (n == 0 && entry?.Levels.Length == 0 ? entry.Description : "");
            Text("levelText" + n, body);
            Text("levelTitle" + n, level == null ? "玩法规则" : $"等级 {n + 1}");
            Style("level" + n, "visible", body.Length == 0 ? "" : "Show");
        }
        _atlas.SetClass(player, "dialog", "Open", true);
    }
}
