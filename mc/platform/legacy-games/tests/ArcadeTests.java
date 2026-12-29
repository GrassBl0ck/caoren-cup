package cn.caotaicup.legacy;

import java.nio.file.Files;
import java.nio.file.Path;
import java.util.HashSet;
import java.util.List;
import java.util.zip.ZipFile;

public final class ArcadeTests {
    public static void main(String[] args) throws Exception {
        var ids = new HashSet<Integer>();
        int solo = 0, starts = 0, options = 0, maps = 0;
        try (ZipFile pack = new ZipFile(args[0])) {
            for (ArcadeGame g : ArcadeGame.ALL) {
                assert ids.add(g.id());
                assert g.id() >= 3 && g.id() <= 65 && g.id() != 48;
                assert !g.key().equals("small_games/total") && !g.key().startsWith("bedwars");
                assert ArcadeGame.BY_TEAM.get(g.waitingTeam()) == g;
                assert ArcadeGame.BY_KEY.get(g.key()) == g;
                String join = original(pack, g.function("join"));
                assert join.contains("#join cc.arcade matches " + g.id() + " ") : g;
                assert join.contains("team join " + g.waitingTeam()) : g;
                if (g.groupStart()) {
                    String start = original(pack, g.start());
                    assert start.contains("#start cc.arcade matches " + g.id() + " ") : g;
                    assert start.contains(" " + g.state() + " state ") : g;
                    assert g.startLabel(2).equals("开始对局");
                    starts++;
                }
                assert g.minimumPlayers(0) == (g.canPlayAlone() ? 1 : g.key().equals("twolf") ? 3 : 2);
                if (g.key().equals("ranch")) assert g.minimumPlayers(5) == 5;
                if (g.canPlayAlone()) {
                    assert g.startLabel(1).equals("单人开局");
                    solo++;
                } else assert g.startLabel(1).equals("开始对局");
                for (var setting : ArcadeOption.forGame(g.key())) {
                    assert setting.values().size() == setting.labels().size();
                    assert setting.values().size() >= 2 && setting.values().size() <= 28;
                    assert setting.values().stream().distinct().count() == setting.values().size();
                    assert setting.labels().stream().distinct().count() == setting.values().size();
                    assert setting.opensPicker() || setting.values().size() == 2;
                    options++;
                    if (setting.map()) maps++;
                    for (boolean previous : new boolean[]{true, false}) {
                        String action = setting.step(previous);
                        var file = "data/caotaicup/function/arcade/"+g.key()+"/"+action+".mcfunction";
                        var entry = pack.getEntry(file);
                        assert entry != null : file;
                        var wrapper = new String(pack.getInputStream(entry).readAllBytes(), java.nio.charset.StandardCharsets.UTF_8);
                        assert wrapper.contains("#manage cc.arcade matches " + g.id() + " ") : wrapper;
                        assert wrapper.contains(" run function " + g.function(action)) : wrapper;
                        var path = g.function(action).replace(":","/function/")+".mcfunction";
                        try (var packs = Files.list(Path.of(args[1],"datapacks"))) {
                            var original = packs.map(p -> p.resolve("data/"+path)).filter(Files::exists).findFirst().orElseThrow();
                            var commands = Files.readString(original);
                            assert commands.contains("admin/setting/canset") : file;
                            assert commands.contains(" "+setting.score()+" "+setting.objective()+" ") : file;
                        }
                    }
                }
            }
            // Personal roles and team assignments must survive the initial global splash.
            assert !original(pack, "minecraft:ballgame/start").contains("越近得分越高");
            assert original(pack, "minecraft:ballgame/bowls/start").contains("同距并列各得 1 分");
            String bowlHud = original(pack, "minecraft:ballgame/bowls/second");
            var personal = bowlHud.lines().filter(line -> line.contains("你的")).toList();
            assert personal.size() == 3;
            assert personal.stream().allMatch(line -> line.contains("as @a[team=ballgame,tag=bowl.player] run title @s actionbar"));
            assert bowlHud.lines().filter(line -> line.contains("tag=!bowl.player")).count() == 3;
            String stroke = original(pack, "minecraft:golf/player_hit_ball");
            assert !stroke.contains("tellraw @s ") && stroke.contains("本杆消耗") && stroke.contains("本洞累计");
            for (String phase : List.of("start", "over")) {
                assert original(pack, "minecraft:parkourrace/" + phase)
                        .contains("data remove storage caotaicup:arcade racePoints");
            }
            String lateRunner = original(pack, "minecraft:parkourrace/jointhegame");
            assert lateRunner.contains("function caotaicup:arcade/race/resume with entity @s");
            assert !lateRunner.contains("function minecraft:parkourrace/died");
            assert original(pack, "caotaicup:arcade/race/resume").contains("run return run tp @s 12 -58 306");
            assert original(pack, "minecraft:parkourrace/plset").contains("race/save with entity @s");
            for (String arena : List.of("old", "grove", "snow", "monument")) {
                String spawn = original(pack, "minecraft:killerever/maps/player_pos_" + arena);
                assert spawn.contains("killer.pool[0]") && spawn.contains("caotaicup:arcade/killer/draw");
            }
            assert original(pack, "minecraft:killerever/item/gun_step").contains("sort=nearest,limit=1");
            assert original(pack, "minecraft:killerever/start").contains("remove storage caotaicup:arcade killer");
            for (String side : List.of("a", "b")) {
                String goal = original(pack, "minecraft:ballgame/cuju/score/" + side);
                String point = "scoreboard players add ball.score." + side + " board 1";
                assert goal.contains(point) && goal.indexOf(point) == goal.lastIndexOf(point);
                assert goal.indexOf(point) < goal.indexOf("tellraw");
                assert goal.lines().anyMatch(line -> line.startsWith("tellraw ") && line.contains("当前比分"));
            }
            assert original(pack, "minecraft:blaze/during/detect").contains("round_win/no");
            assert original(pack, "minecraft:tntwars/tick").contains("双方均已淘汰");
            String hider = original(pack, "minecraft:hideseek/starting/joinani");
            assert hider.contains("时间到还有节点没亮，猎人获胜") && !hider.contains("或坚持到时间结束");
            String disguise = original(pack, "minecraft:hideseek/changeanimal");
            assert disguise.contains("Items[0].id 10") && !disguise.contains("你的新身份为");
            assert original(pack, "caotaicup:arcade/hideseek/disguise_notice").contains("block.minecraft.$(id)");
            for (String part : List.of("changeanimal", "during/fake_mimic")) {
                String sample = original(pack, "minecraft:hideseek/" + part);
                assert sample.contains("align xz if block ~ ~-0.01 ~ #hideseek");
                assert sample.contains("mine ~ ~-0.01 ~") && !sample.contains("align xyz");
            }
            assert original(pack, "minecraft:hideseek/follow").contains("align xz as @e[tag=shouldtp");
            String decoy = original(pack, "minecraft:hideseek/ab/decoy");
            int failed = decoy.indexOf("unless entity @e[tag=neww,tag=hide.wtf,tag=hide.animals]");
            assert failed > decoy.indexOf("run function hideseek/during/fake_mimic");
            assert decoy.indexOf("set @s hide.cd.decoy 20") > failed && decoy.contains("align xz run summon");
            String hideGuide = original(pack, "minecraft:hideseek/guide/give");
            assert hideGuide.contains("全亮累计 30 秒") && !hideGuide.contains("获胜阵营全员 +2 分");
            assert original(pack, "minecraft:hideseek/prepare/hungo").lines()
                    .filter(line -> line.startsWith("tellraw ")).count() == 2;
            assert original(pack, "minecraft:poolwar/die").contains("体力耗尽");
            var award = pack.getEntry("data/minecraft/advancement/games/pool_cold_underwater.json");
            assert award != null;
            String goal = new String(pack.getInputStream(award).readAllBytes(), java.nio.charset.StandardCharsets.UTF_8);
            assert goal.contains("冬泳怪鸽") && goal.contains("\"show_toast\": true")
                    && goal.contains("\"announce_to_chat\": false");
            for (String side : List.of("red", "blue", "none")) {
                assert original(pack, "minecraft:battle/addscore/" + side).contains("本回合");
            }
            assert original(pack, "minecraft:battle/second").contains("本回合剩余时间");
            assert original(pack, "minecraft:blaze/during/out").contains("本回合已出局");
            String roundStart = original(pack, "minecraft:blaze/during/round_start");
            assert roundStart.contains("§a回合开始") && !roundStart.contains("下一回合") && !roundStart.contains("下一局");
            assert original(pack, "minecraft:blaze/during/timewarning_waiting_2").contains("下一回合将在");
            String killReward = original(pack, "minecraft:blaze/getakill");
            assert killReward.contains("击杀奖励：+100 金币") && killReward.contains("add @s blaze.coin 100");
            String intermission = original(pack, "minecraft:blaze/during/prepare_next_round");
            assert !intermission.contains("你已经打了") && intermission.contains("5 秒后开始下一回合");
            assert intermission.contains("blaze.score.a") && intermission.contains("blaze.score.b");
            for (String mode : List.of("police", "pvp")) {
                for (String side : List.of("a", "b", "no")) {
                    String feedback = original(pack, "minecraft:blaze/during/" + mode + "/round_win/" + side);
                    assert feedback.contains("本回合") && !feedback.contains("本局结束");
                }
            }
            String roster = original(pack, "minecraft:tntwars/second");
            assert roster.contains("在场：") && !roster.contains("你的队友：");
            var tools = pack.getEntry("data/minecraft/loot_table/tntwars/tnttool2.json");
            assert tools != null;
            String supplies = new String(pack.getInputStream(tools).readAllBytes(), java.nio.charset.StandardCharsets.UTF_8);
            assert supplies.contains("远程炸药") && supplies.contains("炸药弓");
            assert supplies.lines().filter(line -> line.contains("右键使用")).count() == 8;
            String mounted = original(pack, "minecraft:pigfight/true_start");
            assert mounted.contains("徒步作战") && mounted.contains("骑乘作战") && !mounted.contains("Fight!");
            assert original(pack, "minecraft:pigfight/resetover")
                    .contains("false @a[team=pigfight,gamemode=adventure,sort=nearest,limit=2]");
            String clock = original(pack, "minecraft:pigfight/second");
            int decrement = clock.indexOf("remove pigfight.time board 1");
            int prepare = clock.indexOf("run function minecraft:pigfight/countdown");
            assert decrement >= 0 && prepare > decrement && prepare < clock.indexOf("剩余时间");
            assert original(pack, "minecraft:pigfight/countdown").contains("tick matches 1.. run title");
            assert original(pack, "minecraft:pigfight/over/over").contains("本局无人获胜");
            assert !original(pack, "minecraft:pigfight/over/draw").contains("run title @s title");
            String pens = original(pack, "minecraft:ranch/resetover");
            assert pens.contains("红边坑") && pens.contains("蓝边坑") && !pens.contains("蓝=绿宝石块");
            assert original(pack, "minecraft:gemheist/resetover").contains("右键拾取宝石");
            for (String name : List.of("ranch", "gemheist")) {
                String ready = original(pack, "minecraft:" + name + "/resetover");
                assert ready.lines().filter(line -> line.startsWith("title ") && line.contains(" title ")).count() == 1;
            }
            assert original(pack, "minecraft:repel/over").contains("无人获胜");
            assert original(pack, "minecraft:poolwar/gameover").contains("无人获胜");
            assert original(pack, "minecraft:finder/collect/harvest").contains("先捡起掉落的蜜脾");
            assert original(pack, "minecraft:zombieever/shop/onepao").contains("冷却：§e1 秒");
            assert original(pack, "minecraft:zombieever/shop/bettergun").contains("冷却：§e0.5 秒");
            assert original(pack, "minecraft:desk/russia/second")
                    .contains("desk.state state matches 1 unless entity @a[tag=desk.russia.nowround]");
            assert original(pack, "minecraft:desk/russia/over/tp")
                    .contains("remove desk.russia.nowround");
            assert original(pack, "minecraft:hideseek/gameover/tp")
                    .contains("effect give @a[team=hide.wait] instant_health");
            assert original(pack, "minecraft:sheepwars/testfor").lines()
                    .filter(line -> line.contains("sheepwars.state state matches 2..99 ")).count() == 3;
            assert original(pack, "minecraft:blaze/during/timeout").lines()
                    .filter(line -> line.contains("时间到")).allMatch(line -> line.contains("matches 2..10"));
            assert original(pack, "minecraft:blaze/during/event/police/change_to_a").lines()
                    .filter(line -> line.contains("已经交换")).allMatch(line -> line.contains("blaze.round board matches 1.."));
            assert !original(pack, "minecraft:endless_wolf/start").contains("title @a");
            assert original(pack, "minecraft:endless_wolf/time/day").contains("unless score endwolf.round");
            assert !original(pack, "minecraft:ballgame/start").contains("] title ");
            assert !original(pack, "minecraft:ballgame/cuju/start").contains("] title ");
            assert original(pack, "minecraft:ballgame/cuju/start").contains("5 秒后开球");
            String faces = "minecraft:desk/touzi/control/refrush/touzi/";
            String shield = original(pack, faces + "sheild");
            assert shield.contains("防御 3") && shield.contains("防御（配数字）");
            assert original(pack, faces + "dmpick").contains("攻击 3");
            String dice = original(pack, "minecraft:desk/touzi/reset");
            for (String side : new String[]{"a", "b"}) {
                String slot = "caotaicup:arcade/dice/frame_" + side;
                assert dice.contains("function " + slot + " with entity @s");
                assert original(pack, slot).contains("Pos:$(Pos),block_pos:$(Pos)");
            }
            String layers = original(pack, "surgame:reset/process");
            assert layers.lines().filter(row -> row.contains(" run clone ")).count() == 245;
            assert !layers.lines().anyMatch(row -> row.contains(" subtitle ") && row.contains("sur.reset"));
            assert layers.contains("#sur.layers") && layers.contains(" / 245 层");
            assert !original(pack, "minecraft:bomb/round/now_round_over").contains("team=golf");
            for (String game : new String[]{"bomb", "golf"}) {
                String team = game.equals("bomb") ? "boom" : "golf";
                String next = game.equals("bomb") ? "round/next_map" : "gaming/next_map";
                String rotation = original(pack, "minecraft:" + game + "/" + next);
                assert rotation.contains("tag=" + team + ".waittoplay] remove cc.arcade.late");
                String scores = original(pack, "minecraft:" + game + "/over/find_highest");
                var ranks = scores.lines().filter(line -> line.contains("tag=!" + game + ".ranked")).toList();
                assert ranks.size() == 10;
                assert ranks.stream().allMatch(line -> line.contains("tag=!cc.arcade.late"));
                assert !scores.contains("execute as @a[team=" + team + ",tag=" + game + ".win] run tellraw @a");
            }
            // A timer ending a turn doesn't mean the player completed the objective.
            for (String game : new String[]{"golf", "bomb"}) {
                String marker = "cc.arcade." + game + ".completed";
                String event = game.equals("golf") ? "gaming/player_shot" : "round/success";
                String timer = game.equals("golf") ? "gaming/timeout" : "round/timeout";
                String root = "minecraft:" + game + "/";
                assert original(pack, root + "start").contains("remove " + marker);
                assert original(pack, root + event).contains("add " + marker);
                assert original(pack, root + timer).contains("gamemode=adventure] [\"§c时间到");
                String ranks = original(pack, root + "over/find_highest");
                assert ranks.contains("unless entity @s[tag=" + marker + "]");
                assert ranks.contains("总分第一名") && ranks.contains("remove " + marker);
            }
            String fallback = original(pack, "minecraft:sth_wrong");
            assert fallback.contains("if score #enabled cc.arcade matches 1 if entity @s[team=lobby]");
            assert fallback.contains("run return run tp @s 188 124 32");
            assert fallback.indexOf("return run tp") < fallback.indexOf("gamemode spectator");
            String fishing = original(pack, "minecraft:fishing/charge_coin");
            assert !fishing.contains("的的") && fishing.lines().filter(line -> line.contains("稀有杂物")).count() == 4;
            String movingBalls = original(pack, "minecraft:ballgame/typeticks/dodgeball");
            String kickoff = original(pack, "minecraft:ballgame/actions/dodgeball/next_round");
            for (int pair = 1; pair <= 5; pair++) {
                String tag = "cc.dodge." + pair;
                assert kickoff.lines().filter(row -> row.endsWith(" add " + tag)).count() == 2;
                assert movingBalls.contains("tp @e[type=interaction,tag=" + tag +
                        ",limit=1] @e[type=armor_stand,tag=" + tag + ",limit=1]");
            }
            for (String page : new String[]{"job", "dm_job", "shop", "shop_brawl"}) {
                var entry = pack.getEntry("data/minecraft/dialog/blaze/" + page + ".json");
                assert entry != null;
                String json = new String(pack.getInputStream(entry).readAllBytes(), java.nio.charset.StandardCharsets.UTF_8);
                assert json.contains("燎原烽火") && !json.contains("烽火燎原");
            }
            assert original(pack, "minecraft:blaze/during/prepare_next_round")
                    .contains("unless score blaze.special state matches 2 run function minecraft:blaze/before/sel_job");
            String grace = original(pack, "minecraft:build_parkour/builder_timeout");
            assert grace.contains("30 秒内放置终点") && !grace.contains("15s");
            assert original(pack, "surgame:joinzom").contains("右键前方的「开始袭击」牌");
            String pillarStart = original(pack, "minecraft:pillar/step/timeout/true_start");
            assert pillarStart.contains("set pillar.remove.time tick 121");
            assert pillarStart.indexOf("set pillar.2second tick 0") < pillarStart.indexOf("return 0");
            assert original(pack, "minecraft:pillar/step/wait_time").contains("pillar.remove.time tick < pillar.time tick");
            String hole = original(pack, "minecraft:golf/gaming/map_reset");
            assert hole.contains("set @a[team=golf] golf.nowroundscore 0") && !hole.contains(" golf.score ");
            String duelMessage = original(pack, "minecraft:job_pvp/adv/player_killed");
            assert duelMessage.contains("team=wait.jobpvp") && duelMessage.contains("击败了");
            assert !duelMessage.contains("FALLBACK");
            assert original(pack, "minecraft:job_pvp/over").contains("回到职业区");
            for (String game : new String[]{"build_parkour/over", "small_games/chess/over_all"}) {
                assert original(pack, "minecraft:" + game).contains("5 秒后返回候场");
            }
            String race = original(pack, "minecraft:blockrace/over/over");
            assert race.contains("完赛玩家") && race.contains("无人完赛");
            assert !race.contains("获胜者") && !race.contains("你赢了");
            String reset = original(pack, "minecraft:zombieever/door/closeall");
            assert reset.contains("modify block ~ ~ ~ lock set value {components:{\"minecraft:custom_name\":");
            assert !reset.contains("Items:[],lock:") && reset.contains("merge block ~ ~ ~ {Items:[],CustomName:");
            String melee = original(pack, "minecraft:zombieever/damagetocoin");
            assert melee.contains("zombie.coin += @s zombie.hurt") && melee.contains("title @s actionbar");
            for (String wand : new String[]{"aoe", "basic", "custom", "gravity", "pao"}) {
                String hit = original(pack, "minecraft:zombieever/wand/hook/" + wand);
                assert hit.lines().filter(row -> row.startsWith("$tellraw ")).count() == 1 : wand;
                assert hit.contains("金币") && hit.contains("目标剩余") && hit.contains("$(shooter_id)");
            }
            String timeout = original(pack, "minecraft:battle/testfor/finalblock");
            assert !timeout.lines().anyMatch(row -> row.strip().equals("function battle/trynextround"));
            assert original(pack, "minecraft:battle/itemdatamerge").contains("PickupDelay:32767s");
            assert original(pack, "minecraft:dropper/nextlevel").contains("return run function dropper/win");
            assert original(pack, "minecraft:dropper/win").contains("attribute @s max_health base set 20");
            for (String game : new String[]{"jumpice", "pigfight", "one_arrow", "disaster/snow",
                                            "firstoutwins", "blockrace"}) {
                String path = "minecraft:" + game + "/over/";
                assert !original(pack, path + "over").contains("后传送") : game;
                assert original(pack, path + "all").lines().filter(row -> row.contains("秒后返回候场")).count() == 1 : game;
            }
            assert !original(pack, "minecraft:zombieever/start").contains("第一波僵尸");
            String zombieReturn = original(pack, "minecraft:zombieever/over/back");
            assert zombieReturn.indexOf("effect give @a[team=wait.zombie] instant_health")
                    > zombieReturn.indexOf("run function zombieever/join");
            String wolvesReturn = original(pack, "minecraft:twolf/over/tpback");
            assert wolvesReturn.indexOf("remove wolf.tip") > wolvesReturn.indexOf("run function twolf/join");
            assert original(pack, "minecraft:zombieever/talks/pre/done").contains("右键找亚奇洛贝");
            for (String end : new String[]{"lose_player", "lose_villager"}) {
                assert !original(pack, "minecraft:zombieever/over/" + end).contains("持续轮数");
            }
            assert original(pack, "minecraft:sculk/escape/do").contains("matches 2 if entity @a[tag=sculk.play,tag=!sculk.escaped]");
            String guard = original(pack, "minecraft:twolf/events/day/show_death").lines()
                    .filter(line -> line.startsWith("execute if score wolf.setting.milked")).findFirst().orElseThrow();
            assert guard.contains("tag=wolf.protected,tag=wolf.rescued") && guard.endsWith("tag/protected");
            assert original(pack, "minecraft:twolf/action/per/tag/protected").contains("remove wolf.fired");
            assert original(pack, "minecraft:twolf/control/job/knight/select").contains("tag @s add cc.duelled");
            assert original(pack, "minecraft:twolf/events/reset").contains("remove cc.duelled");
            assert original(pack, "minecraft:twolf/items/day").contains("unless entity @s[tag=cc.duelled]");
            assert original(pack, "minecraft:endless_wolf/random_tp").contains("vampire.pool[0]");
            assert original(pack, "surgame:startafterreset").contains("function caotaicup:arcade/sur_spawn");
            assert !original(pack, "minecraft:zombieever/shop/onepao").contains("blocks");
            assert original(pack, "minecraft:zombieever/talks/pre/4").contains("冷却：§e0.5 秒");
            assert original(pack, "minecraft:twolf/control/skip").lines()
                    .filter(line -> line.contains("6..8 run function minecraft:twolf/control/job/general/skip")).count() == 1;
            String clean = original(pack, "caotaicup:arcade/bridge_cleanup");
            int volume = 0;
            for (String line : clean.lines().filter(row -> row.contains(" run fill ")).toList()) {
                var coords = line.split(" run fill ")[1].split(" ");
                int x = Integer.parseInt(coords[0]), z = Integer.parseInt(coords[2]);
                int right = Integer.parseInt(coords[3]), end = Integer.parseInt(coords[5]);
                assert (x >> 4) == (right >> 4) && (z >> 4) == (end >> 4);
                assert line.contains("if loaded ") && line.endsWith(" air replace #bw_bridge_blocks");
                volume += (right - x + 1) * (end - z + 1);
            }
            assert volume == 5 * 20 * 116;
            for (String game : new String[]{"bedwars/message","small_games/total","boatwars","hide2","car_race"}) {
                assert original(pack, "minecraft:"+game+"/join").contains("if score #enabled cc.arcade matches 1 run return 0");
            }
        }
        assert ids.size() == 62 && starts == 58 && solo == 19 && maps == 10 && options == 58;
        var additional = new HashSet<>(ArcadeSetting.ROLES);
        for (var game : ArcadeGame.ALL) {
            for (var field : ArcadeSetting.extra(game.key())) assert additional.add(field);
        }
        assert additional.size() == 18 && additional.size() == ArcadeSetting.values().length;
        assert ArcadeSetting.REDUCTION.choices(5).equals(List.of(1, 2, 3, 4));
        assert ArcadeSetting.REDUCTION.choices(Integer.MAX_VALUE).getLast() == 17;
        assert ArcadeSetting.REDUCTION.choices(0).equals(List.of(1));
        assert ArcadeSetting.TIME.choices(0).getFirst() == 4;
        assert ArcadeSetting.DECAY.choices(0).getLast() == 6;
        assert ArcadeSetting.ROUNDS.choices(0).size() == 30;
        assert ArcadeSetting.SPEECH.choices(0).equals(List.of(
                60, 90, 120, 150, 180, 210, 240, 270, 300, 330, 360, 390, 420));
        assert ArcadeSetting.RESCUE.toggle() && !ArcadeSetting.RESCUE.opensPicker();
        assert !ArcadeSetting.SEER.toggle() && !ArcadeSetting.SEER.opensPicker();
        assert ArcadeSetting.WOLF.opensPicker() && ArcadeSetting.WOLF.choices(0).size() == 25;
        for (var setting : additional) {
            var values = setting.choices(18);
            assert setting.opensPicker() == (values.size() > 2) && values.size() <= 35;
            assert values.stream().distinct().count() == values.size();
        }
        var manual = new java.util.EnumMap<ArcadeSetting, Integer>(ArcadeSetting.class);
        java.util.function.ToIntFunction<ArcadeSetting> count = role -> manual.getOrDefault(role, 0);
        assert ArcadeSetting.WolfRoles.count(4, count).problem(4, false) != null;
        manual.put(ArcadeSetting.CUPID, 1);
        assert ArcadeSetting.WolfRoles.count(3, count).problem(3, false) != null;
        manual.put(ArcadeSetting.BOMBER, 1);
        assert ArcadeSetting.WolfRoles.count(3, count).problem(3, true) != null;
        manual.clear();
        var scoreLimit = ArcadeOption.forGame("ballgame").get(1);
        assert scoreLimit.opensPicker() && scoreLimit.values().equals(
                java.util.stream.IntStream.rangeClosed(1, 21).boxed().toList());
        assert ArcadeOption.forGame("ballgame").get(2).values().get(14) == 30;
        assert ArcadeOption.forGame("killerever").get(2).values().equals(List.of(3, 5, 8, 10));
        assert ArcadeOption.forGame("hideseek").get(2).values().equals(List.of(0, 3, 4, 5, 6));
        assert ArcadeOption.forGame("pillar").get(1).value(11).equals("15");
        assert !ArcadeOption.forGame("surgame").getFirst().opensPicker();
        var hunterLimit = ArcadeOption.forGame("hideseek").get(1);
        var killerLimit = ArcadeOption.forGame("killerever").get(1);
        assert hunterLimit.limitedByPlayers() && killerLimit.limitedByPlayers();
        assert hunterLimit.rosterLabel(15, 2).equals("猎人数：1（上限 15）");
        assert hunterLimit.rosterLabel(15, 16).equals("猎人数：15");
        assert killerLimit.rosterLabel(4, 5).equals("杀手与侦探对数：2（上限 4）");
        assert killerLimit.rosterLabel(4, 8).equals("杀手与侦探对数：4");
        assert killerLimit.rosterLabel(0, 8).equals("杀手与侦探对数：自动");
        manual.put(ArcadeSetting.WOLF, 1);
        assert ArcadeSetting.WolfRoles.count(4, count).problem(4, false) == null;
        assert ArcadeSetting.WolfRoles.count(4, count).problem(4, true) != null;
        manual.put(ArcadeSetting.SEER, 1);
        manual.put(ArcadeSetting.WITCH, 1);
        assert ArcadeSetting.WolfRoles.count(4, count).problem(4, true) == null;
        manual.put(ArcadeSetting.WHITE_WOLF, 1);
        assert ArcadeSetting.WolfRoles.count(4, count).problem(4, true) != null;
        assert ArcadeSetting.WolfRoles.count(4, count).problem(4, false) == null;
        manual.put(ArcadeSetting.HUNTER, 1);
        assert ArcadeSetting.WolfRoles.count(5, count).problem(5, true) == null;
        assert ArcadeSetting.WolfRoles.count(4, count).problem(4, false) != null;
        manual.put(ArcadeSetting.WOLF, Integer.MAX_VALUE);
        assert ArcadeSetting.WolfRoles.count(4, count).assigned() > Integer.MAX_VALUE;
        options += additional.size();
        System.out.println("Games="+ids.size()+" Starts="+starts+" Solo="+solo+" Settings="+options+" Maps="+maps);
    }

    static String original(ZipFile pack, String function) throws Exception {
        String name = "data/"+function.replace(":","/function/")+".mcfunction";
        var entry = pack.getEntry(name);
        assert entry != null : name;
        return new String(pack.getInputStream(entry).readAllBytes(), java.nio.charset.StandardCharsets.UTF_8);
    }
}
