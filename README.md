# CaotaiCup / 草台杯

[![默认许可：GPL-3.0-only](https://img.shields.io/badge/Default-GPL--3.0--only-blue)](LICENSE) [![自研服务端：AGPL-3.0-only](https://img.shields.io/badge/Server-AGPL--3.0--only-blue)](LICENSES/AGPL-3.0-only.txt) [![MC 平台：MPL-2.0](https://img.shields.io/badge/MC%20Platform-MPL--2.0-green)](mc/platform/LICENSE)

草台杯是一个面向自定义比赛和朋友间娱乐对局的社区项目，包含 **Counter-Strike 2（CS）** 与 **Minecraft Java（MC）** 两个板块。

CS 提供赛事组织、身份玩法、娱乐模式和服务器工具；MC 提供经典与复古起床战争、坐垫战争等自研玩法。官网提供 Windows 客户端下载、更新、使用指引和隐私说明。仅授权管理员可从客户端主持，普通玩家也可通过已开放网页参赛的同一大厅加入。CS 大厅支持竞技、异能和 RUSH；规则轮盘、随机乱斗、生化模式和非对称竞技在服务器确认插件可用后开放。单挑、自由死斗和无限热身有独立的游戏内入口。MC 服务器内容独立安装。

[草台杯 v2.10.1 更新说明](docs/releases/v2.10.1.md) · [自建服 Windows 客户端与发行包](https://github.com/GrassBl0ck/CaotaiCup/releases) · [官网客户端与增量更新](https://caorencup.icu/desktop-update)

**本版重点**：[异能 13 职业与战绩](cs/README.md#210-异能与战绩) · [娱乐图鉴进度](desktop-client/README.md#图鉴进度和战绩) · [九款 MC 竞技玩法](mc/README.md#2100-游玩入口)

[CS 板块](#草台杯-cs) · [MC 板块](#草台杯-mc) · [部署与下载](#部署与下载) · [致谢与仓库引用](#致谢与仓库引用)

## 草台杯 CS

使用 v2.9.1 或更高版本的客户端登录后，可从「战绩中心」查看历史比赛、逐回合表现和好友交锋，也能收藏和比较随机乱斗构筑。需服主启用配套的桥接采集和网站存储。旧版「战绩与录像」入口仍保留。

### 比赛与身份玩法

普通游玩：管理员开放直连后，先登录 Steam，再打开客户端点「进入游戏」，无需注册草台杯账号。若官网首页提供直接游玩入口，连接和复制指令也跟随同一个开关。

参赛：用邮箱登录客户端，在首页右上角「账户中心」核对 Steam 账号并点「绑定此账号」。显示「已登记」时，先等管理员开放直连，用同一 Steam 账号点首页「进入游戏」，进服一次关联旧档案。绑定完成后点「进入房间」→「加入比赛」，竞技和异能还要点「准备」。

自建站可按需启用浏览器参赛，见[网站部署](docs/deployment/03-web.md)。

网站与游戏服务器通过桥接插件同步比赛状态，支持从组队到结算的完整流程：

**加入大厅 → 队长选择与 Roll 点 → 队长选人 → 地图 Ban/Pick → 阵营选择 → 赛前设置 → 正式比赛 → 赛后结算。**

只有采用卧底规则的对局才进行身份分配和赛后指认。身份玩法包含士兵、卧底和侦探。卧底通过九宫格任务板完成任务、获取连线得分，并在赛后面对其他玩家的指认；桥接插件同步比分、回合事件和个人战绩。

具体判定和分值见 [CS 完整规则](docs/rules/caotai-cup-full-rules.md)。

### 游戏模式与娱乐功能

客户端大厅由[授权管理员账号](docs/deployment/03-web.md#2-本机首次启动)主持。竞技和异能先准备、分队、选图、选边；大厅可选的娱乐模式直接开始热身。

游戏内开赛时，管理员用 `/gm <模式>` 选择一次。准备期间换图、改参数或开赛检查未通过，处理好后直接用 `/gm start` 或 `/<模式名> start` 开始，例如 `/random start`。用 `/gm stop` 取消准备。

随机乱斗和规则轮盘各自记住本服最后保存的赛前设置，客户端和游戏内开赛都用这一份。管理员在[我的预设](desktop-client/README.md#我的预设)里保存或分享整套参数；想恢复服主配置，选好模式后用 `/random reset` 或 `/chaos reset`。

| 内容 | 简介 |
|---|---|
| 竞技模式 | 切回默认竞技规则，统一管理模式状态与比赛配置。 |
| 规则轮盘 | 42 套完整玩法决定胜负目标，每组再搭配 0～3 条小修改。冻结时揭晓，输入 `/chaosinfo` 回看。管理员可在开赛前选预设，或用 `/ccmenu_admin` 指定下一组。[轮盘说明](cs/game-plugin/PluginSplit/CaotaiCupGamemode_Chaos/README.md) |
| 非对称竞技 | 双方可以人数不同；技能点只在此模式启用时使用。 |
| 单挑 | 管理员用 `/gm duel` 选择一次，换图、改回合后用 `/duel start` 或 `/gm start` 开始。玩家用 `/gm duel help` 查规则。客户端可查看历史单挑。[单挑说明](docs/duel-mode-test-flow.md) |
| RUSH | 独立 RUSH 模式，包含需要配套地图资源补丁的决胜局规则。 |
| 异能模式 | 默认开放 13 个职业。选边后可在禁选期间进服，按提示选职业并确认。用 `/ability_me` 查职业，`/ult` 发动主动技能，`/charge buy` 买充能。[职业与规则](docs/rules/caotai-cup-full-rules.md#77-异能模式) |
| 生化模式（待验收） | 独立模式，开放 10 张原版地图首测，至少 3 名真人选队后开打。少数守卫对抗会复活的感染者；不等同于娱乐规则中的同名示例。 |
| 随机乱斗 | 在 24 回合爆破中积累强化券，冻结时从 71 张强化中抽取候选，买牌或升级。每 4 回合可定向升级，换边保留构筑。[标准局与预设](docs/random-brawl/README.md) |
| 娱乐规则修改 | 血量、伤害、友伤、经济、弹药、FOV、多段跳、击退、火疗、烟雾、射速、头部缩放和体型循环缩放等，可按需组合。 |
| 自由死斗与无限热身 | 开机进入不限时的真人自由死斗，用原生购买菜单选本阵营枪械，不买投掷物，备弹无限但仍需换弹。管理员可用 `/gm warmup` 切到无限热身，`/gm stop` 或正式赛结算后也回热身。 |
| CS2 小游戏 | `/minigames` 查可用项目，`/snake` 玩贪吃蛇，`/tetris` 玩俄罗斯方块，按 Tab 退出。详见[组件说明](cs/mini-games-plugin/README.md)。 |

规则轮盘、非对称竞技和随机乱斗的房间选项仅在服务器报告对应插件已加载后显示。轮盘没有配套画面资源时，仍可在聊天里看结果。

随机乱斗和规则轮盘共用「娱乐图鉴」。在桌面客户端登录并关联 Steam 后，可在房间里筛选没玩过的强化、轮盘玩法和小修改，查看强化最高等级及相关战绩。进服后可用 `/ccmenu` 或 `/atlas` 搜索名称和效果。首次参与每种模式时最多读 30 秒，读完或跳过后另算正常冻结时间。赛后用 `/results` 查看本场回合与荣誉。

生化的玩家玩法与主持入口见[玩法说明](docs/gameplay.md#生化模式待验收)；可用地图见玩法说明和房间提示。

随机乱斗与规则轮盘的多人实机及完整客户端游玩仍待验收。各模块说明和[版本记录](docs/releases/)列出已验证范围。

### 菜单与玩家工具

- **游戏内帮助**：`/helpall` 打开总导航，`/mod` 查规则与效果指令，`/ccmenu` 默认打开「本局与常用」，只显示当前模式可用的操作。管理员用 `/ccmenu_admin` 的「快捷指令」按用途管理服务器，用 `/combat` 调整战斗参数。
- **伤害查询**：用 `/cchp` 或 `.hp` 查看本回合造成的伤害，结果只发给本人，需符合本局设置。
- **换肤**：游戏内及客户端换肤入口，武器、手套、探员等配置由换肤组件管理。
- **音频与显示**：全服音效、个人音量、雷达颜色与血量显示等工具。
- **网站服务**：支持客户端登录、比赛房间、身份与任务面板、战绩和积分展示。
- **Windows 桌面客户端**：首次使用时阅读 2 分钟公约，确认后进入首页。右上角「使用指引」介绍登录、绑定和参赛流程，房间可直接打开本局玩法手册。详见[客户端说明](desktop-client/README.md)。

源码、组件划分与测试入口见 [CS README](cs/README.md)；功能与常用指令见[玩法说明](docs/gameplay.md)和[常用命令清单](docs/caoren-game-commands.csv)。

## 草台杯 MC

使用 Minecraft Java 26.4.1 正版账号进入大厅。右键指南针选择游戏，绿宝石打开个人设置。大厅跑酷和 30 秒打靶只记录个人最佳。局中按 Esc 查看菜单，点木门或输入 `/l` 回厅；需要退赛时先确认。

**九款竞技玩法**都有三张内置地图。地形武器、爆破球支持 2～12 人，其余七款支持 2～10 人。一个人时可在候场点靶子练习。管理员可选图，未指定时逐局轮换。详见[玩法、人数与指令](mc/README.md#2100-游玩入口)。

| 玩法 | 简介 | 当前状态 |
|---|---|---|
| [地形武器](mc/terrain/README.md)、[爆破球](mc/blastball/README.md) | 用地形枪拆地搭桥、救回队友，或把倒计时中的球打到对方半场。 | 可选，每款独立安装。 |
| [七款竞技玩法](mc/platform/arena/README.md) | 连锁爆破、引力战争、有生命的灾难、弹射竞技、飞钩大乱斗、方块吞噬者、重力竞技场。 | 可选，每款独立安装。 |
| [经典起床战争](mc/bedwars/README.md) | 守床、收集资源并淘汰其他队伍。右键羊毛选队、染料准备，至少两人分属两队，由管理员开局。 | 大厅默认玩法，六图扩展独立安装。 |
| [复古起床战争](mc/bedwars/README.md#复古模式) | 采集铜、银、金，升级铜炉，用箱墙保护床。 | 服主安装兼容地图后，管理员在候场右键比较器切换。按已装地图开放 2、4、8 队，复古地图不随包分发。 |
| [坐垫战争 A：回合制](mc/cushion-wars/cushion-wars-a/README.md) | 围绕坐垫、行动点、战斗与缩圈展开的红蓝对抗；支持人数调整和地图模板编辑，玩法与棋盘由插件管理。 | 已有服务端运行记录，真人完整对局仍待验收。 |
| [坐垫战争 B：即时制](mc/cushion-wars/cushion-wars-b/README.md) | 双方同时行动，使用个人行动点与限时缩圈规则，支持 1v1～8v8。 | 本地验证完成，真实服务端与玩家试玩待验收。 |
| [灵空战锋](mc/spirit-sky/README.md) | 4v4 五职业对抗，包含基地、哨站、兵线与快乐恶魂载具，支持管理员少人数测试。 | 首版粗模，真实八人对局、长期性能与平衡待验收。 |
| [跨时代 PvP](mc/cross-era-pvp/README.md) | 在练习场对比连续出剑和现代蓄力近战。 | 实验，默认关闭。另备适配的 OldCombatMechanics 和地图。 |

在起床战争的「战绩与排行」里可分别查看经典和复古；没有记录模式的旧局只计入总战绩。复古地图由服主另备，经典六图扩展按 AGPL-3.0-only 单独提供。

[公共大厅](mc/platform/README.md#大厅与玩法入口)常驻，同一时间只连接一个按需启动的游戏服。管理员从大厅选择其他已启用的玩法即可带队切换。分类大厅版由管理员开局；普通大厅按各玩法的准备条件开局。[灵空战锋与坐垫战争的选队、重连和战绩](mc/platform/README.md#网络版玩家指南)与旧版独立入口分开。

同机 CS 和 MC 可分别启动、停止或同时运行。服主请按[MC 安装说明](mc/INSTALL.md)选择所需模块，独立版 26.3 的世界和存档另行保留。

## 部署与下载

第一次开服请从[完整部署指南](docs/deployment/README.md)开始，按需要选择 CS、MC 和网站组件。已发布的版本包在 [GitHub Releases](https://github.com/GrassBl0ck/CaotaiCup/releases) 下载；主线源码可能包含尚未进入发行包的改动。

| 组件 | 发行包 | 安装说明 |
|---|---|---|
| CS 服务器插件 | `CaotaiCupServer-服务器插件合集-vX.Y.Z.zip` | [CS 开服与组件安装](docs/deployment/04-cs.md) |
| 共用网站 | `CaotaiCupWeb-网页端-vX.Y.Z.zip` | [网站部署](docs/deployment/03-web.md) |
| MC 服务器内容 | `CaotaiCupMC-服务器内容-vX.Y.Z.zip` | [MC 开服](docs/deployment/05-mc.md) · [组件安装范围](mc/INSTALL.md) |
| Windows 客户端 | 自建服 MSI，另行安装 | [站点设置](desktop-client/SERVER-SETUP.md) · [玩家使用](desktop-client/README.md#玩家使用) |

CS 服务器、MetaMod、CounterStrikeSharp、MultiAddonManager 与 MC 服务端本体按指南单独准备。2.8 的管理员功能和贪吃蛇随仓库构建，不必单独安装 SimpleAdmin、其配套菜单组件或 CS2Snake。选择同版配套组件，升级前备份配置、数据库和玩家存档。**从 2.10.0 及更早版本升级 CS2 请先移出旧插件组，避免两套程序并存。** 见 [升级说明](docs/deployment/04-cs.md)。

- [准备环境](docs/deployment/02-environment.md)：运行依赖与操作系统准备。
- [账户与邮箱](web-command-center/ACCOUNT-SETUP.md)：网站注册、账号恢复和 SMTP 配置。
- [网站与游戏联通](docs/deployment/06-integration.md)：桥接、身份验证与功能检查。
- [公网连接与 HTTPS](docs/deployment/07-networking.md)：端口、域名与网络排错。
- [维护与升级](docs/deployment/08-maintenance.md)：备份、日志、更新和回滚。
- [从源码构建](docs/deployment/09-source-build.md)：编译与构建入口。

草台杯 CS2 服务端仅支持 **Linux x86_64**。在 Windows 电脑上开服，推荐用 **WSL2** 运行 Ubuntu 24.04。[Windows 开服步骤](docs/deployment/02-environment.md#wsl2)。Ubuntu 从空机器部署的完整流程仍待实测；具体证据范围见[部署验证状态](docs/deployment/10-reference.md)。历史更新说明集中在 [docs/releases/](docs/releases/)。

## 致谢与仓库引用

感谢以下项目的作者、维护者和贡献者，以及参与草台杯测试与反馈的玩家。

### 代码与实现参考

| 项目 | 草台杯中的用途与署名 |
|---|---|
| [fidarit/cs2-DoubleJump](https://github.com/fidarit/cs2-DoubleJump) | 二段跳模块参考、改写了 fidarit 的相关逻辑；保留 MIT 版权与许可声明。 |
| [oqyh/cs2-ESP-Players-GoldKingZ](https://github.com/oqyh/cs2-ESP-Players-GoldKingZ) | 透视发光模块参考、改写了 oqyh / GoldKingZ 的实现思路和相关逻辑，已取得原作者明确许可。 |
| [Nereziel/cs2-WeaponPaints](https://github.com/Nereziel/cs2-WeaponPaints) | 换肤组件基于 Nereziel、daffyy 的上游项目改造；固定版本与修改说明见 [UPSTREAM.md](cs/game-plugin/PluginSplit/CaotaiCupQOLs/CaorenWeaponPaints/UPSTREAM.md)。 |
| [kernitus/BukkitOldCombatMechanics](https://github.com/kernitus/BukkitOldCombatMechanics) | 跨时代 PvP 使用的战斗组件与参考源码，保留上游作者及 MPL-2.0 许可。 |

### 运行依赖与配套项目

| 项目 | 用途 |
|---|---|
| [CounterStrikeSharp](https://github.com/roflmuffin/CounterStrikeSharp) | CS2 插件框架。 |
| [Metamod:Source](https://github.com/alliedmodders/metamod-source) | CS2 服务端插件基础组件。 |
| [MultiAddonManager](https://github.com/Source2ZE/MultiAddonManager) | CS2 菜单、音频等工坊资源的加载与分发。 |
| [Paper](https://github.com/PaperMC/Paper) | MC 自研插件使用的服务端 API 与运行环境。 |

### 许可证

游戏内输入 `/ccsource`，或访问[源码与许可](https://caorencup.icu/source)查看各服务的版本与下载入口。服主请参阅[运行版本源码配置](docs/source-access.md)。

Copyright (c) 2026 CaotaiCup Contributors

自 2.10 起，公开自研代码默认采用 [GPL-3.0-only](LICENSE)。各模块的具体许可如下。

| 模块 | 适用许可 |
|---|---|
| [CS2](cs/README.md#许可证) 自研服务端插件（含 Core、玩法、菜单、QOL、对决和桥接）及原生服务端组件 | [AGPL-3.0-only](LICENSES/AGPL-3.0-only.txt) |
| CS2 共享契约 `CaotaiCupContracts` 和共享配置 `ModeConfigs/` | [GPL-3.0-only](LICENSE) |
| [网站](web-command-center/LICENSING.md)后端（`src/`） | [AGPL-3.0-only](LICENSES/AGPL-3.0-only.txt) |
| 网站前端（`pages/`、`public/` 中的自研代码）、桌面客户端和通用工具 | [GPL-3.0-only](LICENSE) |
| [MC 公开玩法](mc/publication.json)的自研代码 | [AGPL-3.0-only](LICENSES/AGPL-3.0-only.txt) |
| [MC 平台框架和公共接口](mc/LICENSING.md) | [MPL-2.0](mc/platform/LICENSE) |

MC 玩法的授权按[逐项清单](mc/publication.json)确认，仅标为 `public` 的玩法纳入公开发行。

分发二进制时，请随附适用的许可声明，并按相应条款提供对应源码。运行修改过的 AGPL 服务时，须向所有通过网络与其交互的用户显著提供免费获取实际运行版本对应源码的入口，包括所需的构建和安装脚本。

此前按 MIT 发布的版本仍适用[原许可](LICENSES/Legacy-MIT.txt)。第三方组件保留各自许可：

- CS2MiniGames（含 CS2Snake 派生功能）使用 [GPL-3.0](cs/mini-games-plugin/LICENSE)，见[贪吃蛇来源](cs/mini-games-plugin/UPSTREAM-CS2SNAKE.md)。
- SimpleAdmin 与 FunCommands 派生组件使用 [GPL-3.0](cs/admin-plugin/LICENSE)，见[管理员组件来源](cs/admin-plugin/UPSTREAM.md)。
- CaorenWeaponPaints 及本项目对它的修改使用 [GPL-3.0](cs/game-plugin/PluginSplit/CaotaiCupQOLs/CaorenWeaponPaints/LICENSE)。
- OldCombatMechanics 使用 [MPL-2.0](mc/third-party/old-combat-mechanics/LICENCE)。

其他第三方文件以随附版权与许可声明为准。再分发相关组件时，请一并保留署名、许可证及相应源码获取方式。

草台杯是社区项目，与 Valve、Steam、Mojang、Microsoft 及所引用项目的官方团队无隶属关系。
