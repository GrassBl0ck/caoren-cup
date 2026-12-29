package cn.caotaicup.legacy;

import cn.caotaicup.core.CaotaiCupCore;
import cn.caotaicup.core.ChatIcon;
import cn.caotaicup.players.CaotaiCupPlayers;
import cn.caotaicup.players.SnapshotStore;
import com.caoren.crossera.core.CombatProfile;
import com.caoren.crossera.core.CombatService;
import com.caoren.crossera.core.PlayerRef;
import java.io.IOException;
import java.util.HashMap;
import java.util.Map;
import java.util.UUID;
import net.kyori.adventure.inventory.Book;
import net.kyori.adventure.text.Component;
import net.kyori.adventure.text.format.NamedTextColor;
import org.bukkit.Bukkit;
import org.bukkit.GameMode;
import org.bukkit.Location;
import org.bukkit.Material;
import org.bukkit.entity.Husk;
import org.bukkit.entity.Player;
import org.bukkit.event.EventHandler;
import org.bukkit.event.EventPriority;
import org.bukkit.event.entity.EntityDamageByEntityEvent;
import org.bukkit.event.entity.EntityDamageEvent;
import org.bukkit.event.entity.FoodLevelChangeEvent;
import org.bukkit.event.inventory.InventoryClickEvent;
import org.bukkit.event.inventory.InventoryDragEvent;
import org.bukkit.event.player.PlayerDropItemEvent;
import org.bukkit.event.player.PlayerInteractEvent;
import org.bukkit.event.player.PlayerInteractEntityEvent;
import org.bukkit.event.player.PlayerJoinEvent;
import org.bukkit.event.player.PlayerMoveEvent;
import org.bukkit.event.player.PlayerQuitEvent;
import org.bukkit.event.player.PlayerSwapHandItemsEvent;
import org.bukkit.inventory.EquipmentSlot;
import org.bukkit.inventory.ItemStack;
import org.bukkit.permissions.PermissionAttachment;

public final class CrossAge extends LegacyEntry {
    private static final String MANAGE = "caotaicup.manage.match";
    private final Map<UUID,PermissionAttachment> administrators = new HashMap<>();
    private final java.util.Set<UUID> inside = new java.util.HashSet<>();
    private CombatService combat;
    private SnapshotStore snapshots;
    private Location centre;
    private Husk dummy;

    @Override protected void prepare() {
        combat = Bukkit.getServicesManager().load(CombatService.class);
        if (combat == null) throw new IllegalStateException("跨时代战斗服务未注册");
        combat.validateStartup();
        var world = Bukkit.getWorlds().getFirst();
        CaotaiCupCore.configureMinigame(world);
        centre = new Location(world, .5, 200, .5);
        if (world.getBlockAt(0,199,0).getType() != Material.STONE) {
            throw new IllegalStateException("未找到原有的石质演武台");
        }
        world.setSpawnLocation(centre);
        world.setGameRule(org.bukkit.GameRules.RESPAWN_RADIUS, 0);
        try {
            snapshots = getPlugin(CaotaiCupPlayers.class).open("crossage");
        } catch (IOException failure) {
            throw new IllegalStateException(failure);
        }
        Bukkit.getScheduler().runTaskTimer(this, this::practiceTarget, 20, 20);
    }

    private void practiceTarget() {
        if (inside.size() != 1 || menu.switching()) {
            removeDummy();
        } else if (dummy == null || !dummy.isValid()) {
            dummy = centre.getWorld().spawn(centre.clone().add(0,0,3), Husk.class, mob -> {
                mob.setAI(false);
                mob.setSilent(true);
                mob.setPersistent(false);
                mob.setCanPickupItems(false);
                mob.setRemoveWhenFarAway(false);
                mob.customName(Component.text("试刀木人", NamedTextColor.GOLD));
                mob.setCustomNameVisible(true);
            });
        } else if (dummy.getY() < 198 || dummy.getLocation().distanceSquared(centre) > 95) {
            dummy.teleport(centre.clone().add(0,0,3));
        }
    }

    private void removeDummy() {
        if (dummy != null) dummy.remove();
        dummy = null;
    }

    private static PlayerRef ref(Player p) {
        return new PlayerRef(p.getUniqueId(),p.getWorld().getUID(),p.getWorld().getName());
    }

    private static void tell(Player p, String text) {
        p.sendMessage(ChatIcon.CROSSAGE.line(NamedTextColor.GREEN, text));
    }

