using CaotaiCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaotaiCup.Gamemodes.Chaos;

// The production shared DLL predates the rename. Keep its audience colors and byte-safe splitting.
internal static class ChaosChat
{
    private static string Current(string line) => line.Replace("[草人杯]","[草台杯]",StringComparison.Ordinal);
    public static void Global(string text) {
        CaotaiCupChat.Send(text,CaotaiCupChatAudience.Global,line=>Server.PrintToChatAll(Current(line)));
        Console.WriteLine(Current(CaotaiCupChat.FormatConsoleMessage(text)));
    }
    public static void Reply(CCSPlayerController? player,string text) {
        if(player==null) Console.WriteLine(Current(CaotaiCupChat.FormatConsoleMessage(text)));
        else CaotaiCupChat.Send(text,CaotaiCupChatAudience.Private,line=>player.PrintToChat(Current(line)));
    }
}
