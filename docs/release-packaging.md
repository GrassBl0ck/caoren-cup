# 草台杯 v2.10.1 版本包构建说明

本文供维护者构建版本包；安装者请阅读[安装说明](release-installation.md)。包内容以 [server-package-manifest.json](../scripts/server-package-manifest.json) 和对应版本的打包脚本为准。

## 2.10 起的部署步骤

CS、MC 公开组件与网站的程序包通过 [源码随部署上传流程](source-access.md) 切换。候选版也要运行 `scripts/deploy-with-source.py`，将公开源码和安装包分别处理。只准备发行包时无需连接目标服务器。

## 包的划分

统一版本使用三个主包：

```text
CaotaiCupServer-服务器插件合集-vX.X.X.zip
CaotaiCupWeb-网页端-vX.X.X.zip
CaotaiCupMC-服务器内容-vX.X.X.zip
```

服务器包按安装对象组装，各 DLL 保持独立。局部更新按需生成 `CaotaiCupUpdate-<模块>-局部更新-vX.X.X.zip`；Windows 客户端另按[正式打包](../desktop-client/README.md#正式打包)构建。MC 网络版、独立版和实验分别收录，按[MC 打包说明](../mc/README.md#本机打包)准备依赖。

### 服务器插件合集

```text
addons/counterstrikesharp/
├─ plugins/CaotaiCup/
│  ├─ CaotaiCupAdmin/
│  ├─ CaotaiCupCore/
│  ├─ CaotaiCupEffects/
│  ├─ CaotaiCupFunCommands/
│  ├─ CaotaiCupInGameMenu/
│  ├─ CaotaiCupGamemodes/
│  ├─ CaotaiCupMiniGames/
│  ├─ CaotaiCupQOLs/
│  └─ CaotaiCupWebBridge/
├─ shared/CS2-SimpleAdminApi/
├─ shared/CaotaiCupContracts/
└─ gamedata/weaponpaints.json
```

当前服务器包已包含桥接与 CS2MiniGames。俄罗斯方块和贪吃蛇使用同一插件，旧版独立贪吃蛇不并行加载。MetaMod、CounterStrikeSharp 和 MultiAddonManager 单独准备。

共享契约不是运行插件，只保留一份。插件目录与主 DLL 名称对应；每个包记录相对路径、大小和 SHA-256，示例预设放 `examples/`。

菜单与音频由[工坊项目 3810054981](https://steamcommunity.com/sharedfiles/filedetails/?id=3810054981)分发。RUSH 只附补丁配方、工具和校验步骤，原版 Valve 脚本及生成 VPK 不进入公开 ZIP。资源维护见[工坊指南](workshop-resource-update-guide.md)。

### 网页端

来源为 `web-command-center/`，包含运行源码、`public/`、package.json、package-lock.json、tsconfig.json、示例配置与独立 `weaponpaints-data/`。

完整网页包需配套指定 `-SkinImageRoot` 和 `-ClientImageBundle`。前者是包含 `base/manifest.json` 和 `stickers/manifest.json` 的目录，后者包含同版 `index.json` 和 `images.pack`。打包器按清单从客户端图库提取换肤缩略图。仅在已有独立图库分发的环境中才可同时省略这两个参数；省略后不会附带缩略图。

不包含桥接 DLL、node_modules、真实环境变量、身份或比赛数据。按包内 INSTALL.md 安装依赖并运行 `npm start`。

## 检查与构建

从仓库根目录执行。版本号与发布清单必须先确认，依赖需事先还原；脚本采用 `dotnet publish --no-restore`。

只检查，不构建或生成 ZIP：

```powershell
.\scripts\package-caoren-server.ps1 -Version v2.10.1 -ValidateOnly
.\scripts\package-caoren-web.ps1 -Version v2.10.1 -ValidateOnly
```

v2.10.1 保留 CaotaiCupFunCommands 的既有性能统计调用。使用同一次已核对资源构建产生的两个完整音频清单：

```powershell
.\scripts\package-caoren-server.ps1 -Version v2.10.1 -RetainPerformanceCalls -AudioEventsPath '填写audio-events.json路径' -AudioAssetsPath '填写audio-assets.json路径' -InfectionSelectorAssetPath '填写caoren_infection_select_rifle.vjs_c路径' -InfectionSelectorSourcePath '填写caoren_infection_select_rifle.js路径' -InfectionSelectorReceiptPath '填写同次编译回执路径'
.\scripts\package-caoren-web.ps1 -Version v2.10.1 -SkinImageRoot '填写缩略图清单根目录' -ClientImageBundle '填写客户端图库目录'
```

不能用仓库空数组替代已验收的完整音频清单。独立诊断工具不随包分发。

脚本只在当前工作树的 `release-build/` 和 `release-output/` 写入新产物，不自动提交、上传、部署或清理旧文件，也不会覆盖已有 ZIP。

## 局部更新

```powershell
.\scripts\package-caoren-server.ps1 -Version v2.10.1 -Modules CaotaiCupGamemode_Duel
.\scripts\package-caoren-minigames.ps1 -Version v2.10.1 -ValidateOnly
```

第二条是旧小游戏入口的兼容检查；实际构建转到服务器打包器，生成明确标注的 CS2MiniGames 局部包。局部包可能需要配套的共享契约或音频清单，只安装包内明确列出的变更组件。

## v1.10 发布边界（历史）

- 当时暂停、未纳入的玩法、开发控件和独立诊断组件不在该版本清单内。
- 网页保留本版本已有账号登录。打包脚本检测到不属于本版本的 Steam/OpenID 入口或身份变更时拒绝打包，不能靠过滤文件名掩盖版本混入。
- 已验收的试听素材仍按完整资源清单保留，排除能力探针代码不代表删除这些素材。
- 工坊分发与源码 ZIP 分开维护，完整 OGG 源素材、生产配置和运行备份不能直接混入公开包。
- 保留换肤、小游戏各自的 GPL-3.0 许可证、上游说明及对应版本源码获取方式。

## 验证与发布

打包器回归入口：

```powershell
.\scripts\test-release-packaging.ps1
```

测试夹具仅写入忽略的 `release-build/`。发布前核对模块、目录、依赖、文件哈希、许可和数据排除情况，安装到目标环境前先备份。

加载成功、自动测试通过、资源分发及真人游玩验收要分别确认。生成 ZIP 不等于完成提交、发布、部署或游戏内验收；标签、Release、部署和工坊提交按各自授权执行。

返回[项目首页](../README.md)。

## GitHub 发布边界

只上传本次构建并核验的程序包、客户端及对应校验表。MC 世界、地图模板、单独扩展地图和玩家存档均不上传，改名、压缩或拆成独立附件也一样。地图生成工具与菜单数据包可保留。发布前执行 python -B scripts/mc_public.py，并用python -B scripts/mc_public.py --bundle <MC主包路径> 对最终 MC 压缩包复查。