    private void profile(Player p, CombatProfile choice) {
        if (!inside.contains(p.getUniqueId())) return;
        if (!p.hasPermission(MANAGE)) {
            CaotaiCupCore.commonReply(p, "你没有切换近战方式的权限。");
            return;
        }
        try {
            var applied = combat.select(ref(p),choice);
            if (!applied.verifiedModules()) {
                tell(p, "近战规则未完全生效，请用 /cecombat status " + p.getName() + " 检查。");
                return;
            }
            tell(p, choice == CombatProfile.OLD ? "已切换到旧版连点近战。" : "已切换到现代蓄力近战。");
        } catch (RuntimeException error) {
            tell(p, "切换失败，请用 /cecombat status " + p.getName() + " 核对。");
            getLogger().warning("[草台杯] " + error.getMessage());
        }
    }

    private String currentRule(Player player) {
        try {
            var current = combat.profile(ref(player));
            if (!current.verifiedModules()) return "近战规则未完全生效";
            return current.profile() == CombatProfile.OLD
                    ? "旧版连点近战" : "现代蓄力近战";
        } catch (RuntimeException error) {
            getLogger().warning("[草台杯] 读取近战方式失败：" + error.getMessage());
            return "暂时无法读取近战方式";
        }
    }

    @Override protected void open(Player player) {
        if (!inside.contains(player.getUniqueId()) || menu.switching()) return;
        Page page = new Page(player, "跨时代近战练习");
        String rule = currentRule(player);
        page.button(24, Material.WRITTEN_BOOK, "练习说明", () -> {
            if (!inside.contains(player.getUniqueId())) return;
            player.openBook(Book.book(Component.text("跨时代近战练习"), Component.text("草台杯"), java.util.List.of(
                    Component.text("我的近战方式\n" + currentRule(player) + "\n\n"
                            + "独自在场时，用剑或斧击打木人。朋友进场后，木人会让出擂台，换你们对练。"),
                    Component.text("旧版连点近战\n连续出剑，不用等待蓄力。\n\n"
                            + "现代蓄力近战\n等攻击条回满再出手，才能打出全额伤害。"),
                    Component.text("自由练习\n\n掉下擂台或被击败都会回到台上，随时可以继续练习。这里不按击败次数决胜。"))));
        }, "当前：" + rule);
        if (player.hasPermission(MANAGE)) {
            page.button(40, Material.COMPARATOR, "切换我的近战方式", () -> selectRule(player));
        }
        page.show();
    }

    private void selectRule(Player player) {
        if (!inside.contains(player.getUniqueId())) return;
        if (!player.hasPermission(MANAGE)) {
            CaotaiCupCore.commonReply(player, "你没有切换近战方式的权限。");
            return;
        }
        Page page = new Page(player, "选择自己的近战方式");
        String current = currentRule(player);
        choice(page, player, 21, Material.IRON_SWORD, CombatProfile.OLD, "旧版连点近战", current);
        choice(page, player, 23, Material.IRON_AXE, CombatProfile.MODERN, "现代蓄力近战", current);
        page.button(49, Material.ARROW, "返回练习菜单", () -> open(player));
        page.display();
    }

    private void choice(Page page, Player player, int slot, Material item, CombatProfile profile,
                        String label, String current) {
        if (label.equals(current)) page.info(slot, item, "正在使用：" + label);
        else page.button(slot, item, "切换到" + label, () -> profile(player, profile));
    }

    private static ItemStack practiceWeapon(Material material) {
        var item = new ItemStack(material);
        item.editMeta(meta -> {
            meta.setUnbreakable(true);
            meta.addItemFlags(org.bukkit.inventory.ItemFlag.HIDE_UNBREAKABLE);
        });
        return item;
    }

    private void equip(Player player) {
        player.setGameMode(GameMode.ADVENTURE);
        player.setVelocity(new org.bukkit.util.Vector());
        player.setFallDistance(0);
        player.setHealth(20);
        player.setFoodLevel(20);
        var inv = player.getInventory();
        inv.clear();
        inv.setItem(0, practiceWeapon(Material.IRON_SWORD));
        inv.setItem(1, practiceWeapon(Material.IRON_AXE));
        ItemStack compass = new ItemStack(Material.COMPASS);
        compass.editMeta(m -> m.itemName(Component.text("右键打开练习菜单", NamedTextColor.AQUA)));
        inv.setItem(8,compass);
        inv.setHeldItemSlot(0);
    }

