# 草台杯菜单与音频：工坊资源更新指南

历史维护基线：2026-12-11。本文的仓库路径与命令入口按 v2.10.0 整理。用于更新已经发布的资源项目；实际工具界面、服务器版本和素材清单应在每次维护前重新核对。

> 2026-10-22 更新：工坊项目现已包含异能 HUD（`caoren_ability_hud.*`）与异能职业分配菜单布局（`admin_ability` 区块），文件总数由 22 增至 24。当前资源入口见第 2 节。

## 1. 最短操作流程

1. 告诉 Codex 本次要改哪些菜单资源、加入哪些 OGG 音频。
2. Codex 检查现有内容并备份，保留已发布素材和事件 ID，准备新的独立 Addon、资源清单与验收步骤。
3. 本地测试新版菜单／音频，确认显示、播放和音量符合要求。
4. 经用户授权后，优先用 SteamCMD 更新 **3810054981**。需要登录验证时，用户在本机终端或手机完成确认。
5. 确认上传成功及审核状态，安排服务器获取新版资源的时间窗口。
6. Codex 核对服务器实际下载、挂载及包内文件；涉及覆盖、重启或换图时先按项目规范确认。
7. 玩家使用没有手工资源挂载影响的客户端，验证新版菜单和音频，记录结果。

工坊发布需有本次授权；可以由 Codex 提交，不把打包当成发布授权。源文件、构建产物、上传成功、服务器下载和游戏内验收分别记录。

## 2. 固定项目与当前基线

