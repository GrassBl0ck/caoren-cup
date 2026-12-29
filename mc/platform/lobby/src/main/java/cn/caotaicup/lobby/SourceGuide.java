package cn.caotaicup.lobby;

import cn.caotaicup.menu.ArcadeCatalog;
import java.util.ArrayList;
import java.util.List;
import net.kyori.adventure.inventory.Book;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.event.ClickEvent;
import net.kyori.adventure.text.format.NamedTextColor;

final class SourceGuide {
    private SourceGuide() {}

    static Book book(List<ArcadeCatalog.Game> games) {
        var pages = new ArrayList<Component>();
        pages.add(Component.text("草台杯 MC\n源码与许可\n\n", NamedTextColor.DARK_AQUA)
                .append(Component.text("获取对应源码\n\n", NamedTextColor.BLUE)
                        .clickEvent(ClickEvent.openUrl("https://caorencup.icu/source#mc")))
                .append(Component.text("GitHub 仓库\n\n", NamedTextColor.BLUE)
                        .clickEvent(ClickEvent.openUrl("https://github.com/GrassBl0ck/caoren-cup")))
                .append(Component.text("随时输入\n/ccsource\n\n翻页查看各项许可", NamedTextColor.BLACK)));
        pages.add(Component.text("基础组件\n\n平台、代理、大厅\n和公共接口\nMPL-2.0\n\n通用工具与模板\nGPL-3.0-only\n\n地图、音乐等素材\n按各自来源授权。"));
        pages.add(Component.text("公开玩法 1 / 2\nAGPL-3.0-only\n\n起床战争（经典、复古）\n坐垫战争（回合、即时）\n灵空战锋\n跨时代 PvP 自研部分\n地形武器\n爆破球\n连锁爆破"));
        pages.add(Component.text("公开玩法 2 / 2\nAGPL-3.0-only\n\n引力战争\n重力竞技场\n飞钩大乱斗\n有生命的灾难\n弹射竞技\n方块吞噬者"));
        pages.add(Component.text("私有玩法\n\n鹅鸭杀\n别出声\n\n暂不公开，保留权利。\n\n第三方组件\nOldCombatMechanics\nMPL-2.0"));
        pages.add(Component.text("第三方小游戏合集\n\n原作 wifi_left\nCC BY-NC-SA 4.0\n及作者附加条款。\n地图及其部分不得\n销售。详情见大厅\n制作名单与原地图\n许可文件。"));
        var names = games.stream().filter(g -> g.quickplay() > 0).map(ArcadeCatalog.Game::name).toList();
        for (int i = 0; i < names.size(); i += 5) {
            pages.add(Component.text("合集 · 原作许可\nCC BY-NC-SA 4.0\n及作者附加条款\n\n"
                    + String.join("\n", names.subList(i, Math.min(i + 5, names.size())))));
        }
        return Book.book(Component.text("源码与许可"), Component.text("草台杯"), pages.toArray(Component[]::new));
    }
}