    @EventHandler public void join(PlayerJoinEvent event) {
        Player p = event.getPlayer();
        try {
            snapshots.restore(p);
            snapshots.capture(p);
            inside.add(p.getUniqueId());
            if (!p.teleport(centre)) throw new IOException("演武台传送失败");
            equip(p);
            if (p.hasPermission(MANAGE)) {
                administrators.put(p.getUniqueId(),p.addAttachment(this,"cross-era.combat.admin",true));
            }
            practiceTarget();
            p.sendActionBar(Component.text(inside.size() == 1
                    ? "拿剑或斧击打木人，朋友进场后可以对练。" : "和朋友自由对练，被击败后可以继续。"));
        } catch (IOException | RuntimeException error) {
            getLogger().warning("[草台杯] 进入演武台失败：" + error.getMessage());
            p.kick(Component.text("未能安全进入跨时代练习场"));
        }
    }

    @EventHandler(priority=EventPriority.HIGHEST, ignoreCancelled=true)
    public void hurt(EntityDamageEvent event) {
        if (event.getEntity()==dummy) {
            double damage = event.getFinalDamage();
            boolean down = damage >= dummy.getHealth();
            if (event instanceof EntityDamageByEntityEvent hit && hit.getDamager() instanceof Player attacker) {
                String text = String.format(java.util.Locale.ROOT, "伤害 %.1f", damage);
                text += down ? "    木人已重置" : "    木人剩余 " + (int) Math.ceil(dummy.getHealth() - damage) + " 生命";
                attacker.sendActionBar(Component.text(text, NamedTextColor.GOLD));
            }
            if (down) {
                event.setCancelled(true);
                dummy.setHealth(20);
                dummy.teleport(centre.clone().add(0,0,3));
            }
        } else if(event.getEntity() instanceof Player p && inside.contains(p.getUniqueId()) && event.getFinalDamage()>=p.getHealth()) {
            event.setCancelled(true);
            p.teleport(centre);
            equip(p);
            p.sendActionBar(Component.text("已回到擂台，可以继续对练", NamedTextColor.AQUA));
            if (event instanceof EntityDamageByEntityEvent hit && hit.getDamager() instanceof Player attacker) {
                attacker.sendActionBar(Component.text("击倒了 " + p.getName(), NamedTextColor.GOLD));
            }
        }
    }

    @EventHandler public void fall(PlayerMoveEvent event) {
        if (!event.hasChangedPosition() || event.getTo().getY()>=196) return;
        Player p = event.getPlayer();
        if (!inside.contains(p.getUniqueId())) return;
        event.setTo(centre.clone());
        p.setFallDistance(0);
        p.setVelocity(new org.bukkit.util.Vector());
    }

    @EventHandler public void interact(PlayerInteractEvent event) {
        if (event.getHand()==EquipmentSlot.HAND && event.getAction().isRightClick() && event.getMaterial()==Material.COMPASS) {
            event.setCancelled(true);
            open(event.getPlayer());
        }
    }

    @EventHandler public void target(PlayerInteractEntityEvent event) {
        Player player = event.getPlayer();
        if (event.getHand() == EquipmentSlot.HAND && player.getInventory().getItemInMainHand().getType() == Material.COMPASS) {
            event.setCancelled(true);
            open(player);
        }
    }

    @EventHandler public void lock(InventoryClickEvent e) {e.setCancelled(true);}
    @EventHandler public void lock(InventoryDragEvent e) {e.setCancelled(true);}
    @EventHandler public void lock(PlayerDropItemEvent e) {e.setCancelled(true);}
    @EventHandler public void lock(PlayerSwapHandItemsEvent e) {e.setCancelled(true);}
    @EventHandler public void lock(FoodLevelChangeEvent e) {e.setCancelled(true);}

    @Override protected boolean needsConfirmation(Player player) {return false;}
    @EventHandler public void quit(PlayerQuitEvent event) {restore(event.getPlayer());}
    private void restore(Player p) {
        if (!inside.remove(p.getUniqueId())) return;
        var permission = administrators.remove(p.getUniqueId());
        if (permission!=null) permission.remove();
        try { snapshots.restore(p); }
        catch (IOException | RuntimeException e) { getLogger().warning("[草台杯] 保留恢复记录：" + e.getMessage()); }
    }

    @Override protected void cleanup() {
        removeDummy();
        Bukkit.getOnlinePlayers().forEach(this::restore);
    }
}
