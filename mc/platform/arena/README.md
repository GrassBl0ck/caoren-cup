# 草台杯 2.10 竞技玩法

七款玩法各有独立插件，2～10 人正式对局或一人练习。公共代码随各 JAR 编译，不增加基础插件。Java 25，Purpur 26.4.1-2668；玩家原版即可，使用平台 Esc 菜单时安装同版数据包。仅用于新建隔离后端，不改已有世界。玩法和地图均由各自插件控制。

| 入口 | 玩法 | 目标 |
|---|---|---|
| `/chain` | [连锁爆破](../../chain/README.md) | 炸开地面并击落对手 |
| `/gravity` | [引力战争](../../gravity/README.md) | 推拉对手与漂浮矿石 |
| `/disaster` | [有生命的灾难](../../disaster/README.md) | 引走风暴，截断腐化，活到救援 |
| `/ricochet` | [弹射竞技](../../ricochet/README.md) | 直接命中得一分，反弹命中得两分 |
| `/grapple` | [飞钩大乱斗](../../grapple/README.md) | 钩柱转移，拉走对手 |
| `/devour` | [方块吞噬者](../../devour/README.md) | 破坏地形变大，撞飞对手 |
| `/vector` | [重力竞技场](../../vector/README.md) | 在六面间转移，独自占点得分 |

## 2.10 赛场地图

每款各有三张内置地图。地形武器、爆破球也在自己的 JAR 内编译 `venues/` 下的选图与布景组件。管理员可在候场的管理菜单直接决定下一场地图，实战与练习共用选图。没有指定时按 1 → 2 → 3 轮换。开局后各玩法在自己的 `next-map.txt` 中记住下一张序号。重新构建时需同时保留 `mc/bedwars/build.py` 和 `mc/platform/arena/venues`。

## 归属、来源与安装

- 公共部分负责玩家状态、场地与轮次；弹体、击退与技能由各自插件判定。玩家无需额外安装模组或绑定网站账号。
- 对照 [Throw-a-TNT](https://modrinth.com/plugin/throw-a-tnt)、[ExplosionRegeneration](https://github.com/foncused/ExplosionRegeneration)（MIT）和 [Gravity Gun](https://modrinth.com/project/dl03-gravity-gun)（GPL-3.0-or-later）。通用 TNT 与世界修复不提供可回击、延迟逐颗引爆和只回填竞技场地板；抓取工具会涉及真实生物与方块。这里只操作自建物体，复用项目 Core、Menu 和 Players，共用框架采用 MPL-2.0，独立玩法采用 AGPL-3.0-only，未引入这些第三方代码、地图、资源或修改原始来源清单。
- 2026-12-27 新增五款按首版试玩范围实现。比较了 [Gravity Changer](https://www.curseforge.com/minecraft/mc-mods/gravitychanger/license)（MIT，Fabric 1.18）、[Grappling Hook](https://github.com/Keule0010/Minecraft-grapplinghook)（MIT）、[Deadly Disasters](https://github.com/JewishBanana/DeadlyDisasters)、[AlchemicalArrows](https://github.com/2008Choco/AlchemicalArrows)、[VeinMiner](https://github.com/2008Choco/VeinMiner)（后三者 GPL-3.0）。原版客户端不能依赖改重力模组，其余通用工具不覆盖局内移速、墙面弹道、可拆传播路线及场地恢复。本组使用自研服务器逻辑、地图和原版物品，没有导入第三方实现。
- 仓库根运行 `python -B mc/platform/arena/build.py <Purpur libraries> <全新输出目录>`，可加 `--only vector` 等参数构建单个玩法。产物按 `CaotaiCupGamemode_<入口名>.jar` 命名。将三个同版公共插件与**其中一个**玩法 JAR 装至独立服 plugins。单机回环开启正版验证、允许飞行，使用新建平坦等待世界。网络版走现有代理；在 modes/<标识> 准备独立同版后端，按平台指南登记名称和标识。每次只开一个游戏后端。切换玩法在大厅操作。
- 候场用指南针、Esc 或上表入口打开玩家菜单，点规则书翻页。独自一人时点靶子练习；有同伴后右键染料准备。分类大厅版由管理员从指南针开局，候场玩家一起参赛；未配置分类目录时仍按全员准备后倒数 5 秒开局。管理员可用比较器选下一场地图。
- 局内按 Esc 可看规则、结束练习或回大厅。练习者也可在上表指令后加 `leave` 回候场。正式局用木门、`/leave` 或 `/l` 回厅，退赛前可确认或取消；继续使用指令时可在 5 秒内再次输入确认。
- 管理员在上表指令后加 `admin` 打开对应管理菜单。参数 `start`、`stop` 仅控制台或持有 `caotaicup.manage.match` 权限者可用，正式局至少两人。

## 数据与异常处理

- 每局 150 秒，按游戏刻计时。连锁、引力、飞钩、吞噬每人三条命，掉出场地扣一命，最后留下的人赢；超时先比剩余命数再比击落，仍相同或同时出局就平局。灾难每人三条命，坚持到救援的人共同获胜。弹射和重力按分数结算，不扣命，最高分相同平局。
- 迟到在看台等待。掉线按跌落一次结算，保留剩余资格 30 秒。除灾难外只有一人在线且仍有人等待回场时暂停；全部离线、全员退出、中止或切服不计。主动离场失去本局资格。只显示本局结果，不写战绩或发奖励。
- 独立虚空世界名记录在本插件数据目录；只重铺自建平台。不可交互的物件不持久化，停止时收回。本地原状态由 Players 按玩法和 UUID 保存；覆盖前先回读待恢复项。回厅、离服、停用时恢复原状态。损坏时保留快照并阻止继续，排查后再进。备份和回滚须停服，保留整个插件数据、Players 快照和对应世界；回旧版本前先恢复玩家。登录、权限和网页版沿用平台。
- 验证：构建自带断言，实服再测单人练习、准备反复、同刻击落、离开与重连、两局间的物体与地形重置、管理员中止、切服。动作在主线程，投射物和可破坏方块限于本场。多人操作手感与平衡仍需真人对局验证。
