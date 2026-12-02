using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Chaos;

// The production shared DLL predates the rename. Keep its audience colors and byte-safe splitting.
internal static class ChaosChat
{
    private static string Current(string line) => line.Replace("[草人杯]","[草台杯]",StringComparison.Ordinal);
    public static void Global(string text) {
        CaorenCupChat.Send(text,CaorenCupChatAudience.Global,line=>Server.PrintToChatAll(Current(line)));
        Console.WriteLine(Current(CaorenCupChat.FormatConsoleMessage(text)));
    }
    public static void Reply(CCSPlayerController? player,string text) {
        if(player==null) Console.WriteLine(Current(CaorenCupChat.FormatConsoleMessage(text)));
        else CaorenCupChat.Send(text,CaorenCupChatAudience.Private,line=>player.PrintToChat(Current(line)));
    }
}
