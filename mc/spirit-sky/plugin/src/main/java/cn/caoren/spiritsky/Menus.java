package cn.caoren.spiritsky;
import java.util.*;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.*;
import org.bukkit.entity.Player;
import org.bukkit.inventory.*;
import org.bukkit.inventory.meta.ItemMeta;
final class Menus {
    final Game g;
    java.util.function.Consumer<Player> returnToMenu;
    Menus(Game g){
        this.g=g;
    }
    static final class Holder implements InventoryHolder {
        Inventory inventory;
        final UUID owner;
        final Map<Integer,String> actions=new HashMap<>();
        Holder(UUID owner){
            this.owner=owner;
        }
        public Inventory getInventory(){
            return inventory;
        }
    }
    void button(Holder h,int slot,Material type,String title,String action,String... lore){
        ItemStack i=new ItemStack(type);
        ItemMeta meta=i.getItemMeta();
        meta.itemName(Component.text(title,action==null?NamedTextColor.GRAY:NamedTextColor.GREEN));
        meta.addItemFlags(org.bukkit.inventory.ItemFlag.HIDE_ATTRIBUTES);
        meta.lore(Arrays.stream(lore).map(s->Component.text(s,NamedTextColor.GRAY)).toList());
        i.setItemMeta(meta);
        h.inventory.setItem(slot,i);
        if(action!=null)h.actions.put(slot,action);
    }
    static String roleName(Rules.Role role) {
        return switch (role) {
            case DIRECTOR -> "驾驶员";
            case ARCHOR -> "弓箭手";
            case WITCH -> "药剂师";
            case DEFENDER -> "防守员";
            case BERSERKER -> "狂战士";
        };
    }

    void refreshWaiting(Player actor) {
        if (returnToMenu == null || g.state != Rules.State.LOBBY || g.plugin.switching()) return;
        for (Player other : g.map.world.getPlayers()) {
            if (other != actor && other.getOpenInventory().getTopInventory().getHolder() instanceof Holder h) {
                h.inventory.clear();
                h.actions.clear();
                waiting(other, h, g.member(other));
            }
        }
    }

    private void waiting(Player p, Holder h, Member m) {
        boolean spectating = m != null && m.observer;
        for (Rules.Side side : Rules.Side.values()) {
            String label = side == Rules.Side.RED ? "红队" : "蓝队";
            boolean selected = m != null && m.side == side;
            long count = g.members.values().stream().filter(other ->
                    !other.observer && !other.away && other.side == side).count();
            String action = selected || count >= 4 ? null : "team " + side.name();
            String title = selected ? "你在" + label : count >= 4 ? label + "已满" : "加入" + label;
            button(h, side == Rules.Side.RED ? 10 : 12, side == Rules.Side.RED ? Material.RED_WOOL : Material.BLUE_WOOL,
                    title + "（" + count + "/4）", action, m != null && m.role != null && !selected
                            ? "换队后需要重新选择职业和准备" : g.testMode
                            ? "少人数测试不要求驾驶员，每队最多 2 名防守员"
                            : "每队 1 名驾驶员，最多 2 名防守员");
        }
        if (spectating) {
            button(h, 16, Material.ENDER_EYE, "观战中，选择队伍即可参赛", null);
        } else {
            button(h, 16, Material.ENDER_EYE, "自由观战", "spectate",
                    "退出当前队伍，开局前还可以重新选队");
        }
        if (m != null && m.side != null && !spectating) {
            Material[] icons = {Material.COMPASS, Material.BOW, Material.BREWING_STAND, Material.BEACON, Material.STONE_SWORD};
            String[] tips = {"驾驶恶魂，支援推进", "从远处用弓箭攻击", "投掷治疗、抗性和速度药水", "部署哨站，保护队友", "使用力量药水与剑、矛突击"};
            for (Rules.Role role : Rules.Role.values()) {
                boolean selected = m.role == role;
                long used = g.members.values().stream().filter(other -> !other.observer && !other.away
                        && other.side == m.side && other.role == role && other != m).count();
                boolean full = role == Rules.Role.DIRECTOR && used >= 1 || role == Rules.Role.DEFENDER && used >= 2;
                button(h, 19 + role.ordinal(), icons[role.ordinal()],
                        roleName(role) + (selected ? "（已选）" : full ? "（已满）" : ""),
                        selected || full ? null : "class " + role.name(), tips[role.ordinal()]);
            }
            if (m.role != null) {
                button(h, 31, m.ready ? Material.LIME_DYE : Material.LIGHT_GRAY_DYE,
                        m.ready ? "已准备，点击取消" : "未准备，点击准备", "ready");
            }
        }
        button(h, 49, Material.ARROW, "返回玩家菜单", "return");
        if (p.getOpenInventory().getTopInventory().getHolder() != h) p.openInventory(h.inventory);
    }

