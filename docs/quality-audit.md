# 增量质量审计

在完整源码根目录使用 Python 3.12。基线记录的是**复核过的输入**，不表示这些功能全都通过实机验收。个人运行记录、账号、截图和原始日志留在本地，不提交。

## 每次开发

1. 运行 `python -B scripts/quality_audit.py` 查看相对上一次登记的增删和建议回归模块。首次发现差异返回非零是预期行为。先区分本任务与并行任务的差异。
2. 新功能、规则变化和修复在 [quality-cases.json](quality-cases.json) 用稳定的模块和功能键登记预期结果、可重跑的测试文件。多文件测试把入口写入 `test`，共同决定结果的其他源码、夹具写入可选的 `inputs` 路径列表。已有键改原项，暂停或删除时同时复核引用、旧数据和文档。新增模块还需在脚本中补扫描来源、归属、影响关系和场景。覆盖不到的原生命令、动态别名、前端交互等人工补登，不能把静态数量当成总功能数。
3. 从用户入口验证正常、失败重试、权限差异、旧数据、状态切换及再来一次；改变共用逻辑时复测实际调用方。保存红绿对照。先看版本和改动，再判断历史证据能否沿用。
4. 只登记本次复核的模块，例如 `python -B scripts/quality_audit.py --write --only bridge web`。未选模块保留旧基线，有剩余差异时仍返回非零。同模块存在混合改动时先隔离或协同复核。仅当所有差异都已复核时使用不带 `--only` 的 `--write`。审查 [基线](quality-baseline.json) 的差异，再执行不带参数的检查和 `python -B scripts/test_quality_audit.py`。CI 只读检查，不自动重写。所有未测项带原因交接。

## 维护本地逐项记录

`python -B scripts/quality_audit.py --matrix 新批次.tsv` 导出入口及实现文件。已有上一轮表时追加 `--carry 上轮.tsv`；不覆盖原表。填写状态和证据列，明确静态检查、自动测试、模拟、实机和用户验收，记录版本、场景、结果与辅助。上次有证据且未受影响的记录才继承；已变或新增模块及直接关联模块标记待复测；同一入口若复测场景改变也不沿用旧结论。旧表缺行、扫描清单变化，即使源码指纹相同也要复核该模块及直接关联模块。空白、占位符和复制其他列不算证据；路径和日志内容仍要实际回读。未覆盖、历史失败或部分验证不得写作通过。

模块指纹基于规范化换行后的选定源码、配置、目录及专项测试。变更检测按模块保守扩展，不是完整调用图；未列入的资源、外部插件、私有组件、运行时配置及二级依赖另行核对。脚本检查注册与帮助、卡牌/轮盘与菜单、网页阶段名称、专项键及测试文件；动态注册方式变化需同步扩展扫描器。

## 对照实际入口

- HTTP 以方法与路径为键，包括页面数组、前缀、模板与正则。重复注册的中间处理层不算多个页面；另列 Socket 监听、战绩动作与桌面 IPC。桌面分别检查窗口发给主进程的请求（`ipc:`）和主进程发给窗口的通知（`notify:`），收发两端都要核对。调整注册方式时，在临时环境把实际注册键和清单双向比对，确认同路径不同条件也能走通。
- 指令按默认配置与处理模块登记。共名的暂停命令按当前比赛控制器分流；练习仅接管无参数的 `/god` 与 `/last`，其余由管理模块处理。新增重名先核实实际分流和权限再登记。现场自定义别名单独验证。
- 经典预设按名称逐个登记，主动可用、已迁移、已归档的预期不同。检查查询、发起和按对象设置；重载失败时验证旧库仍在，修正后再试。服务器自定义库单独记录。
- 菜单布局、样式和桌面进服检查表必须对应。资源文件存在或校验通过不能代替游戏内挂载和点击验证。MC 公开模块的配置和数据包一并计入变更，历史核对仍以原证据为准。
- 地图和工坊：发行库不附带原版地图。另记实际地图、导航和挂载分卷的版本与摘要；文件更换后，即使仓库基线没变，也要重验受影响的地图和资源。生化模式检查双向通路、碰撞、领地归属和实际复活，分开记录离线投影、隔离服实测与真人观察。

## 复测入口

- 清点工具：`python -B scripts/test_quality_audit.py`；图鉴：`python -B scripts/build-entertainment-catalog.py --check`。后者对 SVG 换行做统一处理，保留图像内容。
- 离线回放：在仓库根运行 `dotnet run --project cs/tests/WaitingModeReplay -c Release`。将项目名换成 `HitReplay`、`LifeEffectsReplay`、`EquipmentReplay`、`InventoryReplay`、`RuleReplay`，可分别复测命中和答题、转生和治疗联动、武器状态恢复、装备和游戏内经济、预设和规则恢复。六组都编译实际玩法文件，使用替身宿主，不代替真实游戏事件顺序、物理效果或玩家体验。
- 图库打包：安装项目所需 Pillow 后执行 `python -B desktop-client/scripts/test_pack_images.py`，文件占用场景在 Windows 运行。

- 游戏：按现有构建要求准备 Linux 原生组件，在 cs 下分别对 game-plugin.Tests、duel-plugin.Tests、admin-plugin.Tests、web-bridge/CaotaiCupPlugin.Tests、mini-games-plugin/tests/CS2MiniGames.Tests、game-plugin/PluginSplit/CaotaiCupQOLs/CaorenWeaponPaints/tests 执行 `dotnet test -c Release`。主插件的 CatalogReplayTests、AbilityReplayTests、InfectionReplayTests 覆盖跨轮抽选、商店及生命状态模拟，不能替代引擎和多人检查。
- 网站：web-command-center 下 `npm run check`；桌面：desktop-client 下 `npm run check` 和 `npm test`。改联动时另走实际房间与桌面流程。页面变化时，另用装有 jsdom 25 的测试环境，在网站目录运行 `node --test scripts/test-surface-dom.cjs scripts/room-recovery.test.cjs` 核对首页直连、公告保存、房间换号、动效、换肤保存和旧响应；在桌面目录运行 `node scripts/test-records.cjs` 核对战绩取消、重开、切档和迟到通知。两组均使用模拟宿主。
- 规则：完整规则原稿变化后，用 `scripts/build-rules-pdf.py` 重新生成下载版。网站检查会核对下载件记录的原稿指纹；仍须渲染复核变更页，并从页面实际下载，核对文件与新版本一致。
- MC：复用本地合集历史包时执行 `python -B scripts/audit_mc_history.py 历史目录 当前候选根目录 --verify 原索引.json`。无 --verify 时输出新索引，需另存。只支持注明版本的证据格式；检查来源、批次、辅助和差异，不启动游戏。只复测实际变化的相关流程，分别记录选项点选与实战结果。私有玩法另存本地表。


### CS 菜单切换回放

在隔离服按普通和管理员身份、cc 和 crc 前缀分别记录以下四步：打开比赛快捷页 → 退出、打开玩家页、打开管理页、打开投票或松键（五选一，分别重测）→ 通用退出 → 再次松键。运行 `python -B scripts/check_menu_replay.py 记录.tsv`。表头为 i、role、root、action、menu，分别是序号、合成席位、True/False、direct:css_ 加命令名、捕获输入的面板字典（例如 {'held': True, 'layout': ['caoren_match_menu.xml']}，无捕获为 {}）。最后两步固定为 direct:css_ccmenu_exit 和 direct:css_ccadmin_hold_close。原始记录只留本机。另查真实客户端挂载、鼠标和点击响应，不能用面板记录代替实机。