| 项目 | 当前值／说明 |
|---|---|
| 工坊 ID | **3810054981**，更新沿用这个 ID |
| 工坊页面 | [菜单与音频资源](https://steamcommunity.com/sharedfiles/filedetails/?id=3810054981) |
| 内容 | 菜单布局、样式、声音事件库、已登记音频及 `addoninfo.txt`；2026-10-22 起含异能 HUD 与异能菜单布局 |
| 服务插件 | `CaorenCupQOL_PlaySound.dll`；异能相关为 `CaorenCupGamemode_Ability.dll` 与 `CaorenCupInGameMenu.dll` |
| 管理入口 | `/ccmenu_admin` → 音乐与音频广播；`/caudio` |
| 玩家入口 | `/ccmenu`；投票 `/ccvote` |
| 服务器分发 | MultiAddonManager，使用 `mm_extra_addons` |
| 2.8.5 联测基线 | MetaMod 2.0.0-dev+1491、CounterStrikeSharp 1.0.381、MultiAddonManager 1.7.5（2026-12-13 核实 Linux 正式服实际加载版本） |
| 目标服框架 | 更新前记录目标实例、时间和服务端控制台 `meta version`、`meta list` 输出，核对 MetaMod、CounterStrikeSharp 和 MAM 的实际加载版本 |
| 首次验收 | 菜单／音频单人、多人通过；服务器与本机工坊资源的 22 个文件匹配，本机自动分发通过 |
| 后续未验收 | 下一次工坊资源更新的拉取、播放中换地图的声音清理；额外客户端覆盖与投票间距专项检查未补记 |

首次构建的 Addon 名称是 `caoren_resources_20260928_202630_4756319`。这是历史产物定位信息，下一次构建应采用新报告中的 Addon 名称。

### v2.10.0 资源入口

从目标版本的仓库根目录运行下文脚本，不依赖固定分支或本机安装盘符：

- 根目录下的 [菜单与音频资源](../cs/game-plugin/Features/InGameMenu/resources/) 包含 `panorama/layout/custom_game/`、`panorama/styles/custom_game/`、图标、特效和 `addoninfo.txt`。构建使用正式目录，不用 `resources/development/` 的副本。
- [资源构建](../scripts/build-caoren-menu-audio.ps1)列出本版的 15 组布局和样式及额外公共样式。2.10 的菜单修改涉及 `caoren_player_menu.vxml`、`caoren_player_menu.vcss`、`caoren_admin_menu.vxml` 和 `caoren_vote.vxml`。仅合入特效的 `--effects-only` 不更新这些菜单。
- [工坊分卷准备工具](../scripts/prepare-caoren-workshop.py)要使用完整、经过核对的编译目录，保留原有音频、生化模型及许可。菜单测试包和单独的特效包都不能代替完整 Addon。
- 音频插件位于 [CaorenCupQOL_PlaySound](../cs/game-plugin/PluginSplit/CaorenCupQOL_PlaySound/)，菜单由 [CaorenCupInGameMenu](../cs/game-plugin/PluginSplit/CaorenCupInGameMenu/) 提供。异能职业和技能使用 [CaorenCupGamemode_Ability](../cs/game-plugin/PluginSplit/CaorenCupGamemode_Ability/)。

### 2.1 资源文件清单（2026-10-22 基线）

下表记录当时的 8 个布局和样式源文件及对应的 8 个 `_c` 编译产物，不是当前版本的完整文件清单：

| 源文件 | 用途 |
|---|---|
| `panorama/layout/custom_game/caoren_admin_menu.vxml` | 管理员菜单（含 `admin_ability` 异能分配区块） |
| `panorama/layout/custom_game/caoren_player_menu.vxml` | 玩家菜单 |
| `panorama/layout/custom_game/caoren_vote.vxml` | 投票界面 |
| `panorama/layout/custom_game/caoren_ability_hud.vxml` | 异能 HUD（2026-10-22 新增） |
| `panorama/styles/custom_game/` 下对应 4 个 `.vcss` | 上述布局的样式 |

> `caoren_ability_hud.vxml` 的根面板**不要**带 `id="ability_hud_root"`；该 ID 会导致布局加载异常，已在提交 `6c00a62` 移除。

## 3. 先判断需要更新什么

| 改动 | 需要更新的内容 |
|---|---|
| 菜单 DLL 中的帮助文字、命令列表、字符串间距或权限判断 | 对应服务器 DLL；资源文件未变时无需更新工坊 |
| `.vxml` 布局、`.vcss` 样式、提示声音事件 | 重新编译资源并更新工坊；涉及新的对话变量／控件 ID 时还要同步菜单 DLL |
| 异能菜单 / 异能 HUD 的布局或变量 | 按改动同步 `caoren_player_menu.vxml`、`caoren_admin_menu.vxml`、`caoren_ability_hud.vxml` 及对应样式，重新编译后更新工坊；**并同步 `CaorenCupInGameMenu.dll`**——布局只提供控件，变量填充与点击分发全在 DLL 侧 |
| 新 OGG、替换音频内容、循环资源或时长变化 | 重新构建音频资源、声音事件库、`audio-events.json`、`audio-assets.json`，同步服务器清单和工坊 |
| 新音频控制协议、插件逻辑或共享 Contracts | 按具体影响范围另行构建／部署插件；不能只更新 VPK |

工坊包只装客户端／服务端共用资源，不装服务器 DLL、凭据、生产配置或运行数据。

> 异能资源是两条独立链路的组合：布局（工坊 VPK）与逻辑（DLL）。只更新一侧时，客户端要么看不到入口、要么看到空白页——2026-10-21 游戏内「没有异能菜单」即由此引起。

## 4. 保留完整源素材与登记清单

### 当前完整来源

首次已验证构建的历史相对路径如下，不作为当前版本的默认输入：

```text
release-build/ingamemenu-audio/formal-runtime-20260928/source/
release-build/ingamemenu-audio/formal-runtime-20260928/audio-events.source.json
```

**默认扫描输入 `cs/game-plugin/Features/InGameMenu/audio-events.json` 是空数组；同级 `audio-source/` 仅有说明。** [运行清单](../cs/game-plugin/ReleaseResources/README.md)与扫描输入不同。打包前核对同一次资源构建的 `audio-events.json`、`audio-assets.json` 及实际 Addon，不能用默认空数组覆盖完整清单。 即使只改菜单样式，也要在新包中保留当前需要的音频资源和事件。

`release-build/` 属于忽略产物目录，不保证被 Git 保存。清理产物或迁移工作树前，先保留需要长期维护的 OGG、完整源清单、补充事件定义及对应构建报告；保存位置按当前会话确认，不擅自移走或删除旧素材。

后续维护在一个新的输入目录中保留完整素材集及登记清单，再添加本次素材。已登记但本次不改动的文件仍需存在。

### 用户提供的格式与登记字段

导入格式为 **OGG**。构建内部会自动转换成 WAV、生成普通／循环副本并编译，不需要用户另交一套 WAV。

每份素材先确认以下字段：

| 字段 | 含义 |
|---|---|
| `Id` | 稳定事件 ID；以后替换素材时尽量沿用，避免调用者失效 |
| `DisplayName` | 管理菜单中的显示名称 |
| `SourceFile` | 相对素材目录的 OGG 路径 |
| `Channel` | `Effect` 短提示可叠加；`Music`／`Broadcast` 各自只有一个会话，新的替换同通道旧声音 |
| `Loop` | 播放时默认是否循环 |
| `DefaultVolume` | 0～1 的素材默认音量比例，与个人音量共同作用 |

新增登记示例，加入现有数组中，不用它替换整个旧清单：

```json
{
  "Id": "music.demo",
  "DisplayName": "示例音乐",
  "SourceFile": "demo.ogg",
  "Source": "sounds/caorencup/music_demo.vsnd_c",
  "NativeEvent": false,
  "DefaultVolume": 1.0,
  "Channel": "Music",
  "Loop": false
}
```

扫描草稿的默认通道不代表产品规则已确认。保留现有 ID、登记和源素材；移除素材、改变通道／循环等会影响效果的决定先确认。

需要统一响度时，使用现有 `scripts/normalize-caoren-audio.py` 两遍测量流程，保留原文件，并检查 `normalization-report.json` 和实际听感。−12 LUFS 是已有测试音的试听反馈，不自动应用为所有新素材的默认目标；不通过增大全局游戏音量解决素材响度。

## 5. 扫描、确认草稿、再构建

### 准备要求

- 使用 **PowerShell 7（pwsh）** 运行构建脚本；不要直接照搬到 Windows PowerShell 5.1。
- 现有工具：Python、ffmpeg、ffprobe、CS2 resourcecompiler、VPKEdit CLI。
- 本地代码与现有改动先检查；修改源文件前备份，UTF-8 保存。
- 每次使用新的输出目录，保留旧产物及失败日志。
- 构建脚本会调用外部工具，并在 CS2 安装目录的 `content/csgo_addons` 和 `game/csgo_addons` 中新建独立 Addon。执行前遵守会话授权及 `AGENTS.md`；本指南本身不授予部署或发布权限。

下面是参数模板。先准备完整输入目录与清单，填写实际工具路径；本指南没有执行这些命令。

```powershell
# 从本次目标版本的仓库根目录执行。
$repoRoot = (Get-Location).Path
$cs2Root = '填写 CS2 安装根目录（包含 content 和 game）'
$inputSource = Join-Path $repoRoot 'release-build\ingamemenu-audio\本次维护目录\source'
$inputCatalog = Join-Path $repoRoot 'release-build\ingamemenu-audio\本次维护目录\audio-events.source.json'
$scanOutput = Join-Path $repoRoot ('release-build\ingamemenu-audio\scan-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fffffff'))
$ffmpegPath = '填写 ffmpeg.exe 的绝对路径'
$ffprobePath = '填写 ffprobe.exe 的绝对路径'
$vpkEditPath = '填写 VPKEdit CLI 的绝对路径'

python scripts/scan-caoren-audio.py `
  --source $inputSource --catalog $inputCatalog --output $scanOutput `
  --ffmpeg $ffmpegPath --ffprobe $ffprobePath
```

检查 `scan-report.json`：所有源文件实际完整解码通过，时长有效。再检查 `audio-events.draft.json`，确认旧素材和新增素材均正确；修改草稿前备份。

**确认草稿以后单独执行构建：**

```powershell
$confirmedCatalog = Join-Path $scanOutput 'audio-events.draft.json'
$buildOutput = Join-Path $repoRoot ('release-build\ingamemenu-audio\build-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fffffff'))

& ./scripts/build-caoren-menu-audio.ps1 `
  -Cs2Root $cs2Root `
  -VpkEditCli $vpkEditPath `
  -SourceDirectory $inputSource `
  -Catalog $confirmedCatalog `
  -Ffmpeg $ffmpegPath -Ffprobe $ffprobePath `
  -OutputDirectory $buildOutput
```

如当前发布包还有需保留的补充声音事件，先确认它们的原始定义，再按实际文件使用 `-AdditionalSoundEvents`。不要把上一次已经包含自动生成事件的整份事件库直接作为补充输入，会导致重复定义。

### 检查产物

| 文件／目录 | 用途 |
|---|---|
| `build-report.json` | 检查 `Success`、错误列表及本次 `Addon`／`Content`／`Compiled` 路径 |
| `resourcecompiler.log` | 确认编译没有失败；构建成功不等于游戏显示、播放通过 |
| `vpk_stage/` | 完整待打包资源，包括编译资源及元文件 |
| `caoren_resources.vpk` | 本地测试用统一 VPK，核对文件校验和 SHA256 |
| `audio-events.json` | **生成的运行时登记清单**，需要同步到服务器音频插件目录 |
| `audio-assets.json` | **生成的时长及普通／循环资源索引**，需要与资源版本同步 |

运行时清单与带 `SourceFile` 的源清单用途不同，不要混用。新增音频需要两份清单和资源包对应，不能只上传 OGG 或只更新菜单 DLL。

## 6. 准备发布目录与本地测试

以本次 `build-report.json` 的 `Compiled` 目录为准，检查它与 `vpk_stage` 中需要发布的编译文件一致。尤其确认该 Addon 的 **game 根目录存在 `addoninfo.txt`**；它声明允许自定义菜单。若缺少，备份／记录原状态后，从本次构建产物补齐同一份文件。

随机乱斗卡片过渡的许可全文随 `addoninfo.txt` 注释分发，不显示在玩家界面。仓库另留 [过渡许可原文](../cs/game-plugin/Features/InGameMenu/resources/random-card-motion-license.txt)；独立的文字文件可能被发布器过滤。上传前从打包产物读回 `addoninfo.txt` 并和原文逐行比对，Steam 审核后再从公开下载的实际 VPK 读回核对。

**v2.8.1 生化 HUD（候选）**：源布局与样式已接入同一构建，仍由插件填充现有绑定。获准后用官方 Windows 工具编译，在 `Compiled`、`vpk_stage`、本地 VPK 读回及上传前的 **Contents** 确认 `panorama/layout/custom_game/caoren_infection_hud.vxml_c` 和 `panorama/styles/custom_game/caoren_infection_hud.vcss_c` 齐全，旧资源和许可原文仍保留。源文件检查不替代官方编译或玩家实机；用同批成品验收后，再按第 7、9 节检查原条目 **3810054981** 的公网更新、旧缓存进服和外部直连实际下载。哈希只取自实际成品或下载。

发布器根据游戏的 Workshop 文件白名单收集内容：首次包含 21 个编译资源和 `addoninfo.txt`，共 22 个文件；2026-10-22 加入异能 HUD 的 `caoren_ability_hud.vxml_c` / `.vcss_c` 后为 24 个文件。`panorama/preprocessor_config.txt` 未被该白名单收集，因此本地暂存目录的文件数与工坊文件数不同是已核实的情况。后续素材增减会改变数量，不以固定数字为永久验收标准，也不为增加统计数字修改白名单。

**v2.8.5 随机乱斗和规则轮盘特效**：开发联测用独立测试安装或工坊分发。日常游玩的 CS2 不改 `gameinfo.gi`、不手工挂载 VPK、不覆盖官方文件、不改启动参数，也不安装客户端插件。玩家通过原工坊条目获取资源。若某项特效依赖上述本机改动，换用其他表现方式。

本地资源更新需要完全退出 CS2，备份原资源及挂载配置，再按授权安装本次 VPK。服务器若需要临时加载新版资源或清单，同样先说明覆盖／换图／重启影响并取得授权。

资源变动验收：菜单不截断、悬浮不改文字、返回／退出正确；新素材能播放，个人 100%／低音量／0% 有相应效果。改变长音频资源时补测暂停接原进度、循环、同通道替换及中途加入；停止不影响正常枪声和脚步。

## 7. 使用 SteamCMD 更新原工坊项目

默认用 SteamCMD 更新原条目 `3810054981`，不需要启动 CS2。上传范围只含已批准的编译资源。Valve 的工坊说明和分卷格式见 [Steamworks](https://partner.steamgames.com/doc/features/workshop/implementation#SteamCmd) 和 [Source 2 VPK](https://www.source2.wiki/FileFormats/vpk#archive-hashes)。

### 制作并验证上传目录

从已知可用的公开版本保留下载原件。使用 Python 3.12 或更新版本，并安装 `blake3`，使用已核对的编译 Addon 目录和公开基线，例如：

```powershell
$completeAddon = '填写已核对的完整编译 Addon 目录'
$referenceItem = '填写已验证工坊缓存中 730/3810054981 的目录'
$uploadOutput = Join-Path $repoRoot ('release-build/steam-upload-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fffffff'))
python -B scripts/prepare-caoren-workshop.py `
  --compiled $completeAddon --reference $referenceItem `
  --output $uploadOutput --vpkedit $vpkEditPath --changenote "本次变更"
```

**2.8.5 特效编译验收**：只保留黑洞、击飞、特殊烟雾、定身和无敌。普通医疗烟和急救烟共享表现，雾里开方保留双效区分。另有只对放置者可见的掩体预览。核对 8 个粒子、8 张纹理、HUD 布局和样式以及医疗烟加号与毒烟骷髅两张图标，共 20 项。构建脚本在写入分发目录前调用 `scripts/check-caoren-effects.ps1`，通过 `resourceinfo` 比对粒子发射数量、频率、初始半径、径向速度、旋转速度与贴图引用。单独编译时也可传入 `-Cs2Root` 和 `-Compiled` 运行此检查。当前 KV3 源格式的发射数量、频率、初始半径与径向速度需写成标量；写成输入对象可能编译成功却回读为零。另核对纹理尺寸与 HUD 绑定，验证 VPK 解包哈希与编译输出一致。打包脚本检查资源头、块边界及纹理数据，拒绝占位文件。只含特效的验证包不能覆盖完整工坊条目。

**2.8.5 特效增量**：仅更新特效时，上述命令加 `--effects-only`。以发布前重新核验的完整公开包为 `--reference`，将本次 `--compiled` 下的独立 HUD 布局、样式、`panorama/images/custom_game/caoren_smoke_*.vsvg_c` 和 `particles/caoren/effects/`、`materials/caoren/effects/` 中对应源码的编译产物合入新解包副本。原有音频、菜单、领地模型和许可按旧包原字节保留；不得直接发布缺少模型的菜单测试包。用相同候选做引擎挂载、画面与第 9 节兼容性验收。

输出的 `item/` 只包含目录 VPK、数据分卷及 `publish_data.txt`；`upload.vdf` 和哈希清单在外层，不混入内容目录。脚本先逐字节复现旧包目录索引，用 **1 MiB 数据块的 BLAKE3 前 16 字节**构造校验表，再将实际 VPK 回读与编译产物逐件比对。不要用 `vpkeditcli --gen-md5-entries` 的逐文件 MD5 替代：2.8.4 首次发布的 VPK 通过 CRC 和匿名下载哈希核对，却在 CS2 挂载时因 `Chunk hash not found` 退出。**上传前在隔离 CS2 引擎挂载这份分卷并确认相关插件加载**；原生验证不是光凭资源编译通过，也不代替玩家画面验收。

### 上传与公开下载回读

1. 核对 `upload.vdf` 中 AppID `730` 和现有工坊 ID `3810054981`。只提交 `contentfolder` 和本次 `changenote`，保留标题、描述、预览图和可见性，不新建项目。
2. 用可信来源的 Valve 签名 SteamCMD，在本机交互终端执行 `steamcmd.exe +login <作者登录名> +workshop_build_item "<upload.vdf 的绝对路径>" +quit`。密码只在程序提示中输入；Steam Guard 本人确认，登录方式选「Steam客户端」。超时后只认新请求。
3. 在 `workshopbuilds/depot_build_730.log` 记录接受的新清单号。用 `steamcmd.exe +login anonymous +workshop_download_item 730 3810054981 +quit` 回读实际公开下载版本；核对清单号和所有上传文件 SHA-256。公开时间变了但还是旧字节时，等 Steam 完成分发，不重复提交。
4. 单独取得官服切换授权，按第 8、9 节核对实际挂载和回滚。坏包引发启动失败时，先恢复旧 DLL 和服务器旧缓存；如需临时关闭自动刷新，要记录并在修复验证通过后恢复。

### Workshop Manager 备选

仅在当前环境可安全启动工坊工具、且发布已获授权时使用。选择本次 Addon，在 Workshop Manager 中选 **3810054981 → Re-Upload**，核对 Addon Folder、Contents 和现有可见性，不点 **New**。上传后同样验匿名下载和引擎挂载。

## 8. 服务器获取更新

当前配置的核心参数：

```text
mm_extra_addons "3810054981"
mm_addon_mount_download 1
```

这是当前单资源包示例。如果后来还有其他 Addon ID，保留并合并现有列表。`mm_client_extra_addons` 仅面向客户端，不能代替服务器所需的声音事件资源下载。

MAM 下载完成可能重载地图；开启 `mm_addon_mount_download` 会在挂载时再次请求下载，以获取更新。**上传成功以后仍要安排服务器换图／重启或重新挂载的维护窗口，并按会话授权执行。** 不在在线对局中未经确认直接改配置或触发换图。

服务器需同步本次生成的 `audio-events.json`／`audio-assets.json`。确认必要 DLL 是否也有变化，按实际影响范围部署；保留 Core、个人偏好、其他插件和数据。新增资源与新清单同步后，核对实际下载包、挂载搜索路径及运行时 `/caudio status`。

历史维护记录：旧手工 VPK 曾移到备份并停用。更新前仍需核实当前挂载情况，保持由工坊提供资源；若临时使用手工包测试，验收自动分发前再停用，避免本地副本掩盖更新失败。

### 核对目标服与历史兼容记录

只更新工坊资源时保持目标服现有框架不变。用 `css_plugins list` 另查草台杯插件是否加载，再验证资源下载、挂载与客户端自动分发。升级框架前，核对三个组件及系统的兼容要求，准备备份与回滚方案。

以下记录用于追溯旧环境，不作为安装或回退目标：

- v2.5.0 在 Linux CS2 1.42.0.1、CounterStrikeSharp 1.0.381、MAM 1.7.5 上验证过开图与换图。该记录不包含本次资源的分发验收。
- 菜单与音频首次分发验收使用 MetaMod 2.0 build 1410、CounterStrikeSharp 1.0.374、MAM 1.5.4 SteamRT4。当时的兼容情况如下：

  - MAM 1.6.2 要求插件接口 18，当时的 MetaMod 1410 只有接口 17。
  - 已尝试的 MetaMod 1472 最低要求插件接口 18，CounterStrikeSharp 1.0.374 接口 17，无法加载；已回滚。
  - MAM 1.5.4 官方适配 MetaMod 1411 或更早；服务器较新 glibc 拒绝 SteamRT3 包的可执行栈要求，SteamRT4 实际加载、下载和挂载通过。

## 9. 更新验收与回滚

### 官服切换条件

1. 继续更新原工坊条目，等新内容通过审核。用不属于作者的 Steam 客户端或匿名 SteamCMD 拉取，确认下载到的是本次版本，并核对实际 VPK 文件。
2. 在切换官服前，用曾装过旧包的客户端从 Steam 启动及直接连接测试服，不清缓存、不重新订阅。验收要覆盖旧包、缺包及已下载新版：旧包或缺包不能按新版进服，只能在自动下载并确认最新版后放行。
3. 兼容旧版菜单、手工修复一台电脑、服务端自己下载成功，都不能替代客户端验收。如果没有验证过能够识别并阻止旧资源的机制，不切换官服。不得用新建工坊条目的方式代替常规更新。
4. **v2.8.5 特效必须通过官匹兼容性验收。** 随机乱斗、规则轮盘分别走完下面的流程，任一模式未测或失败都不切换草台杯正式服。

### v2.8.5：从草台杯直接返回 CS2 官方匹配

1. 真人从 Steam 正常启动无手工挂载的 CS2，进入草台杯测试服，确认加载了本次工坊资源。实际触发并看到该模式的新增特效，记录模式、特效名称、客户端版本和工坊清单号。
2. 正常断开测试服，确认特效和自定义 HUD 已清除。在同一次游戏进程内，**不重启游戏、不校验文件、不清缓存、不改启动参数**，由玩家本人发起官方匹配并实际进入对局。仅能排队、回到大厅或进入另一台社区服均不算通过。
3. 按模式记录测试时间、是否成功进入官匹及有无残留。遇到文件签名或 VAC 提示，保留原始提示和日志，停止放行并排查。修复或重启后才能进入的，本次记录为失败，调整后从头复测。

### 每次更新的验收记录

- 工坊上传／审核状态及同一 ID 的更新时间。
- 服务器实际下载了新版本；记录清单、必要的 VPK 哈希或内容 Manifest。
- 分卷 VPK 的目录卷通常为 `_dir.vpk`、数据卷为 `_000.vpk`；逐文件 CRC／SHA256 核对实际内容，不只比较目录卷大小。
- 测试客户端没有手工挂载；实际获取新版，菜单、新音频和个人音量正常。
- 原条目的工坊更新和客户端缓存更新是两步。保留原 ID，先用 SteamCMD 匿名下载核对实际 VPK，再核对一台**原来装过旧包**的 Steam。以目录卷和所有数据分卷逐件匹配为通过，不能用网页更新日期或服务器下载成功代替。
- 官服的挂载更新开关只影响服务器下载，关闭客户端记录缓存也不等于 Steam 会丢弃客户端磁盘上同 ID 的旧包。若单台机器仍持有旧文件，实测可退出 CS2、在原工坊条目取消订阅再重新订阅，等 Steam 下载完成并重新核对 VPK。该操作只恢复本机，不算验证进服自动更新。
- 2.10 新版菜单须用本次分卷检查 `/ccmenu` → 「异能」→「本局禁选」「职业图鉴」「我的异能」，确认职业名单、选角、确认、翻页与退出均正确。另测 `/ccmenu_admin`、`/ccvote` 和原有简写，关闭后应恢复游戏输入，客户端不得出现 `did not pass CustomHud validation`。
- 涉及异能时额外验证：`/ccmenu_admin` → 快捷指令页出现「异能模式」行 → 进入「管理异能」能看到在线玩家列表 → 点玩家进入职业列表 → 选职业后返回列表并显示已分配。
- 至少验证一个清晰可识别的本次变化，防止把缓存的旧版本当作新版本。
- 实际测了暂停、循环、接入或换图清理才写通过；未测项目明确保留。

### 失败时

保留上传、下载和游戏日志，判断失败发生在哪一环节。不要反复新建工坊项目。

本地及服务器可按授权恢复备份；如果错误内容已经上传，重新准备已验证旧内容，通过 SteamCMD 更新原条目，或在已获准的 Workshop Manager 中 **Re-Upload**，再核对实际审核及下载结果。旧本地 VPK 可恢复不等于工坊内容已经回退。不能静默恢复手工挂载后宣称自动更新通过。

## 10. 下次可以直接发给 Codex 的请求

> 请按 AGENTS.md 索引的《草台杯菜单与音频：工坊资源更新指南》更新工坊资源 3810054981。本次改动是：【填写菜单改动或新 OGG 路径】。先核对当前源清单、框架版本和未提交改动，修改前备份，保留其他工作；准备可审查的构建产物、最新 Addon 名称、内容清单及验收步骤。素材的显示名、通道、默认音量和循环等未确认时先询问。发布获授权后，按第 7 节用 SteamCMD 更新原工坊项目；我只在 Steam 要求时完成登录验证。调用外部工具、Steam 目录写入和服务器部署按当前会话授权执行，不自动发布。

## 参考与维护

- [正式音频实现及验收记录](2026-09-28-formal-audio-service.md)
- [异能菜单与工坊资源处理记录](2026-10-22-ability-menu-and-workshop-resource-record.md)
- [MAM 官方 README](https://github.com/Source2ZE/MultiAddonManager/blob/main/README.md)
- [MAM 1.5.4 官方兼容说明](https://github.com/Source2ZE/MultiAddonManager/releases/tag/v1.5.4)

以后更换工坊 ID、源文件维护位置或框架组合时，先验证真实状态，再更新本指南。文档位置变化时同步更新[版本包构建说明](release-packaging.md)及项目维护索引。
