# 草台杯 MC 服务器内容包 · 2.10.0

首次安装或升级时，请先按[服主地址配置](../docs/deployment/11-server-addresses.md)填写本站网址和游戏地址。

从空机器开服请先阅读[完整部署指南](../docs/deployment/README.md)，再按本文件选择玩法。代理和常驻大厅使用 26.4.1，独立版旧玩法另用 26.3。

本包按玩法组织，配合共用网页端和独立的 CS 服务器包发布。Minecraft 服务端本体、完整世界及音频资源需要单独准备；网站账户与 Minecraft 正版账号分别承担网站登录和游戏入服验证。

## 目录和状态

| 目录 | 内容与状态 |
|---|---|
| `network/` | 正版代理、大厅、默认起床、两份菜单数据包及轻量公共资源包 |
| `optional/` | 13 个 26.4.1 可选后端：九款竞技玩法、灵空战锋、坐垫战争回合制和即时制、跨时代 PvP 实验。附登记示例，默认不启用 |
| `cushion-wars/cushion-wars-a/plugins/` | 自研 CushionWarsProbe 插件，内含坐垫战争 A；Java 25、Paper API 26.3，试玩待真人验收 |
| `cushion-wars/cushion-wars-a/datapacks/` | 世界规则 cw-entry 与 Esc 地图菜单 cw-maps-menu；棋盘由插件管理 |
| `cushion-wars/cushion-wars-a/diagnostics/` | 仅保留独立 P0 能力探针；不作为普通玩法安装步骤 |
| `cushion-wars/cushion-wars-b/plugins/` | 自研 CushionWarsRealtime 即时制 B；本地自动验证通过，真实服务端及玩家验收待完成 |
| `spirit-sky/` | 灵空战锋独立插件和原创地图模板下载信息；完整八人试玩待验收 |
| `shared/` | 地图菜单数据包及 Linux 地图管理参考工具 |
| `experiments/cross-era/` | CrossEraCombat 管理插件、伤害观察探针、阶段02实验数据包与配置示例，默认不启用 |
| `source/` | 全部收录源码、设计参考、OCM 工程及各自许可；用于复现和研究 |
| `licenses/` | 许可汇总；各第三方原文件同时保留在源码中 |

所有玩法分别选择安装。包内没有自动启用实验插件或一键覆盖现有服务器的启动脚本，也没有玩家账号、背包或存档进度。

## 2.10 独立大厅与起床战争

使用正版 Java 26.4.1、JDK 25 和 Python 3.11+。服务器程序、地图和配置另备。新入口为 Velocity → 常驻大厅 → 一个按需游戏服。默认玩法为经典起床战争，成员请求进入后才启动游戏服。其他玩法按需安装并登记。网络版和 26.3 独立版不要共用目录、世界或玩家数据。

### 从空目录安装

1. 解压到新的暂存目录。核对包的 SHA-256、`package-manifest.json` 逐文件大小和摘要。在另一空目录准备运行根目录，按原层级复制 `network/` 的四个子目录。代理只装 Proxy，大厅和起床分别装 Lobby 和 Gamemode_BedWars，Core、Menu、Players 两边相同。两个 `world/datapacks/caotaicup-menu.zip` 都要保留，不重复安装旧菜单。不要把 `source/`、实验探针或旧插件扔进 plugins。
2. 依照包内 `source/platform/README.md` 另取 Velocity 4.4.1 build 1 和 Purpur 26.4.1 build 2668，核对摘要。将程序分别命名为 `proxy/velocity.jar`、`lobby/purpur-26.4.1-2668.jar` 和 `game/purpur-26.4.1-2668.jar`。在空白测试实例准备好依赖及配置后再接插件。大厅地图另备，配置出生点和地面。使用 Dempedius 时从作者页单独获取，只用副本。起床等待世界名为 `world`，出生处应有实心地面和两格净空。
3. 配置代理和后端。仅代理执行正版登录，开启强制密钥认证、MODERN 转发，关闭 BungeeCord 插件消息通道。为本套实例独立生成转发密钥并在两个后端启用 Velocity 正版身份转发。仅绑定本机：代理 32900、大厅 32901、起床 32902，资源包 32903。白名单和权限文件均用正版 UUID，空白名单拒绝全部连接。不要将本机后端端口开放给外部。
4. **先安装一张主图。** 工具需安装 PyYAML（本机验证 6.0.5，建议使用独立 Python 环境），来源、固定版本与授权见 `source/bedwars/README.md`。以下从解压目录执行，输出位置必须不存在。示例以精灵战争作为首图，再可选加风车山谷；也可以只拿风车山谷，改为输出到主目录并加 `--primary`。不要在已有插件数据目录上执行。