    private void switchSeat(Player p, Member m, boolean spectator) {
        if (m == null || m.away) {
            g.join(p, spectator);
        } else if (m.observer != spectator) {
            g.plugin.rosterChanged(p);
            m.side = null;
            m.role = null;
            m.observer = spectator;
            g.cancelCountdown();
            g.lobby(m);
            open(p);
        }
        if (spectator && p.getGameMode() == GameMode.SPECTATOR) {
            p.sendMessage(g.plugin.commonNotice("已切为观战。开局前点击这里重新选队参赛。", NamedTextColor.GREEN)
                    .clickEvent(net.kyori.adventure.text.event.ClickEvent.runCommand("/sss")));
        }
    }

    void open(Player p){
        Holder h=new Holder(p.getUniqueId());
        h.inventory=Bukkit.createInventory(h,54,Component.text(g.testMode?"灵空战锋（少人数测试）":"灵空战锋",NamedTextColor.GREEN));
        Member m=g.members.get(p.getUniqueId());
        if (returnToMenu != null && g.state == Rules.State.LOBBY) {
            waiting(p, h, m);
            return;
        }
        if(m==null||m.away){
            if (g.running()) {
                if (m != null && !m.observer) button(h,11,Material.IRON_SWORD,"回到对局","join");
                else button(h,15,Material.ENDER_EYE,"旁观本局","spectate");
            } else if (g.state != Rules.State.ENDING) {
                button(h,11,Material.IRON_SWORD,"加入准备区","join");
                button(h,15,Material.ENDER_EYE,"自由观战","spectate");
            }
        }
        else{
            String small = g.plugin.autoStart() ? "少人数测试，至少 1 人，全员准备" : "少人数测试至少需要 1 人，由管理员开局";
            button(h,0,Material.BOOK,"规则与操作","help",g.testMode?small:"4 对 4，摧毁敌方基地获胜",
                    g.testMode?"允许空队，没有驾驶员时恶魂悬停":"每队 1 名驾驶员，最多 2 名防守员",
                    "用移动键和视角驾驶，跳跃上升，潜行离开","基地补给：脱战 7 秒后停留 3 秒");
            if(!g.running()&&g.state!=Rules.State.ENDING&&!m.observer){
                button(h,10,Material.RED_WOOL,"红队","team RED");
                button(h,12,Material.BLUE_WOOL,"蓝队","team BLUE");
                int i=19;
                Material[] icons={
                    Material.COMPASS,Material.BOW,Material.BREWING_STAND,Material.BEACON,Material.STONE_SWORD
                }
                ;
                for(Rules.Role role:Rules.Role.values())button(h,i++,icons[role.ordinal()],roleName(role)+(m.role==role?"（已选）":""),"class "+role.name());
                button(h,31,m.ready?Material.LIME_DYE:Material.GRAY_DYE,m.ready?"取消准备":"准备","ready");
            }
            if(g.running()&&!m.observer){
                Member pilot = g.fleet.director(m.side);
                boolean vacant = pilot == null ? g.fleet.retired.contains(m.side)
                        : pilot.observer || pilot.away || pilot.player() == null || !pilot.player().isOnline();
                if (m.active() && vacant && !g.fleet.substitutes.containsKey(m.side)) {
                    button(h,10,Material.COMPASS,"自愿接任离线驾驶员","accept");
                }
                if(g.fleet.authorized(m)){
                    var ship = g.fleet.ships.get(m.side);
                    if (ship != null && ship.recalling) {
                        button(h,20,Material.BARRIER,"取消召回","cancel-recall");
                    } else if (ship != null && m.active() && ship.entity != null && p.getVehicle() != ship.entity) {
                        button(h,19,Material.GHAST_TEAR,"召回快乐恶魂","recall");
                    }
                    boolean home = ship != null && ship.respawn.equals("BASE");
                    button(h, 28, Material.RESPAWN_ANCHOR, "重生点：己方基地" + (home ? "（已选）" : ""),
                            home ? null : "spawn BASE");
                    int i=29;
                    for(String slot:g.map.slots.keySet()){
                        Combat.Building b=g.combat.buildings.get(slot);
                        if (b == null || b.side != m.side) continue;
                        boolean chosen = ship != null && ship.respawn.equals(slot);
                        button(h, i++, Material.BEACON, "重生点：哨站 " + slot + (chosen ? "（已选）" : ""),
                                chosen ? null : "spawn " + slot, "哨站被毁或仍在交战时改回基地");
                    }
                }
            }
            if (returnToMenu != null) button(h,49,Material.ARROW,"返回玩家菜单","return");
            else button(h,49,Material.OAK_DOOR,"离开并恢复原物品","leave",g.running() ? (g.plugin.networked() ? "确认退出将失去本局资格" : "参赛者离开按掉线规则等待复活") : "返回加入前的位置和状态");
        }
        p.openInventory(h.inventory);
    }
    void click(Player p,Holder h,int slot){
        if(!h.owner.equals(p.getUniqueId()))return;
        String action=h.actions.get(slot);
        if(action==null)return;
        if (returnToMenu == null) {
            dispatch(p,action.split(" "));
            return;
        }
        var before = g.state;
        Bukkit.getScheduler().runTask(g.plugin, () -> {
            if (!p.isOnline() || g.plugin.switching() || p.getOpenInventory().getTopInventory().getHolder() != h) return;
            if (before != g.state || action.equals("return")) {
                returnToMenu.accept(p);
                return;
            }
            dispatch(p, action.split(" "));
        });
    }
    void dispatch(Player p,String[] a){
        String command=a.length==0?"menu":a[0].toLowerCase(Locale.ROOT);
        Member m=g.members.get(p.getUniqueId());
        try{
            switch(command){
                case "join", "spectate" -> {
                    boolean observer = command.equals("spectate");
                    if (returnToMenu != null && g.state == Rules.State.LOBBY) {
                        switchSeat(p, m, observer);
                        refreshWaiting(p);
                    }
                    else g.join(p, observer);
                }
                case "leave" -> {
                    g.plugin.leave(p);
                    refreshWaiting(p);
                }
                case "team"->{
                    if (a.length > 1) {
                        var side = Rules.Side.valueOf(a[1].toUpperCase(Locale.ROOT));
                        if (returnToMenu != null && g.state == Rules.State.LOBBY) {
                            if (m != null && m.side == side) return;
                            long count = g.members.values().stream().filter(other ->
                                    !other.observer && !other.away && other.side == side).count();
                            if (count >= 4) {
                                p.sendMessage(g.plugin.commonNotice("这队已经满员，请选另一队。", NamedTextColor.GREEN));
                                open(p);
                                return;
                            }
                            if (m == null || m.away || m.observer) switchSeat(p, m, false);
                        }
                        g.selectTeam(p, side);
                        refreshWaiting(p);
                    }
                }
                case "class"->{
                    if (a.length > 1) {
                        g.selectRole(p, Rules.Role.valueOf(a[1].toUpperCase(Locale.ROOT)));
                        refreshWaiting(p);
                    }
                }
                case "ready"->g.ready(p);
                case "accept"->{
                    g.fleet.accept(m);
                    open(p);
                }
                case "recall","cancel-recall"->{
                    g.fleet.recall(m,command.equals("cancel-recall"));
                    p.closeInventory();
                }
                case "spawn"->{
                    if(a.length>1)g.fleet.selectRespawn(m,a[1].toUpperCase(Locale.ROOT));
                    p.closeInventory();
                }
                case "help"->g.tell(p,g.plugin.message("help","4v4 摧毁基地获胜；职业物品自动补充。恶魂用 WASD、视角和空格驾驶，潜行下乘；哨站对准槽位使用道具。无兵时玩家拆建筑伤害大幅降低。"));
                default->open(p);
            }
        }
        catch(IllegalArgumentException ex){
            g.tell(p,"参数无效，请在游戏菜单中选择。");
        }
    }
}
