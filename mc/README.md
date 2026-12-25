# 草台杯 MC 板块

入服需要通过正版验证的 Minecraft Java 账号。向服主取得地址，在 Java 版 26.4.1 的「多人游戏 → 添加服务器」中填写并连接。网站账号不能代替正版验证。

## 2.9.2 游玩入口

- **[公共大厅](platform/README.md#大厅娱乐)**：指南针选择计时跑酷、弹射板或 30 秒打靶。挑战只记录个人最佳。起床等待区仍可互相轻击。
- **[起床战争](bedwars/README.md)**：经典和复古共用一个游戏服。复古可按已装地图选择 2、4、8 队，地图由服主另备。
- **[灵空战锋与坐垫战争网络版](platform/README.md#网络版玩家指南)**：候场第 8 格准备、第 9 格打开菜单，开局后按 Esc。回合制坐垫可申请回合间暂停。三种玩法各有战绩、胜场榜和娱乐榜。
- **个人设置**：在大厅或游戏菜单调整自己的音效音量、视觉和庆祝。音乐选项隐藏，旧设置保留。

## 开发约定

用户已确认：MC 正式源码统一在本仓库 `mc/` 开发。2.9 起，Velocity 正版入口连接常驻大厅和至多一个按需游戏服；大厅不计作游戏房间。仅已接入玩法支持免重连，不引入多房间或并行游戏服。旧入口按原路径保留。第三方游玩地图仅本地使用；优先插件，逐玩法确认。

- [MC 开发说明](DEVELOPMENT.md)：已确认的开发边界，以及职责、启停恢复、来源版本与验收建议；明确区分已确认内容和待审阅建议。
- 2.9：[代理与公共大厅](platform/README.md) · [起床战争：经典与复古](bedwars/README.md)。默认起床，可选灵空战锋、坐垫战争回合制和即时制。后端按需切换，旧版独立入口与存档保留。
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
| 跨时代 PvP | [cross-era-pvp](cross-era-pvp/) | 阶段 02 测试数据包与阶段 03 观察探针；不表示旧版战斗已还原 |
| OldCombatMechanics | [third-party/old-combat-mechanics](third-party/old-combat-mechanics/) | 既有 2.8.0 参考源码快照，原许可保留；不表示所有模块已满足跨时代玩法验收 |

自研代码经项目负责人确认采用 MIT，见各自目录的 `LICENSE`。第三方分别保留原许可，不能将整个 MC 目录统一解释为 MIT。

## 源码与大资源

- [source-manifest.json](source-manifest.json) 记录导入来源、逐文件 SHA-256，以及小游戏合集的固定提交和资源包哈希。原开发目录保留，没有移动或删除。
- `verify_sources.py` 使用 [source-layout.json](source-layout.json) 解析迁移后的路径并校验明确登记的整合字节；原导入路径与哈希保留在来源清单中。自研开发改变列入清单的文件前，需要按 [来源与版本](DEVELOPMENT.md#来源与版本) 明确保留历史证据和调整校验的方案，不将后续修改伪装成原始来源。
- 自研代码、数据包函数、JSON 配置模板、构建及校验工具进入源码管理。
- 第三方小游戏合集只用于本地游玩。已有文件保留于被 Git 和打包工具忽略的 `.local-maps/minigames/`，不再收录源码或提供专用下载工具。地图切换工具保持通用，不绑定该合集。
- 原始 `source-manifest.json` 仅作历史来源证据；`source-layout.json` 明确登记退出收录的范围及原因，校验与打包均排除这些记录。
- 没有复制生产玩家背包、存档进度、账号数据、RCON 密码、SSH 凭据或生产配置。导入源码不等于授权发布或覆盖服务器。

## 本机打包

在干净、已提交的源码根目录执行。JDK 25 和 Python 3.11+，输入为已初始化的 26.4.1 依赖目录和原版代理程序。以下命令以坐垫战争 B 的 plugin/lib 编译依赖（Paper 26.3 build 223）重建独立版灵空与两种坐垫。只有源码和资源与固定 v2.7.2 MC ZIP 一致的两个跨时代插件会复用。也可省略 --legacy-bundle 和 --paper-libraries，使用已按当前源码构建的本地独立版产物。输出目录下的 release-output 不覆盖同名文件。

```text
python -B scripts/package-caoren-mc.py --version v2.9.2 --purpur-libraries <libraries目录> --velocity <velocity.jar> --checker-qual <checker-qual-4.2.3.jar> --legacy-bundle <v2.7.2的MC包> --paper-libraries <26.3编译依赖目录> --output-root <新的构建目录>
```

2.9.2 的代理、大厅、公共组件、起床及三个可选网络玩法使用同版插件。26.3 独立版保留原版本。核对清单中的源码提交、组件哈希及新旧运行版本。源码下的测试及诊断入口不自动安装。

## 本地检查

MC 独立发行包为 `CaorenCupMC-服务器内容-vX.Y.Z.zip`，内部按 2.9 大厅与起床（network）、三个可选后端（optional）、独立版坐垫战争、灵空战锋、共用地图工具和跨时代实验分目录，安装步骤见 [INSTALL.md](INSTALL.md)。包中包含自研插件 JAR、自研地图数据包、通用切图工具、收录源码与许可。OCM 参考工程以完整源码和构建入口提供；实验内容默认不启用。

完成下方插件构建后，可从仓库根目录执行 `python scripts/package-caoren-mc.py --version vX.Y.Z`。构建需要 JDK 25 及已说明的编译依赖，不启动游戏或自动覆盖服务器。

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

- 自研：MIT；原始历史文档中的“仓库/许可证待定”等记录，以本次负责人确认及当前索引为准。
- 本地第三方地图的署名、许可与源码一同保留在本地忽略目录，不随当前仓库或发行包分发。
- OldCombatMechanics：kernitus 及原贡献者，MPL-2.0，见 [LICENCE](third-party/old-combat-mechanics/LICENCE)。
- OldCombatMechanics 的 `.gitignore` 仅调整 Gradle Wrapper 的排除范围，避免构建入口被漏入库；没有改动其游戏实现。原始及整合后哈希均记录在源码清单中。
- Gradle Wrapper 和编译依赖属于相应上游项目，不因放在自研目录内而改为 MIT。

后续开发按上述约定及每个任务已确认的范围执行。规范文档不自动授权提交、合并、推送、发布、部署、重启、删除或修改既有游戏规则。

## 2.2.0 新增内容

- [坐垫战争即时制 B](cushion-wars/cushion-wars-b/README.md)：独立 `/cwb` 插件，本地自动验证通过，真实服务端与玩家验收待完成。
- [跨时代阶段04](cross-era-pvp/combat/README.md)：基于 OCM v2.8.0 的规则管理和观察原型，默认不启用，真实战斗与原版对照待验收。
- A/B 专属文件与共用设计分目录，历史来源路径通过 `source-layout.json` 映射；完整发行说明见 [2.2.0](../docs/releases/v2.2.0.md)。
