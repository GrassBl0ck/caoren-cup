# 草台杯版本包安装说明

首次安装或升级时，请先按[服主地址配置](deployment/11-server-addresses.md)填写本站网址和游戏地址。

首次安装请按[完整部署指南](deployment/README.md)选择系统和组件。发行包根目录 `INSTALL.md` 的此链接由打包器指向随包的 `guide/docs/deployment/README.md`。草台杯 CS2 服务端仅支持 **Linux x86_64**。在 Windows 电脑上开服，推荐用 **WSL2** 运行 Ubuntu 24.04。见[环境准备](deployment/02-environment.md#wsl2)和[验证状态](deployment/10-reference.md)。

## v2.10.1 完整安装与升级

使用同版发行包。新装按下列入口操作，无需逐版套用历史补丁。升级请先保留配置、账号、战绩、世界和玩家存档，再按清单更新程序和资源。**从 2.10.0 或更早版本升级 CS2 时，先停服并将旧插件组移出加载目录，按新目录安装后再迁入配置和数据，不要直接覆盖。**

- **CS**：按 [CS 开服指南](deployment/04-cs.md) 安装 `addons/`、`cfg/` 和 `maps/`，保留插件分类层级及共享接口。桥接和小游戏已在服务器合集内。不要并行加载旧版单挑、旧管理员组件或独立贪吃蛇。菜单、投票和异能界面需要匹配的工坊资源 3810054981。RUSH 决胜局补丁单独准备。
- **生化领地**：升级时一并替换生化插件和插件目录内的 `maps/*.territory.json`，保留自己的玩法配置。原版地图由游戏提供。若提示导航或拓扑不符，请核对地图版本、散装导航文件和领地配置，勿只改摘要强行开赛。
- **异能**：默认开放 13 个职业。若调整名单，游戏服与网站须使用相同的配置；显式关闭的职业继续关闭。选边后可在禁选期间进服。详见[职业池与开赛条件](../web-command-center/docs/ability-v223-integration.md)。
- **网站与客户端**：按[网站说明](deployment/03-web.md)配置站点、邮箱、桥接和下载入口。官网版在客户端「账户中心」点「绑定此账号」。只有开放网页参赛的站点才提供网页登录码。自建服 Windows 客户端另装，按[站点设置](../desktop-client/SERVER-SETUP.md)填写本站地址。
- **MC**：使用独立 MC 服务器包。网络入口为正版 Java 26.4.1，默认起床战争；九款竞技玩法、灵空战锋、两款坐垫战争和跨时代实验按需启用。按[MC 安装说明](../mc/INSTALL.md)准备世界和依赖，旧版 26.3 另装。
- **对应源码**：网站 `/source`、游戏内 `/ccsource`、桌面客户端「更多 → 源码与许可」提供相应入口。核对随包 `SOURCE.md` 和各组件许可，按[运行版本源码配置](source-access.md)提供对应版本。

## v2.8.9 完整合集（历史）

启用网页参赛时，在普通服聊天框输入 `/ccbind` 获取网页登录码，`/ccbind bind` 获取绑定码。请同时更新网站与桥接插件。随机乱斗的选卡布局和绑定提示依赖配套的工坊资源，核对资源版本后再启用新版界面。

新服从本版完整合集安装，跳过下方历史版本的逐版补丁步骤。旧服先停服并备份，在原有目录合并本版 `addons/`、`cfg/` 和 `maps/`，保留自定义配置和数据。旧服若自定义了单挑配置，请核对 `mp_freezetime 0`。使用旧版独立小游戏或管理插件的服务器仍需按下文迁移，避免加载两份。

核对原工坊条目 3810054981 已更新，重启后检查轮盘揭晓、狂欢进度和挡板模型。确保服务器能读取本版 `cfg/grass/` 下的通用和各模式配置。网页和桥接配套更新，以便同步独占设置和团队赛果。新增的 `CaotaiCupAdminConsole` 放在 `CaotaiCupQOLs/` 下，只有具备 `@css/rcon` 权限的管理员可在游戏控制台使用 `r <服务器命令>`。自建服 MSI 按安装目录中的 `SERVER-SETUP.md` 配置站点；官网增量包只适用于官网客户端。

## v2.8.5 随机乱斗与规则轮盘特效

场景特效限于黑洞、击飞、特殊烟雾、定身和无敌。掩体放置预览仅本人可见。个人状态条同时最多显示三项，优先显示影响操作的状态与倒计时，普通回血和加甲沿用原生反馈。

使用同一版本的共享契约、`CaotaiCupEffects`、`CaotaiCupFunCommands`、`CaotaiCupInGameMenu`、随机乱斗和规则轮盘插件。将 `CaotaiCupEffects` 安装到与 Core 同级的目录，保留共享契约的唯一安装位置。核对原工坊条目中的特效资源后重新开图，让服务端预加载粒子。仅更新 DLL 不会向玩家分发新贴图和 HUD。

## v2.8.4 生化领地首测

在 v2.8.1 服务器合集上依次应用 v2.8.3 和 v2.8.4 局部更新。停服备份后，把更新包的 `addons/`、`maps/` 和随包提供的 `cfg/` 按层级合并到 `game/csgo/`，保留已有配置和运行数据。使用网页控制时同步更新网页包。

- 生化插件目录为 `addons/counterstrikesharp/plugins/CaotaiCup/CaotaiCupGamemodes/CaotaiCupGamemode_Infection/`。保留 `LICENSE.SimpleZombieMode.txt` 和插件下的 10 份 `maps/*.territory.json`。原版地图和导航文件不随包分发。不要并行加载上游插件。
- 选枪脚本位于游戏的 `maps/scripts/caoren_infection_select_rifle.vjs_c`。保留现有桥接、共享契约的唯一安装位置和工坊条目 `3810054981`，更新该条目的资源后再进服。
- 在支持的原版地图上用 `/gm infection`、`/gm start` 开赛；至少 3 名真人选队后开始回合。切图或升级游戏后如地图预检失败，请核对地图版本与配套领地文件。回退时一起恢复原插件、配套文件和网页，不覆盖玩家数据。

## v2.8.0 安装与升级

2.8 的服务器合集自身提供管理员功能及贪吃蛇。只需另备匹配的 MetaMod、CounterStrikeSharp、MultiAddonManager 和同版工坊资源。既有异能模式随包保留，独立开发中的异能更新不包含在本次改动内。

- 备份原 SimpleAdmin 主插件和 FunCommands 配置、处置数据库、小游戏数据库及旧 CS2Snake 排行。MySQL 沿用原连接和库；SQLite 服先停旧插件，再把已备份的库放到新版主插件目录下配置的相对路径（默认 `CaotaiCup/CaotaiCupAdmin/CS2-SimpleAdmin/cs2-simpleadmin.sqlite`）。保留原库作回滚，不用示例配置覆盖现服开关。
- 在隔离实例先更新 Core、共享合约、菜单、桥接、模式以及小游戏和管理员模块。保持 `shared/CS2-SimpleAdminApi/` 中只有一份该接口程序集。沿用原主 DLL 名称与配置识别名，发布包不会附带现服凭据或数据库。
- 维护窗口内移走旧 SimpleAdmin/FunCommands 和独立 CS2Snake 的活动 DLL，保留可回滚副本。保留 CS2Snake 旧成绩库在小游戏迁移路径；新版在自己的 `snake.db` 不存在时读取旧库生成独立副本。按[贪吃蛇迁移说明](../cs/mini-games-plugin/UPSTREAM-CS2SNAKE.md)核对自定义旧目录。新旧组件不要同时加载。
- 如果 MenuManagerCore 或 PlayerSettings 仍被其他现服功能使用，先盘点用途；草台杯 2.8 的管理员组件自身不需要它们。逐项核对管理员命令、权限、日志/处置历史和小游戏排行榜，再决定是否停用无其他用途的旧配套。
- 合并包内 `cfg/grass/`。用草台杯默认的原生竞技模式（`+game_type 0 +game_mode 1`）启动时，在 `game/csgo/cfg/gamemode_competitive_server.cfg` 最后加入 `exec grass/waiting_humans_only.cfg`；文件不存在就新建，已有的原样保留其他内容。它让 CS2 在生成首批玩家之前关闭自动补机器人和挂机踢出。核对启动参数或其他 CFG 不再把这两项重新开启。
- 完整重启隔离实例，核验开机默认真人自由死斗、`/gm stop` 回无限热身，正式比赛结束先保存统计和 Demo 再回热身，并测试旧插件未加载时的首回合指引和菜单。回滚用保存的同版插件、共享文件、资源和数据库快照。

## v2.4.1 安装与升级

玩家安装本版 Windows MSI，在账户菜单的“昵称与头像”中选择 Steam 头像、草台杯 Logo 或上传图片。已有的上传头像继续保留。

服主更新网页包并安装锁定依赖。备份账号和运行目录，保留当前比赛及服务器配置。要让 CS2 使用相同的头像，请在网页服务的环境中设置 `CAOTAI_CS_AVATAR_DIR`，指向比赛服的 `game/csgo/avatars` 绝对路径。网页服务需要对该目录有写入权限，游戏进程需要有读取权限。如果网页与游戏服分机运行，两边需挂载同一头像目录。启用前备份该目录中已有的自定义头像文件。

在 CS2 的服务器配置中加入 `sv_reliableavatardata 1`，在玩家进服前加载。启动网页服务时会生成 `default.png`，并按各账号已验证的 Steam 身份生成头像。其余安装步骤见下方 v2.4.0 说明。

## v2.4.0 安装与升级

玩家从官网下载 Windows 客户端或使用发行页的 MSI。管理员从 v2.3.0 升级时，更新网页包、安装其锁定依赖并保留账号、配置和比赛数据。CS 与 MC 可以继续使用 v2.3.0 程序。

将同版 MSI 放入网页根目录的 `public/downloads/caotai-cup-setup.msi`，也可以设置 `CAOTAI_INSTALLER_PATH` 指向独立存放的 MSI。自建服的 Steam 绑定和管理员邮箱配置见网页包根目录的 `ACCOUNT-SETUP.md`。客户端管理员统一在大厅主持。竞技、异能按正式比赛流程开赛，其他可选模式直接开始热身。

## v2.0.0 双板块与账户升级（历史）

本次增加共用账户的 CS / MC 入口、邮箱验证码注册、补绑及密码恢复，保留既有 CS 大厅与玩法。CS、MC 源码分别位于 `cs/`、`mc/`，共用网站仍位于 `web-command-center/`。Windows 桌面壳未变更，继续使用现有客户端。

从现有稳定环境进行本次增量升级时，配套更新网站与 `CaotaiCupPlugin` 网页桥接；桥接 `/ccreg` 改为网页注册指引，`/cclogin` 提供可信身份码。其他 CS 插件应按自己的变更与安装清单选择更新，取得合集不代表需要覆盖全部插件。保留 `runtime/`、账号、会话、比赛与换肤运行数据。

客户端 ZIP 保持 `CaotaiCupClient-v1.11.1.zip` 文件名并放入网页的 `public/downloads/` 目录，供首页下载按钮使用。

网页端应通过 HTTPS 反向代理访问；同机部署可设置 `TRUST_PROXY=loopback`、`WEB_BIND_HOST=127.0.0.1`，并保留游戏桥接的同机内部连接。浏览器使用会话保持登录，服务端保存密码校验值；Steam 一键登录继续关闭。升级时保留账号、会话及比赛运行数据。

## 三个主包

- CaotaiCupServer：确认发布的服务器插件合集，包括共享契约及必要 gamedata。
- CaotaiCupWeb：网页程序、静态页面与网页换肤数据。
- CaotaiCupMC：MC 自研插件、数据包、地图转换工具、实验内容和完整收录源码。内部分玩法目录，安装步骤见 MC 包的 INSTALL.md。

服务器包从当前仓库项目构建，按 scripts/server-package-manifest.json 明确列出组件。当前清单从已固定版本的派生源码构建管理员插件及 FunCommands；贪吃蛇属于 CS2MiniGames，不再分发独立插件。不要用生产插件目录补齐构建产物。

局部更新包以 CaotaiCupUpdate 开头，仅安装包内清单列出的模块。共享契约发生变化时，应同时更新使用该接口的模块并验证兼容，不将局部包描述为完整安装。

## 安装结构与旧版迁移

服务器包内的 addons/counterstrikesharp/ 对应游戏 csgo/addons/counterstrikesharp/。plugins/CaotaiCup/ 只作分类目录，各子目录名与主 DLL 名对应；共享契约位于 shared/CaotaiCupContracts/。

升级前备份旧插件、配置和数据，核对旧 CaotaiCup/CaotaiCup.dll 的处理方案。旧 DLL 留在分类根目录会阻止其下插件自动发现；迁移应在单独维护窗口完成，并验证回滚。不要未经核对批量删除旧目录。

examples/ 中的预设仅用于新安装，不自动覆盖现有 module-configs/。保留玩家偏好、账号身份、数据库、排行榜、换肤设置和生产凭据。包内没有这些运行数据，不能通过整目录覆盖删除它们。

网页包需安装 package.json 对应依赖后运行 npm start；保留现有环境变量与身份、比赛、音频及数据库运行数据。网页桥接 DLL 位于 CS 服务器主包；MC 内容包单独用于 Minecraft，安装目录与 CS 插件不能混用。

## v2.0.0 统一入口改造的配套要求（历史）

2.0.0 的账户与目录整理不改变既有 CS DLL 名称、安装分类或组件的数据归属。源码清单保持原有 14 个项目，MC 内容单独管理。

- 网站根入口为统一账户与板块选择，`/cs` 保留现有大厅，`/mc` 提供 MC 玩法与正版入服指引；安装包需同时包含 `pages/`、`public/`、`src/` 及新增 SMTP 依赖。
- 邮件服务通过独立网易邮箱的 SMTP 环境变量配置，见网页包中的 `ACCOUNT-SETUP.md`。示例环境文件不能直接覆盖现有生产环境；未配置时不开放邮箱注册。
- 账户存储升级到 schema 4。上线前单独备份完整身份、会话及比赛数据；回滚旧程序时必须同步恢复兼容的数据快照，并保留升级后的新增数据，不能仅替换代码。
- 本轮桥接将 `/ccreg` 改为网页注册指引，`/cclogin` 提供身份绑定与老账号恢复的一次性码。网页与桥接应配套验证，避免旧桥接继续提示在游戏聊天中输入密码。
- 源码整理到 `cs/`、`mc/` 不改变既有 CS DLL 名称、服务器安装层级或数据归属；MC 源码不自动进入 CS 服务器插件合集。MC 大地图和音频按固定版本下载，不混入普通 Git 或 CS 安装包。
- 提交、推送、正式发布、上传覆盖与重启仍分别需要授权；这份说明不构成部署批准。

## 框架与资源

MetaMod、CounterStrikeSharp、MultiAddonManager 为独立前置组件，不在服务器合集内自动安装或替换。2.8.5 的 Linux 参考组合为 MetaMod 2.0.0-dev+1491、CounterStrikeSharp 1.0.381、MultiAddonManager 1.7.5。在目标服控制台执行 `meta version` 核对 MetaMod，执行 `meta list` 记录实际加载的 CounterStrikeSharp 和 MultiAddonManager 版本，再用 `css_plugins list` 核对草台杯插件。源码引用的 API 版本不能代替现场记录。

菜单与音频工坊项目：https://steamcommunity.com/sharedfiles/filedetails/?id=3810054981 。必须先核对资源版本与插件匹配，并验证 MAM 下载及客户端自动分发。GitHub ZIP 不包含生成 VPK、原版 Valve 脚本或完整 OGG 源素材；工坊维护见源码中的 docs/workshop-resource-update-guide.md。

PlaySound 的 audio-events.json 和 audio-assets.json 必须来自同一份已核对的资源构建。打包时明确提供这两个文件，不能拿仓库空数组替换完整清单。将包内目录与既有素材清单合并前，先比较事件 ID、素材和工坊版本。

RUSH 的 DLL 与资源补丁是两个交付环节。tools/rush/ 只包含补丁配方和生成工具，需要使用目标 CS2 原版脚本、通过 SHA-256 校验后生成 VPK，再按工具说明安装并验证。原版脚本和生成 VPK不在公开 ZIP 中。CS2 更新后重新核对原版 SHA、MetaMod 引导和补丁挂载。

## 发布范围与许可

本版按发行清单提供服务端组件。独立诊断工具不随包安装，CaotaiCupFunCommands 保留既有性能统计调用。

MC 公开玩法采用 AGPL-3.0-only，平台和公共接口采用 MPL-2.0；OldCombatMechanics 保留 MPL-2.0。坐垫战争仍待真人玩法验收，跨时代 PvP 为实验与观察原型。第三方游玩地图、世界、音频与其数据包源码不随当前仓库或发行包分发，由管理员自行准备，不在 CS 服务器包中安装；第三方组件保留各自许可。

自 2.10 起，公开自研代码默认采用 GPL-3.0-only。安装时按下表核对随包许可。

| 发行包 | 组件与许可文件 |
|---|---|
| CS2 服务器 | 自研服务端插件和原生组件适用 AGPL-3.0-only，见 `licenses/CaotaiCup-AGPL-3.0-only.txt`。共享契约 `CaotaiCupContracts` 和共享配置 `ModeConfigs/` 适用 GPL-3.0-only，见 `licenses/CaotaiCup-GPL-3.0-only.txt`。 |
| 网站 | 后端适用 AGPL-3.0-only，见 `LICENSE`。前端自研代码适用 GPL-3.0-only，见 `GPL-3.0-only.txt`。具体范围见 `LICENSING.md`。 |
| MC 服务器 | 公开玩法、平台及通用工具的许可范围见 `source/LICENSING.md`。 |

SimpleAdmin、FunCommands、CS2MiniGames 和 CaorenWeaponPaints 派生组件保留各自的 GPLv3 许可及上游说明。对应版本的源码入口见各包的 `SOURCE.md`。运行修改过的 AGPL 服务时，请向所有通过网络与其交互的用户显著提供免费获取实际运行版本对应源码的入口，包括所需的构建和安装脚本。

加载成功、自动化测试、资源分发和真人游玩验收分别记录。安装新包不会自动执行比赛重置、数据迁移、工坊提交、框架升级或备份清理。
