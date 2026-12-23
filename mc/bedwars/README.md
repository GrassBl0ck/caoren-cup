# 起床战争 · 2.9 开发版

这是独立游戏后端，等待区用该实例的主世界。只在专用实例启用，不与旧起床插件、其他玩法或真实存档共用。目前支持选队、准备、资源生成和铁金分矿、基础商店、装备升级、破床、复活、重连、结算和连续换局。实用道具、团队强化、陷阱、阶段时间轴、虚空侵蚀、装扮及本地战绩已接入开发版。真人手感、实际客户端显示和正式安装尚待验收。大厅及代理见 [公共入口](../platform/README.md)。

## 构建

JDK 25，使用已启动过的 Purpur 26.4.1 build 2668 的 libraries 目录。输出目录须为新路径。

```text
python -B mc/bedwars/build.py <libraries> <输出目录>
```

脚本校验服务端 API，编译 CaotaiCupPlayers.jar、CaotaiCupCore.jar、CaotaiCupMenu.jar、CaotaiCupGamemode_BedWars.jar，运行纯规则测试。这四个 JAR 一起安装至游戏服 plugins，mc/platform/menu/pack 放到主世界 datapacks 下。测试探针、地图、玩家数据和生产配置不进入 JAR。

## 地图接入

- 等待世界的出生点必须有实心地面和两格净空。使用空白玩家数据，保持与其他玩法分离。
- 在 plugins/CaotaiCupGamemode_BedWars/template 下放**只读地图副本**的 region 目录；可含 entities、poi。只放该维度的区块文件，不含玩家档和其他世界目录。不要放在运行维度目录内。
- 同级 arena.yml 示例结构如下。坐标仅说明格式，须按实际地图填写；teams 需要 2、4 或 8 个不同队名，每队填完整的一组。床可以填任一半，必须存在完整的床。插件从床色决定羊毛颜色。

```yaml
enabled: false
waiting-world: world
team-spectators-only: false
id: example
teams:
  Red:
    spawn: {x: 0.5, y: 65, z: 0.5, yaw: 0}
    bed: {x: 0, y: 65, z: 5}
    forge: {x: 0.5, y: 65, z: -3.5}
    shop: {x: 3.5, y: 65, z: 0.5}
    upgrade: {x: -3.5, y: 65, z: 0.5}
    chest: {x: 2, y: 65, z: 2}
    ender: {x: -2, y: 65, z: 2}
    min: {x: -14, y: 51, z: -14}
    max: {x: 14, y: 79, z: 14}
build-min: 40
build-max: 110
diamonds:
  d1: {x: 25.5, y: 65, z: 12.5}
emeralds:
  e1: {x: 0.5, y: 65, z: 40.5}
```

准备好模板和点位后将 enabled 改为 true，在独立测试环境启动，等待日志「已就绪」。玩家右键指南针选队，右键染料切换准备。全员准备后倒数 5 秒；有 caotaicup.manage.match 权限的管理员可跳过准备、二次确认中止或提前结束结算。至少两人两个阵营。

每局从模板复制到专属临时维度；仅在玩家撤离、世界卸载且归属校验通过后回收该局目录。玩家入场前的快照保存在 CaotaiCupPlayers/bedwars 下，退出或下次进入时恢复。快照校验失败时停止开局；保留玩家档、快照和日志，核查版本与世界后再恢复。

## 本机开发版配置升级

停服后先备份整个插件数据目录。早期单图配置的 `arena.yml` 仍可加载，原有点位、开关和等待世界应保留。按原图实际点位补全基地上下界、团队商店、两种箱子、钻石及绿宝石节点、限高限低；缺少资源节点的旧图不能直接作为完整比赛图。先在副本逐队检查出生、床、商店、分矿与重开。保留原 `shops`、`history.db` 和 `CaotaiCupPlayers` 的恢复记录；不从旧玩法导入玩家档。还原旧版时先隔离新产生的记录，不用旧备份覆盖新战绩。

## 外部地图

固定输入的转换工具只写全新目录，需 Python 3.11+ 与 PyYAML（本机验证 6.0.5）。首次安装选精灵战争或风车山谷之一，加 `--primary`，输出到尚不存在的 `game/plugins/CaotaiCupGamemode_BedWars`。这会设置 `waiting-world: world`。四合院不是开服依赖。发行包内将下列命令的 `mc/` 换为 `source/`。追加地图时不加此参数，先在临时目录验证，再装入插件目录下的 `maps/<文件夹名>/`。每个子目录含 arena.yml 和 template/region。管理员在等待区点「地图与队数预设」，首行只列已安装的两队、四队、八队预设。切换到其他队数立即载入按钮标出的第一张兼容地图，清空选队和准备，不改物价或阶段时间；同队数换图请直接选下方地图。

- [Elves War](https://www.curseforge.com/minecraft/worlds/bedwars-map-elves-war-4v4-8v8/files/2527267)：_ForgeUser13686646，CC BY-NC 3.0，只取该版本原 ZIP。两侧床移除，仅对角红蓝两队。命令：`python -B mc/bedwars/tools/prepare_map.py elves <原始ZIP> <新目录>`。
- [风车山谷](https://github.com/a0571145/a05777MC/blob/535a18c91e4e6336f367690e61cfee056d3c02fd/maps/SOURCES.md)：a0571145，AGPL-3.0-only。获取此提交的原始目录，保留 LICENSE、config/bedwars/arenas/windmill_vale.toml 和 maps/arenas/windmill_vale/region。命令：`python -B mc/bedwars/tools/prepare_map.py windmill <原始仓库目录> <新目录>`。不编译上游服务器。
- 四合院仅本机私用。测试地图、私人配置和背包快照不随源码分发。

## 对局操作

- 右键指南针或从 Esc 打开菜单。红色染料准备，绿色取消。未选队的玩家优先补到人数少的一队。全员准备后倒计时 5 秒，加入、换队、取消准备会重新检查人数和准备。
- 管理员在等待区选择地图会重置大家的队伍和准备状态。固定、顺序、随机、投票均按当前队数筛选；投票在本局开局锁定，一人一票，可改票，平票在最高票间随机。没人投票时从兼容地图中随机。
- 物品商店每次买一份。Shift 左键增删快捷购买，设置页选两格交换，右键可指定单品快捷栏位置；单品优先于分类。普通箱限本队，队伍淘汰后开放。左键箱子存手持一组，潜行左键存全部同类。
- 正常有床死亡等待 5 秒；有床掉线，重连时仍有床则按死亡处理，等 10 秒回出生点。无床掉线或回来时已失床直接淘汰。掉线时资源与箭留在原地。正常死亡资源给击杀者，虚空归属窗口 15 秒。末影箱仅限本局。
- 进入对局默认全局聊天，菜单可切到团队，感叹号前缀临时全局；代理入口提供 /msg 和 /r。仅剩自己队有床或全场无床时，个人可用 2 绿宝石购买一个阵营的追踪。旁观可跟随；team-spectators-only 开启后已淘汰者在本队仍有资格时只能看队友。
- 20 分钟毁床。24 分钟起预警，25 分钟起从外到内侵蚀，29 分 30 秒保留中间约 15×15 格，30 分钟仍有多队平局。结算默认 60 秒，管理员可提前结束。
- 只在正常结束时写入 history.db，按对局标识去重，累计与个人最近 50 局同一事务更新。主动确认退出记负，被移出不计个人胜负。管理员换队、补位、强制复活或淘汰整局不计；中止、重开、指定胜方或判平也不计。备份应在实例正常停止后连同 shops、玩家状态、模板元数据一起做。
