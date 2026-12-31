# 草台杯 MC 板块

入服需要通过正版验证的 Minecraft Java 账号。向服主取得地址，在 Java 版 26.4.1 的「多人游戏 → 添加服务器」中填写并连接。网站账号不能代替正版验证。

## 2.10.1 游玩入口

- **[公共大厅](platform/README.md#大厅与玩法入口)**：右键指南针选游戏，绿宝石打开个人设置。分类大厅里左键看列表，标有「右键前往主题厅」的分类还可以直接传送。「草台杯原创」是同一玩法的另一个入口。计时跑酷和 30 秒打靶只记录个人最佳。
- **[起床战争](bedwars/README.md)**：经典和复古共用一个游戏服。复古可按已装地图选择 2、4、8 队，地图由服主另备。打开「战绩与排行」，可按总战绩、经典或复古查看累计、最近 50 局和各项榜单。旧记录只计入总战绩。
- **[灵空战锋与坐垫战争网络版](platform/README.md#网络版玩家指南)**：用指南针选队。灵空再选职业，即时制坐垫可选出生点。右键染料准备，开局后按 Esc。回合制坐垫可申请回合间暂停。三种玩法各有战绩、胜场榜和娱乐榜。
- **九款竞技玩法**：打开候场菜单，点规则书看玩法，独自一人时点靶子练习。每款有三张内置地图，管理员可在候场时用比较器选图，默认逐局轮换。

| 玩法 | 怎样赢 | 对战人数 |
|---|---|---|
| [地形武器](terrain/README.md) `/terrain` | 拆掉对方脚下的地板，搭桥、救队友，先赢三轮 | 2～12 |
| [爆破球](blastball/README.md) `/blastball` | 让倒计时归零的球在对方半场爆炸得分，先得五分 | 2～12 |
| [连锁爆破](chain/README.md) `/chain` | 把炸弹打回去，炸开地面把对手击落 | 2～10 |
| [引力战争](gravity/README.md) `/gravity` | 吸引、排斥对手和矿石，把对手推下平台 | 2～10 |
| [有生命的灾难](disaster/README.md) `/disaster` | 引走风暴，截断腐化路线，一起活到救援 | 2～10 |
| [弹射竞技](ricochet/README.md) `/ricochet` | 直接命中得一分，借墙反弹命中得两分，比总分 | 2～10 |
| [飞钩大乱斗](grapple/README.md) `/grapple` | 钩住金柱回场，把对手拉下平台 | 2～10 |
| [方块吞噬者](devour/README.md) `/devour` | 吃方块变大、撞飞对手，也能喷射自救 | 2～10 |
| [重力竞技场](vector/README.md) `/vector` | 在六个面之间转移，独自占点得分 | 2～10 |

- **[跨时代 PvP](cross-era-pvp/README.md)**：可选的近战练习场。需要兼容的战斗插件和地图，默认不开启。
- **分类大厅开局**：青色（1+）可以独自开局；青色（2+）可单人练习，正式对局至少两人；红色表示没有单练。正式开局由管理员操作。没有分类大厅时，按各玩法的准备提示开局。局内用 Esc 打开菜单，点木门或输入 `/l` 返回大厅，按提示确认退赛。
- **个人设置**：大厅第二格绿宝石 → 特效与装扮。左键切换，右键预览，望远镜连播。大厅玩具可开遥控车、扔骨头让飞狗捡回来，或单人、双人猜拳。保留原音量、视觉和庆祝开关。

## 开发约定

MC 正式源码位于本仓库的 `mc/`。2.9 起，Velocity 正版入口连接常驻大厅和至多一个按需游戏服；大厅不计作游戏房间。仅已接入玩法支持免重连，不引入多房间或并行游戏服。旧入口按原路径保留。第三方游玩地图仅本地使用；优先插件，逐玩法确认。

- [MC 开发说明](DEVELOPMENT.md)：已确认的开发边界，以及职责、启停恢复、来源版本与验收建议；明确区分已确认内容和待审阅建议。
- [代理与公共大厅](platform/README.md)默认连接[起床战争](bedwars/README.md)。其他玩法须由服主逐项安装并启用，旧版独立入口和存档另行保留。
- [新增系统 / 玩法接入模板](templates/module-proposal.md)：填写归属、规则、权限、依赖、异常处理和验收方式。

分层说明用于确认后续模块归属，不自动拆分现有插件、创建公共核心或更换服务器环境。原导入来源清单继续保留，持续开发的校验边界见下方说明。

## 目录归属（2026-11-01 已确认）

MC 层保留共用规范、工具和资料，单玩法专属文件归对应玩法。第三方游玩地图及其源码仅本地保留，不纳入仓库和发行包。坐垫战争总目录包含 A、B 和共用资料，见 [总入口](cushion-wars/README.md)。

## 内容索引

| 内容 | 路径 | 当前边界 |
|---|---|---|
| 大厅与公共组件 | [platform](platform/README.md) | Velocity 正版入口、常驻大厅和单个按需后端；本机回环联测 |
| 经典起床战争 | [bedwars](bedwars/README.md) | 26.4.1 自研核心；经典六图扩展单独提供，两队、四队、八队各两张；主包不带世界 |
| 复古起床战争 | [模式与玩法说明](bedwars/README.md) | 2.9.1 起与经典共用一个后端。装好复古图后，管理员在等待区用指南针切换。没有复古图时仍可正常玩已安装的经典图 |
| 坐垫战争 A | [cushion-wars-a](cushion-wars/cushion-wars-a/) | Paper 插件负责玩法和地图；数据包仅保留世界规则、地图菜单与独立探针，旧地图层已归档；真人试玩验收仍待完成 |
| 坐垫战争共用资料 | [shared](cushion-wars/shared/) | A/B 共用设计参考；专属设计位于各自 references 目录 |
| 坐垫战争 B | [即时制 B](cushion-wars/cushion-wars-b/) | 本地候验实现，待真人验收 |
| 灵空战锋 | [spirit-sky](spirit-sky/README.md) | 网络版及独立版 4v4、五职业、兵线与载具；普通构建与规则回归通过，真实玩家体验待验收；原创地图模板独立下载 |
| 竞技玩法 | [地形武器](terrain/README.md)、[爆破球](blastball/README.md)、[另外七款](platform/arena/README.md) | 每款独立安装，普通 Java 26.4.1 客户端即可练习或对战；多人手感与平衡待验证 |
| 跨时代 PvP | [cross-era-pvp](cross-era-pvp/) | 可选练习入口、阶段 02 实验数据包、阶段 03 观察探针和阶段 04 战斗管理；旧版战斗还原待验证 |
| OldCombatMechanics | [third-party/old-combat-mechanics](third-party/old-combat-mechanics/) | 既有 2.8.0 参考源码快照，原许可保留；不表示所有模块已满足跨时代玩法验收 |

自 2.10 起按[许可说明](LICENSING.md)和[逐玩法清单](publication.json)发布。公开玩法自研代码采用 AGPL-3.0-only，平台框架与公共接口采用 MPL-2.0，通用工具与模板采用 GPL-3.0-only。

## 源码与大资源

- [source-manifest.json](source-manifest.json) 记录导入来源、逐文件 SHA-256，以及小游戏合集的固定提交和资源包哈希。原开发目录保留，没有移动或删除。
- `verify_sources.py` 使用 [source-layout.json](source-layout.json) 解析迁移后的路径并校验明确登记的整合字节；原导入路径与哈希保留在来源清单中。自研开发改变列入清单的文件前，需要按 [来源与版本](DEVELOPMENT.md#来源与版本) 明确保留历史证据和调整校验的方案，不将后续修改伪装成原始来源。
- 自研代码、数据包函数、JSON 配置模板、构建及校验工具进入源码管理。
- 第三方小游戏合集及其地图、数据包、音频和专用下载工具不随包提供。
- 原始 `source-manifest.json` 仅作历史来源证据；`source-layout.json` 明确登记退出收录的范围及原因，校验与打包均排除这些记录。
- 运行中的玩家数据、账号、凭据和配置由服主单独保管。

## 本机打包

在干净、已提交的源码根目录执行。JDK 25 和 Python 3.11+，输入为已初始化的 26.4.1 依赖目录和原版代理程序。以下命令以坐垫战争 B 的 plugin/lib 编译依赖（Paper 26.3 build 223）重建独立版灵空与两种坐垫。跨时代构建使用 OldCombatMechanics 2.8.0 的 API 作为编译依赖，组合 JAR 不随包分发。输出目录下的 release-output 不覆盖同名文件。

```text
python -B scripts/package-caoren-mc.py --version v2.10.1 --purpur-libraries <libraries目录> --velocity <velocity.jar> --checker-qual <checker-qual-4.2.3.jar> --ocm-jar <OldCombatMechanics-2.8.0.jar> --paper-libraries <26.3编译依赖目录> --output-root <新的构建目录>
```

2.10.1 的代理、大厅、公共组件、起床及所选网络玩法使用同版插件。26.3 独立版保留原版本。核对清单中的源码提交、组件哈希及新旧运行版本。源码下的测试及诊断入口不自动安装。

## 本地检查

MC 服务器内容包为 `CaotaiCupMC-服务器内容-vX.Y.Z.zip`，内部按大厅与起床（network）、13 个可选后端（optional，含跨时代实验）、独立版坐垫战争、灵空战锋、共用地图工具和跨时代实验分目录，安装步骤见 [INSTALL.md](INSTALL.md)。包中包含自研插件 JAR、自研地图数据包、通用切图工具、收录源码与许可。OCM 参考工程以完整源码和构建入口提供；实验内容默认不启用。

完成插件构建后，按上方「本机打包」示例指定各项依赖和新的输出目录。构建需要 JDK 25 及已说明的编译依赖，不启动游戏或自动覆盖服务器。

在仓库根目录运行：

```powershell
python mc/verify_sources.py
python mc/cushion-wars/cushion-wars-a/tools/verify_pack.py
python mc/cushion-wars/cushion-wars-a/tools/test_match_rules.py
```

插件编译需要 JDK 25 与 `cushion-wars/cushion-wars-a/plugin/lib/DEPENDENCIES.md` 中的编译依赖；依赖 JAR 不入 Git。

```powershell
python mc/cushion-wars/cushion-wars-a/tools/build_plugin.py
python mc/cushion-wars/cushion-wars-a/tools/verify_plugin.py
```

跨时代观察探针的 Gradle 工程位于 `cross-era-pvp/stage03/`，需要 JDK 25。第三方依赖的许可及实际兼容范围分别核对，不能以构建成功替代游戏内验收。

## 许可与来源

- 新增玩法须单独确认公开范围。历史 MIT 版本、第三方组件和单独授权的资源沿用各自许可。
- 外部地图由服主另备，按各自许可保留原作者署名、来源和修改记录。
- OldCombatMechanics：kernitus 及原贡献者，MPL-2.0，见 [LICENCE](third-party/old-combat-mechanics/LICENCE)。
- OldCombatMechanics 的 `.gitignore` 仅调整 Gradle Wrapper 的排除范围，避免构建入口被漏入库；没有改动其游戏实现。原始及整合后哈希均记录在源码清单中。
- Gradle Wrapper 和编译依赖属于相应上游项目，保留各自许可。

后续开发按上述约定及每个任务已确认的范围执行。规范文档不自动授权提交、合并、推送、发布、部署、重启、删除或修改既有游戏规则。

## 2.2.0 新增内容

- [坐垫战争即时制 B](cushion-wars/cushion-wars-b/README.md)：独立 `/cwb` 插件，本地自动验证通过，真实服务端与玩家验收待完成。
- [跨时代阶段04](cross-era-pvp/combat/README.md)：基于 OCM v2.8.0 的规则管理和观察原型，默认不启用，真实战斗与原版对照待验收。
- A/B 专属文件与共用设计分目录，历史来源路径通过 `source-layout.json` 映射；完整发行说明见 [2.2.0](../docs/releases/v2.2.0.md)。