```text
python -B source/bedwars/tools/prepare_map.py elves <原始ZIP> <运行根目录>/game/plugins/CaotaiCupGamemode_BedWars --primary
python -B source/bedwars/tools/prepare_map.py windmill <原始仓库目录> <运行根目录>/game/plugins/CaotaiCupGamemode_BedWars/maps/windmill
```

5. 两个后端强制使用 `http://127.0.0.1:32903/caotaicup.zip`，`resource-pack-sha1` 取清单的 `provenance.network.resourcePackSha1`。同机 CS2 的手动及 systemd 入口须先接入 `source/platform/host/cs2_slot.py`，参数及同系统要求见包内 `source/platform/README.md`。由 `python -B source/platform/host/stack.py <运行根目录>` 启动。连接本机入口 `127.0.0.1:32900`，在大厅用 Esc 或指南针进入起床；候场右键羊毛选队、染料准备，指南针查看玩法和战绩。至少两人分属两队，由管理员开始本局。按实际部署环境复核正版登录和跨服体验。本机回环资源包地址不适用于远程客户端。

大厅娱乐依赖原大厅点位和地形，入口在公共大厅指南针。使用自建地形时可在 `lobby/plugins/CaotaiCupLobby/config.yml` 设置 `entertainment: false`。保留大厅世界玩家数据中的个人最佳和 `control/preferences/` 中的个人设置。音乐设置隐藏，无需准备曲目。

启用原版白名单的后端还要分别维护 whitelist.json（正版 UUID 与玩家名）。包括大厅、起床及 modes/ 下每个启用的玩法。首次运行后检查实际生成的 server.properties；只写代理的 control/whitelist.txt 不足以保证能进入目标后端。

### 管理员切换玩法

按需将 `optional/modes/<玩法ID>/` 复制到新建的 `<运行根目录>/modes/<玩法ID>/`。每个子目录已带公共三插件、该玩法插件和 Esc 数据包。补齐与 game 一致的服务端及转发、端口、资源包配置，按 `source/platform/README.md` 的相应章节准备独立世界和插件配置。核对完成后，只把已装好的条目从 `optional/modes.example.toml` 合入 `control/modes.toml` 的同一个 `[games]` 表，重启整组。不要复制正在使用的起床世界、插件目录或玩家数据。

在主大厅右键向导或使用指南针，点当前玩法直接进入，管理员点其他已配置玩法即切换。切换玩法只在大厅进行。切换将中止当前比赛且不记战绩。原游戏服全员（含旁观者）先回大厅，目标就绪后随发起管理员自动进入；其他大厅玩家留在大厅，途中断线者自行重进。目标启动失败时留厅重选。接入约定见包内 `source/platform/README.md`。

