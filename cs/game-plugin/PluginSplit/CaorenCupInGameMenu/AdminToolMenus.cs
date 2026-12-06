using System.Net;
using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Features.InGameMenu;

public sealed partial class CaorenCupInGameMenuPlugin
{
    private const int AdminToolRows = 8;
    private readonly Dictionary<string, AdminToolSession> _adminToolSessions = new();

    private sealed class AdminToolPage(string title, IReadOnlyList<AdminToolOption> options)
    {
        public string Title { get; } = title;
        public IReadOnlyList<AdminToolOption> Options { get; } = options;
        public int Index { get; set; }
        public int PageCount => Math.Max(1, (Options.Count + AdminToolRows - 1) / AdminToolRows);
    }

    private sealed class AdminToolSession(AdminVoteView origin)
    {
        public AdminVoteView Origin { get; } = origin;
        public List<AdminToolPage> Path { get; } = [];
    }

    bool ICaorenCupAdminToolMenu.TryOpen(CCSPlayerController player, string title, IReadOnlyList<AdminToolOption> options)
    {
        var sid = player.SteamID.ToString();
        if (!_navigator.HasSession(sid) || !IsVoteAdministrator(player) || FirstRoundGuideOwnsInput(player)) return false;
        if (!_adminToolSessions.TryGetValue(sid, out var tool))
        {
            tool = new(_adminVoteViews.GetValueOrDefault(sid));
            _adminToolSessions.Add(sid, tool);
        }
        var page = new AdminToolPage(CleanAdminLabel(title), options);
        if (tool.Path.Count > 0 && tool.Path[^1].Title == page.Title)
        {
            page.Index = Math.Min(tool.Path[^1].Index, page.PageCount - 1);
            tool.Path[^1] = page;
        }
        else tool.Path.Add(page);
        SetAdminVoteView(player, AdminVoteView.AdminTool);
        RenderAdminTool(player, page);
        return true;
    }

    bool ICaorenCupAdminToolMenu.TryClose(CCSPlayerController player)
    {
        if (!_adminToolSessions.ContainsKey(player.SteamID.ToString())) return false;
        ClosePlayerMenu(player);
        return true;
    }

    bool ICaorenCupAdminToolMenu.TryReplace(CCSPlayerController player, IReadOnlyList<AdminToolOption> pending,
        IReadOnlyList<AdminToolOption> options)
    {
        var sid = player.SteamID.ToString();
        if (!_navigator.HasSession(sid) || !IsVoteAdministrator(player) ||
            _adminVoteViews.GetValueOrDefault(sid) != AdminVoteView.AdminTool ||
            !_adminToolSessions.TryGetValue(sid, out var tool) || tool.Path.Count == 0 ||
            !ReferenceEquals(tool.Path[^1].Options, pending)) return false;

        var page = new AdminToolPage(tool.Path[^1].Title, options);
        tool.Path[^1] = page;
        RenderAdminTool(player, page);
        return true;
    }

    private bool HandleAdminToolClick(CCSPlayerController player, string id)
    {
        var sid = player.SteamID.ToString();
        var view = _adminVoteViews.GetValueOrDefault(sid);
        if (view == AdminVoteView.Home)
        {
            AdminVoteView? group = id switch
            {
                "admin_players_open" => AdminVoteView.PlayerManagement,
                "admin_communications_open" => AdminVoteView.Communications,
                "admin_server_open" => AdminVoteView.ServerManagement,
                _ => null
            };
            if (group is { } selected)
            {
                SetAdminVoteView(player, selected);
                return true;
            }
        }
        var command = (view, id) switch
        {
            (AdminVoteView.PlayerManagement, "admin_select_player") => "css_cc_admin_navigate players",
            (AdminVoteView.PlayerManagement, "admin_view_penalties") => "css_cc_admin_navigate penalties",
            (AdminVoteView.ServerManagement, "admin_manage_server") => "css_cc_admin_navigate server",
            (AdminVoteView.Shortcuts, "admin_manage_equipment") => "css_cc_admin_navigate equipment",
            _ => null
        };
        if (command is not null)
        {
            ExecAsPlayer(sid, command);
            return true;
        }
        if (view != AdminVoteView.AdminTool || !_adminToolSessions.TryGetValue(sid, out var tool) || tool.Path.Count == 0)
            return false;
        var page = tool.Path[^1];
        if (id is "admin_tool_prev" or "admin_tool_next")
        {
            page.Index = Math.Clamp(page.Index + (id == "admin_tool_prev" ? -1 : 1), 0, page.PageCount - 1);
            RenderAdminTool(player, page);
            return true;
        }
        const string prefix = "admin_tool_row_";
        if (!id.StartsWith(prefix, StringComparison.Ordinal) || !int.TryParse(id.AsSpan(prefix.Length), out var row))
            return false;
        var selectedIndex = page.Index * AdminToolRows + row;
        if (row >= 0 && row < AdminToolRows && selectedIndex < page.Options.Count &&
            page.Options[selectedIndex] is { Disabled: false, Informational: false } option)
            option.Invoke(player);
        return true;
    }

    private void RenderAdminTool(CCSPlayerController player, AdminToolPage page)
    {
        _surface.SetVariable(player, "admin_tool_title", page.Title);
        _surface.SetVariable(player, "admin_tool_page", page.PageCount > 1 ? $"{page.Index + 1}/{page.PageCount} 页" : "");
        _surface.SetClass(player, "admin_tool_prev", "Hidden", page.Index == 0);
        _surface.SetClass(player, "admin_tool_next", "Hidden", page.Index + 1 >= page.PageCount);
        for (var row = 0; row < AdminToolRows; row++)
        {
            var option = page.Options.ElementAtOrDefault(page.Index * AdminToolRows + row);
            _surface.SetClass(player, "admin_tool_row_" + row, "Hidden", option is null);
            _surface.SetClass(player, "admin_tool_row_" + row, "AdminToolUnavailable", option is { Disabled: true, Informational: false });
            _surface.SetClass(player, "admin_tool_row_" + row, "AdminToolInformational", option?.Informational == true);
            _surface.SetVariable(player, "admin_tool_label_" + row,
                option is null ? "" : CleanAdminLabel(option.Label) +
                    (option is { Disabled: true, Informational: false } ? "（不可用）" : ""));
        }
    }

    private void BackFromAdminTool(CCSPlayerController player)
    {
        var sid = player.SteamID.ToString();
        if (!_adminToolSessions.TryGetValue(sid, out var tool) || tool.Path.Count == 0)
        {
            SetAdminVoteView(player, AdminVoteView.Home);
            return;
        }
        tool.Path.RemoveAt(tool.Path.Count - 1);
        if (tool.Path.Count == 0)
        {
            if (tool.Origin == AdminVoteView.Shortcuts) OpenEquipmentCategory(player);
            else SetAdminVoteView(player, tool.Origin);
            return;
        }
        RenderAdminNavigation(player);
        RenderAdminTool(player, tool.Path[^1]);
    }

    private static string CleanAdminLabel(string text) =>
        new string(WebUtility.HtmlDecode(text).Where(character => !char.IsControl(character)).ToArray());
}
