# 草台杯 CS 板块

[战绩中心配置、旧档迁移和索引校验](../docs/deployment/cs-records.md) · [客户端入口](../desktop-client/README.md#战绩中心)

草台杯 CS2 服务端仅支持 **Linux x86_64**。在 Windows 电脑上开服，推荐用 **WSL2** 运行 Ubuntu 24.04。先[准备环境](../docs/deployment/02-environment.md#wsl2)，再按 [CS 开服指南](../docs/deployment/04-cs.md)安装。Windows 玩家客户端照常使用。

此目录管理 CS2 插件源码。网站、账号和比赛房间位于 `web-command-center/`。普通服须由管理员开启直连入口。官网客户端请在「账户中心」点「绑定此账号」。开放网页参赛的站点可用 `/ccbind` 获取一次性网页登录码；支持旧版绑定的站点可用 `/ccbind bind` 生成绑定码。正式房间按本场报名、分队和进服状态准入。

| 目录 | 内容 |
|---|---|
| `game-plugin/`、`game-plugin.Tests/` | 娱乐插件与已拆分模块、相关测试 |
| `mini-games-plugin/` | 俄罗斯方块、贪吃蛇和相关测试，见[贪吃蛇来源与迁移](mini-games-plugin/UPSTREAM-CS2SNAKE.md) |
| `admin-plugin/` | SimpleAdmin、FunCommands 及共享 API 的固定版本派生源码，见[来源与兼容说明](admin-plugin/UPSTREAM.md) |
| `duel-plugin/`、`duel-plugin.Tests/` | 单挑模式 `CaorenCupGamemode_Duel` 及测试；保留原工程名，由 `/gm duel` 选择 |
| `web-bridge/CaorenCupPlugin/`、对应 `.Tests/` | CS2 与网站的可信桥接、游戏身份码、比赛状态 |
| `weaponpaints-plugin/` | 保留的既有文件；当前换肤实现仍在 `game-plugin/PluginSplit/CaorenCupQOLs/CaorenWeaponPaints/` |

2.7 将单挑纳入游戏内模式管理。升级时不要同时加载旧 `CaorenDuel` 和新模式插件。服务器插件的构建项目与安装目录以[发行清单](../scripts/server-package-manifest.json)为准。

2.9 随机乱斗标准局打满 24 回合，冻结期购买和升级强化。71 张卡分蓝、紫、金三档；管理员可改经济预设、冻结时间与启用池。定向升级、锁牌、退牌与主动槽操作见[随机乱斗说明](../docs/random-brawl/README.md)。

**2.9.2 赛前设置**：随机乱斗和规则轮盘分开保存，同一游戏服的所有管理员共用。客户端和游戏内开赛读取同一份参数，停赛、换图或重启仍保留。管理员选好模式后用 `/random reset` 或 `/chaos reset` 恢复对应服主配置。详见[指令和示例](../docs/gameplay.md#随机乱斗与规则轮盘)及[预设分享](../desktop-client/README.md#我的预设)。

首次开火、受伤和死亡相关代码提前准备，单挑减少重复查找刀型，降低乱斗扫描预警的额外开销。实机掉刻和网络丢包仍需在对局中复测。

2.8 新增独立的死斗与热身模式。Core 负责模式切换及正式赛首回合计时，现有菜单负责显示玩法指引和管理员快捷操作。管理员用 `/ccmenu_admin`（简写 `/ca`）打开快捷指令。玩家用 `/ccmenu`（简写 `/cm`）打开「本局与常用」，用 `/ccvote`（简写 `/cv`）查看投票。旧指令和原有键位继续兼容。按本局设置，可用 `/cchp` 或 `.hp` 查询自己的伤害。

### 2.10 异能与战绩

异能按竞技流程开赛，默认开放全部 13 个职业，5v5 默认每队禁用 1 个。选边后可在禁选期间进服，两队轮流选职业，同队不重复，伊斯塔露全场限一人。用 `/ccmenu` 查看禁选并确认，`/ability_me` 核对职业，`/ult` 释放主动技能。购买时间内在购买区用 `/charge buy` 买充能。重连按本人原座位恢复，赛后可逐回合查看职业、技能和充能购买记录。[完整规则](../docs/rules/caoren-cup-full-rules.md#77-异能模式)

桌面端娱乐图鉴可按个人战绩查看体验进度、筛出没玩过的强化或轮盘规则、定位历史回合。轮盘详情增加各玩法单独采集的表现。旧记录没有的数据标作待确认。

v2.8.4 的生化模式（`infection`）在 10 张原版地图开放首测。至少 3 名真人选队后开打，完整多人对局待验收。参见[地图与指令](game-plugin/PluginSplit/CaorenCupGamemode_Infection/README.md)和[版本安装说明](../docs/release-installation.md)。

随机乱斗与规则轮盘共用 `CaorenCupEffects`，个人状态由 InGameMenu 显示。构建统一使用 .NET 10 和仓库根目录 `Directory.Build.props` 中指定的 CounterStrikeSharp.API。环境组合与验收范围见[版本记录](../docs/deployment/10-reference.md)。

2.9 规则轮盘每组从 42 套完整玩法中抽一套，按五档概率搭配 0～3 条小修改。默认每回合换组，「注意脚底」连续两回合交换身份。可选预设、分别编辑玩法池与 56 条小修改池；局内调整从下一组生效。见[抽取与管理说明](game-plugin/PluginSplit/CaorenCupGamemode_Chaos/README.md)。

两模式各自记住玩家的阅读状态。首次指引最多 30 秒，之后保留正常冻结时间。用 `/cchelp` 重看、`/cchelp reset` 重置当前模式、`/atlas` 查图鉴、`/results` 看本场结算。管理员成功修改比赛时，全服红字说明实际改变和生效时机。

两模式须配套更新 Core、Contracts、玩法插件、娱乐效果模块、InGameMenu 与工坊资源；客户端房间设置经游戏桥接传给服务端。多人实机表现仍待验收。

自由死斗不等待热身、不计时。双方共用全图重生点，人少时适当集中，人多时分散。优先避开其他玩家的视线和自己上次的落点；找不到合适位置时保留游戏原生落点。

只用 CS2 的购买菜单选本阵营枪械，不买投掷物，备弹无限但仍需换弹。出生和重生发全甲与头盔、补足 $160000；击杀回 25 血，并补满护甲和当前弹匣。管理员可通过 `/gm stop` 切回无限热身。

2.8 不要求额外安装第三方功能插件；旧 SimpleAdmin、FunCommands、CS2Snake 与新版不可同时加载。现有功能开关和数据应留用，不应直接以仓库示例覆盖生产配置。维护窗口及回滚见[安装说明](../docs/release-installation.md#v280-安装与升级)。

从仓库根目录构建和测试：

```powershell
dotnet test cs/game-plugin.Tests/CaorenCup.GamePlugin.Tests.csproj -c Release
dotnet test cs/web-bridge/CaorenCupPlugin.Tests/CaorenCupPlugin.Tests.csproj -c Release
dotnet test cs/duel-plugin.Tests/CaorenDuel.Tests.csproj -c Release
dotnet test cs/mini-games-plugin/CS2MiniGames.sln -c Release
```

构建、打包入口在根 `scripts/`。异能职业池、禁选同步与开赛条件见[接入说明](../web-command-center/docs/ability-v223-integration.md)。

## 许可证

游戏中输入 `/ccsource` 查看源码与许可。

2.10 起，[CaorenCupCore](game-plugin/PluginSplit/CaorenCupCore/README.md)、自研玩法和 QOL、菜单、对决、桥接插件、其他自研服务端插件及原生组件采用 [AGPL-3.0-only](../LICENSES/AGPL-3.0-only.txt)。运行修改版时，须向通过网络与其交互的所有用户显著提供免费获取实际运行版本对应源码的入口，包含所需构建和安装脚本。

共享契约 `CaorenCupContracts`、共享配置 `ModeConfigs/` 和独立工具采用 [GPL-3.0-only](../LICENSE)。管理员插件（SimpleAdmin、FunCommands）、CS2MiniGames 和 CaorenWeaponPaints 派生组件保留 GPLv3。第三方代码和素材保留原许可及署名，见[仓库许可说明](../README.md#许可证)。
