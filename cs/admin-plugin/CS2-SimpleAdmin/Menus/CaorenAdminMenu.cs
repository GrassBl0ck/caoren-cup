using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Menu;

namespace CS2_SimpleAdmin.Menus;

// Use the shared Panorama frame while navigating /ca; preserve a native menu for standalone commands.
internal sealed class CaorenAdminMenu(string title) : BaseMenu(title)
{
    public override void Open(CCSPlayerController player)
    {
        var options = MenuOptions.Select(option =>
            new AdminToolOption(option.Text, option.Disabled, caller => option.OnSelect(caller, option))).ToArray();
        if (CaorenCupAdminToolMenuAccess.TryGet()?.TryOpen(player, Title, options) == true) return;

        BaseMenu native = CS2_SimpleAdmin.Instance.Config.MenuConfigs.MenuType.ToLowerInvariant() switch
        {
            "center" or "dynamic" => new CenterHtmlMenu(Title, CS2_SimpleAdmin.Instance),
            "console" => new ConsoleMenu(Title),
            _ => new ChatMenu(Title)
        };
        native.ExitButton = ExitButton;
        native.PostSelectAction = PostSelectAction;
        foreach (var option in MenuOptions) native.AddMenuOption(option.Text, option.OnSelect, option.Disabled);
        native.Open(player);
    }
}
