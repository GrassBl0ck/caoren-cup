package cn.caotaicup.players;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Base64;
import java.util.List;
import java.util.UUID;
import org.bukkit.GameMode;
import org.bukkit.Location;
import org.bukkit.attribute.Attribute;
import org.bukkit.configuration.InvalidConfigurationException;
import org.bukkit.configuration.file.YamlConfiguration;
import org.bukkit.entity.Player;
import org.bukkit.inventory.ItemStack;
import org.bukkit.potion.PotionEffect;
import org.bukkit.util.Vector;

/** Write a complete replacement, including the personal ender chest; the cursor must be empty. */
public final class PlayerState {
    private final YamlConfiguration data;

    private PlayerState(YamlConfiguration data) {
        this.data = data;
    }

    private static String pack(ItemStack[] contents) {
        return Base64.getEncoder().encodeToString(ItemStack.serializeItemsAsBytes(contents));
    }

    private ItemStack[] unpack(String key, int size) throws IOException {
        byte[] bytes = Base64.getDecoder().decode(data.getString(key, ""));
        ItemStack[] contents = ItemStack.deserializeItemsFromBytes(bytes);
        if (contents.length != size) throw new IOException("快照栏位数量不匹配：" + key);
        return contents;
    }

    public static PlayerState capture(Player player) throws IOException {
        if (player.isDead() || !player.getItemOnCursor().isEmpty()) {
            throw new IOException("请先复活并将鼠标上的物品放回背包");
        }
        var data = new YamlConfiguration();
        data.set("schema", 1);
        data.set("uuid", player.getUniqueId().toString());
        data.set("inventory", pack(player.getInventory().getContents()));
        data.set("ender", pack(player.getEnderChest().getContents()));
        data.set("held", player.getInventory().getHeldItemSlot());
        data.set("location", player.getLocation());
        data.set("compass", player.getCompassTarget());
        data.set("velocity", player.getVelocity());
        data.set("mode", player.getGameMode().name());
        data.set("maxHealth", player.getAttribute(Attribute.MAX_HEALTH).getBaseValue());
        data.set("health", player.getHealth());
        data.set("absorption", player.getAbsorptionAmount());
        data.set("food", player.getFoodLevel());
        data.set("saturation", player.getSaturation());
        data.set("exhaustion", player.getExhaustion());
        data.set("level", player.getLevel());
        data.set("exp", player.getExp());
        data.set("total", player.getTotalExperience());
        data.set("flight", player.getAllowFlight());
        data.set("flying", player.isFlying());
        data.set("invulnerable", player.isMarkedInvulnerable());
        data.set("collidable", player.isCollidable());
        data.set("gravity", player.hasGravity());
        data.set("fall", player.getFallDistance());
        data.set("fire", player.getFireTicks());
        data.set("freeze", player.getFreezeTicks());
        data.set("air", player.getRemainingAir());
        data.set("effects", new ArrayList<>(player.getActivePotionEffects()));
        return new PlayerState(data);
    }

    byte[] encode() {
        return data.saveToString().getBytes(StandardCharsets.UTF_8);
    }

    static PlayerState decode(byte[] bytes, UUID owner) throws IOException {
        var data = new YamlConfiguration();
        try {
            data.loadFromString(new String(bytes, StandardCharsets.UTF_8));
        } catch (InvalidConfigurationException error) {
            throw new IOException("快照内容损坏", error);
        }
        if (data.getInt("schema") != 1 || !owner.toString().equals(data.getString("uuid"))) {
            throw new IOException("玩家或快照版本不匹配");
        }
        return new PlayerState(data);
    }

    public Location location() throws IOException {
        Location location = data.getLocation("location");
        if (location == null || location.getWorld() == null) throw new IOException("恢复世界不可用");
        return location.clone();
    }

    public void apply(Player player, Location target) throws IOException {
        if (!player.getUniqueId().toString().equals(data.getString("uuid"))
                || !location().getWorld().equals(target.getWorld())) {
            throw new IOException("恢复对象不匹配");
        }
        var inventory = player.getInventory();
        ItemStack[] items = unpack("inventory", inventory.getSize());
        ItemStack[] ender = unpack("ender", player.getEnderChest().getSize());
        GameMode mode = GameMode.valueOf(data.getString("mode", ""));
        Vector velocity = data.getVector("velocity");
        if (velocity == null || !data.isList("effects")) throw new IOException("快照字段不完整");
        var effects = new ArrayList<PotionEffect>();
        for (Object effect : data.getList("effects", List.of())) {
            if (!(effect instanceof PotionEffect potion)) throw new IOException("药水效果损坏");
            effects.add(potion);
        }
        player.closeInventory();
        player.leaveVehicle();
        if (!player.teleport(target)) throw new IOException("恢复位置传送被拒绝");
        inventory.setContents(items);
        player.getEnderChest().setContents(ender);
        player.setItemOnCursor(null);
        inventory.setHeldItemSlot(data.getInt("held"));
        player.setGameMode(mode);
        player.getActivePotionEffects().forEach(effect -> player.removePotionEffect(effect.getType()));
        effects.forEach(player::addPotionEffect);
        player.getAttribute(Attribute.MAX_HEALTH).setBaseValue(data.getDouble("maxHealth"));
        player.setHealth(Math.min(data.getDouble("health"), player.getAttribute(Attribute.MAX_HEALTH).getValue()));
        player.setAbsorptionAmount(data.getDouble("absorption"));
        player.setFoodLevel(data.getInt("food"));
        player.setSaturation((float) data.getDouble("saturation"));
        player.setExhaustion((float) data.getDouble("exhaustion"));
        player.setLevel(data.getInt("level"));
        player.setExp((float) data.getDouble("exp"));
        player.setTotalExperience(data.getInt("total"));
        player.setAllowFlight(data.getBoolean("flight"));
        player.setFlying(data.getBoolean("flying"));
        player.setInvulnerable(data.getBoolean("invulnerable"));
        player.setCollidable(data.getBoolean("collidable"));
        player.setGravity(data.getBoolean("gravity"));
        player.setVelocity(velocity);
        player.setFallDistance((float) data.getDouble("fall"));
        player.setFireTicks(data.getInt("fire"));
        player.setFreezeTicks(data.getInt("freeze"));
        player.setRemainingAir(data.getInt("air"));
        Location compass = data.getLocation("compass");
        if (compass != null) player.setCompassTarget(compass);
    }
}