- **九款竞技玩法**：地形武器（`terrain`）和爆破球（`blastball`）可供 2～12 人对战；连锁爆破（`chain`）、引力战争（`gravity`）、有生命的灾难（`disaster`）、弹射竞技（`ricochet`）、飞钩大乱斗（`grapple`）、方块吞噬者（`devour`）及重力竞技场（`vector`）为 2～10 人。每款三张内置地图，无需下载场地。独自一人时可在候场点靶子练习。分类大厅由管理员开局；未配置分类目录时按各玩法的准备条件开局。
- **灵空战锋和两款坐垫战争**：用指南针或 Esc 打开菜单。未配置分类目录时，全员准备且阵容符合要求后倒数 5 秒。分类大厅由管理员开局，人数和阵容要求不变。分别保留各插件的 `network-history.db` 和旁文件。详见包内 `source/platform/README.md` 的「网络版玩家指南」。
- **跨时代 PvP**：默认关闭，启用前按下文[跨时代实验与 OCM](#跨时代实验与-ocm)备齐依赖和独立地图。

### 可选：复古起床

1. **只玩经典**：安装可用的经典主图即可。主包不带世界，经典六图扩展也不包含复古世界。没有复古图时，不显示模式切换按钮，不影响经典开局。若连经典主图也没有，先完成上面的主图安装。
2. **增加复古图**：沿用起床插件，无需在大厅登记新后端。正常停服并备份后，保留经典主图，在 `game/plugins/CaotaiCupGamemode_BedWars/maps/<新目录>/` 内放入有使用权限的复古地图副本。该目录下应有 `arena.yml` 和 `template/region/`；配置顶层设 `enabled: true`、`mode: retro`，地图 id 必须唯一。床位、铜炉、银金点等需按 `source/bedwars/README.md` 配置，不能只修改经典地图的模式名。
3. **核验**：在隔离实例中启动，管理员在等待区右键比较器 → 模式、队数与地图 → 复古 → 选择队数及地图 → 确认。切换会重置选队和准备。进入后按已安装的 2、4、8 队图逐队检查床位、村民商店、铜炉、银金点和箱墙位置，打一局后切回经典，确认经典商店和装备已恢复。
4. **缺图与回退**：没有配置文件、未启用或缺少模板目录的可选地图不会供选择。点位校验失败时检查启动日志；保留有效经典主图可退回经典。要撤回复古，先停新局，等玩家退出后正常停服、备份，在该复古图自己的配置里设 `enabled: false`，重新启动并验证经典开局。不要删除世界、战绩或覆盖玩家新进度。需要回退程序时按下方升级流程成套还原。

### 地图与升级

- MC 主包不包含任何世界。精灵战争适配两队，原图非商业许可；风车山谷适配八队，保留上游 AGPL 许可和来源。独立的经典六图扩展包含两队、四队、八队各两张。已有主图时，将扩展中选定的 `maps/z29_*` 目录放到起床插件的 `maps/` 下。首次安装也可将任一新图单独复制为起床插件数据目录，在这份副本的 `arena.yml` 顶层增加 `waiting-world: world`，不要在 maps 下再装同名图。没有配置的队数不会出现在选图列表里。
- 起床 2.10.0 在原 history.db 内新增经典、复古各自的累计和最近记录表。保留已有总战绩及对局去重记录；未记录模式的旧局不拆分。
- 停止接收新局，确认无在局玩家并正常停服后再备份。分开保留程序与配置、世界与玩家、白名单及角色、恢复快照、商店和战绩、资源包。先在新目录还原验证，再切换程序。回退时保留新产生的数据与故障现场，兼容才复用最新数据，不兼容则停在隔离状态；不要把老快照直接盖回去。
- 下文为旧实例和独立实验的安装说明。这些独立实例不会自动接入 26.4.1 大厅。

## 坐垫战争 A

1. 准备 Java 25 与兼容 Paper API 26.3 的独立测试实例，先验证服务端本体能够正常启动。
2. 将 `cushion-wars/cushion-wars-a/plugins/CushionWarsProbe-0.1.0.jar` 放到该实例的 `plugins/`；将 `cushion-wars/cushion-wars-a/datapacks/` 下的 `cw-entry.zip` 和 `cw-maps-menu.zip` 放到对应独立世界的 `datapacks/`。
3. 由管理员启动或重启该测试实例，检查插件加载及 `/cw help`、`/cw status`。原版 Java 客户端即可参加，不要求客户端 Mod。
4. 管理员设置每队人数 `/cw size N`（1—8）；按游戏提示入队和开局。完整规则及当前试玩边界见 `source/cushion-wars/cushion-wars-a/`。

旧 `cushionwars-a.zip` 地图层已退役，新安装不要添加；已有实例升级前备份世界，停服后仅移出旧地图数据包及 cw-autoverify/cw-maptest，保留世界存档和插件模板。菜单包只需安装一份（shared/ 中的是同一份）。

插件建图命令会在棋盘范围内清理并重建方块，因此应使用专门的世界；在已有世界试用前先做好备份。诊断数据包只在隔离验证时按需装入，避免自动测试干扰真实对局。

## 坐垫战争 B

`cushion-wars/cushion-wars-b/plugins/CushionWarsRealtime-0.1.0.jar` 是独立即时制插件，使用 `/cwb`。需要 Java 25 与兼容 Paper API 26.3 的服务端；设置 `-Dcw.map=cushion-wars-b`，并显式配置有效世界和棋盘位置后才启用。默认不匹配地图时保持待命。

它支持 1v1～8v8 同步行动、个人 AP、90 秒截止与缩圈。规则/API 替身检查已经通过，真实服务端、多人交互和恢复仍待验收。按 `source/cushion-wars/cushion-wars-b/README.md` 逐项准备，不同时启用 A 与 B，不覆盖已有玩家世界。

2.2 起包内 A/B 分目录；升级时按各自路径选择组件，不把新增目录整层覆盖到旧安装目录。

## 灵空战锋

将 `spirit-sky/plugins/CaorenSpiritSky.jar` 安装到所选 Paper 26.3 测试实例。按 `spirit-sky/map-template.json` 从指定的 v2.2.3 Release 下载原创地图模板并校验 SHA-256，解压到新世界目录；配置插件世界名后执行 `/sss admin validate`。默认世界为空，对局不会自动开始。完整规则、安装和少人数测试说明见 `source/spirit-sky/README.md`。

当前地图为粗模；八人客户端、载具操控、长期兵线性能、平衡和连续两局仍待用户验收。不要在未备份的现有世界上覆盖安装。

## 本地游玩地图

第三方小游戏合集及其数据包源码、下载工具不随本包分发。管理员自行准备合法取得的地图。通用地图管理工具不绑定任何第三方地图，使用前按自己的地图 ID 配置菜单和元数据。

## 跨时代实验与 OCM

**26.4.1 网络练习场**：安装 `optional/modes/crossage/` 中的适配插件及 `CrossEraCombat-0.1.0-dev.jar`。在此后端另备以下文件：

- 匹配 26.4.1 的 `plugins/OldCombatMechanics.jar`，以及 `plugins/OldCombatMechanics/config.yml` 和 `plugins/CrossEraCombat/config.yml`。核对实验开关和允许的世界。
- 与场地配置对应的独立地图，根目录应有 `world/level.dat`。核对出生点、练习场与回厅，再启用 `crossage`。

**独立实验**：下列组件仅用于测试实例。

`experiments/cross-era/plugins/CrossEraProbe-0.0.1-stage03.jar` 仅观察伤害事件，不实现旧版战斗。阶段02数据包用于研究伤害标签，可能改变测试世界中的伤害行为，按单独实验实例选择安装。

`experiments/cross-era/plugins/CrossEraCombat-0.1.0-dev.jar` 新增 old/modern 规则管理与观察日志，依赖独立 OCM v2.8.0。默认 `experimental-enabled: false`，必须明确世界允许列表；示例配置不自动安装。它没有自研伤害重算，服务端管理检查通过不等于真实 1.8.9/26.3 战斗还原完成。按单实例、只加载当前地图插件的边界接入，详见 `source/cross-era-pvp/combat/README.md`。

OldCombatMechanics 的完整参考源码、原 MPL-2.0 许可和 Gradle Wrapper 位于 `source/third-party/old-combat-mechanics/`。本次以源码提供 OCM，不附其组合 JAR；需要时按该工程构建并保留相关依赖的来源和许可。

## 地图菜单和管理工具

`shared/datapacks/cw-maps-menu.zip` 是地图菜单数据包；`shared/tools/` 是现有 Linux 多世界容器部署的参考工具。切图会重启相应 MC 实例并使玩家短暂断开。部署者应先按自己的目录、服务名称、权限和地图注册方式调整；普通单世界测试不要求安装这些管理工具。

## 复现、许可与版本

`package-manifest.json` 记录本包相对路径、大小、SHA-256、来源与组件状态。2.10.0 的代理、大厅、公共组件、起床与已启用的可选网络玩法须成套更新。独立版坐垫插件仍为 0.1.0，观察探针仍为 stage03。整体版本以本包清单 version 为准。

2.10 起请按组件查看源码目录的 LICENSING.md 和各模块 LICENSE。运行修改版 AGPL 玩法时，请向远程交互玩家显著提供免费获取该版本对应源码的入口。OCM 源码保留 MPL-2.0；Gradle Wrapper 保留原许可。第三方内容保留各自许可。

源码中的部署历史描述原环境，当前打包安装步骤以本文件为准。本包提供代码和安装内容，真人游戏体验仍按各玩法状态分别验收。
