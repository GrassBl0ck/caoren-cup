# 草人杯开发说明

本文面向源码开发和本地排错。直接安装版本包请看[安装说明](release-installation.md)，生成版本包请看[打包说明](release-packaging.md)。

首次开服和当前源码构建路线见[完整部署指南](deployment/README.md)。

## 环境与源码

- 网页端使用仍受支持的 Node.js LTS 和 npm，新部署教程以 Node 22 为基准。
- 插件构建：安装 .NET 10 SDK。CS 插件与测试统一使用 net10.0，CounterStrikeSharp.API 由仓库根目录 `Directory.Build.props` 的 `CounterStrikeSharpApiVersion` 统一管理。
- 游戏运行：2.8.5 的 Linux 基线为 MetaMod 2.0.0-dev+1491、CounterStrikeSharp 1.0.381、MultiAddonManager 1.7.5。升级前按[服务端检查步骤](deployment/04-cs.md)记录目标实例的实装版本。

```bash
git clone https://github.com/GrassBl0ck/caoren-cup.git
cd caoren-cup
```

开发时确认当前分支与目标版本匹配。下载已发布版本时，以相应标签或 Release 的源码快照为准。

## 网页端

在仓库根目录执行：

```bash
cd web-command-center
npm install
npm run dev
```

默认访问 http://127.0.0.1:3000；端口可通过环境变量 `PORT` 修改。`npm start` 是运行入口。

在网页目录执行检查：

```bash
npm run typecheck
npm run check
```

前者仅做 TypeScript 类型检查；后者还执行 package.json 中定义的相关测试。

## 配置网页与桥接

仓库只保存示例配置。生产环境的密码、Token 和运行数据不得提交。

| 示例 | 用途 |
| --- | --- |
| [ecosystem.config.cjs.example](../web-command-center/ecosystem.config.cjs.example) | PM2 网页服务配置 |
| [caoren_config.example.json](../cs/web-bridge/CaorenCupPlugin/caoren_config.example.json) | 桥接插件配置 |

使用 PM2 时，复制网页示例为 `ecosystem.config.cjs`，将 `cwd` 改为实际网页目录，并配置：

- `ADMIN_PASSWORD`：网页管理员密码。
- `PLUGIN_TOKEN`：桥接插件访问后端所用 Token。
- `PORT`：网页端口。
- 换肤数据库等其他项按示例和实际功能需要配置。

使用其他启动方式时，通过相应方式设置这些环境变量；网页开发入口不会自动读取 PM2 配置。

复制桥接示例为 `caoren_config.json`，放入已安装的桥接插件目录：

```text
<CS2>/game/csgo/addons/counterstrikesharp/plugins/CaorenCup/CaorenCupWebBridge/CaorenCupPlugin/
```

需要核对：

| 字段 | 含义 |
| --- | --- |
| CommandCenterBaseUrl | 桥接可访问的网页服务地址 |
| PluginToken | 必须与网页环境变量 PLUGIN_TOKEN 一致 |
| HeartbeatSeconds | 心跳间隔 |
| EnableDebugLog | 是否开启调试日志 |

长期账号身份默认位于忽略的 `web-command-center/runtime/identity-store.json`，与单场比赛 Session 分离。账号密码使用 scrypt 和随机盐保存，设备令牌只存安全哈希；桌面端凭据保存及自动登录使用既有设备登录流程。更新前备份并保留身份与其他运行数据。

使用客户端进入普通服无需登录。启用网页玩家功能的站点可用 `/ccbind` 获取一次性网页登录码。启用一键绑定的站点，玩家在客户端登录后点「绑定此账号」，再从客户端进服即可自动核对旧档案。其他站点沿用 Steam 官方验证。SMTP 配置见[账户说明](../web-command-center/ACCOUNT-SETUP.md)。

## 构建单个插件

以下命令均从仓库根目录执行：

```bash
dotnet restore cs/game-plugin/CaorenCup.csproj
dotnet build cs/game-plugin/CaorenCup.csproj -c Release --no-restore
dotnet publish cs/game-plugin/CaorenCup.csproj -c Release --no-restore -o cs/game-plugin/publish

dotnet restore cs/web-bridge/CaorenCupPlugin/CaorenCupPlugin.csproj
dotnet build cs/web-bridge/CaorenCupPlugin/CaorenCupPlugin.csproj -c Release --no-restore
dotnet publish cs/web-bridge/CaorenCupPlugin/CaorenCupPlugin.csproj -c Release --no-restore -o cs/web-bridge/CaorenCupPlugin/publish
```

`cs/game-plugin/CaorenCup.csproj` 生成 **CaorenCupFunCommands**。完整版本包按发布清单组装，见打包说明。

GitHub Actions 的检查入口在 [ci.yml](../.github/workflows/ci.yml)，包括网页检查、插件构建和相关测试；基础检查通过不能替代 CS2 内实际加载与游玩验收。

## 分模块配置

CaorenCupCore 兼容读取分类根目录的旧 `CaorenCup.json`，作为迁移种子；运行后优先使用：

```text
<CS2>/game/csgo/addons/counterstrikesharp/plugins/CaorenCup/module-configs/
```

每个顶层模块一个 JSON，例如 `BombQuiz.json`、`FireHeal.json`、`KillHeal.json` 和 `HpCap.json`。优先级为：

```text
module-configs/*.json > 旧版 CaorenCup.json > 插件默认值
```

已有服务器先备份旧配置；新 Core 首次运行后，优先修改 `module-configs/` 中的模块文件。包内 `examples/` 是示例，不能覆盖既有生产配置。

## v2.6.4 升级检查：旧独立 DLL

更新 Core 与 FunCommands 前，先备份现有插件和配置。以下路径相对于服务器的 `<CS2>/game/csgo/addons/counterstrikesharp/plugins/`：

- `CaorenCup/CaorenCupQOLs/CaorenCupQOL_RadarColor/CaorenCupQOL_RadarColor.dll`
- `CaorenCup/CaorenCupQOLs/CaorenCupQOL_Alias/CaorenCupQOL_Alias.dll`
- `CaorenCup/CaorenCupGamemodes/CaorenCupSolos/CaorenDuel/CaorenDuel.dll`

部署时将这三个旧 DLL 移出插件扫描目录。新包不再包含它们，但覆盖安装不会清走旧文件。雷达队友颜色由 Core 自动分配，没有独立命令或菜单；旧雷达 DLL 不与新 Core 同时加载。单挑由 `CaorenCupGamemode_Duel` 取代，网页不再开单挑，历史数据保留。非对称竞技由 `CaorenCupGamemode_Unbalanced` 提供，技能点仅在此模式内开启。Core 内建的暂停和继续短名不依赖可配置别名。

更新非对称模式时，`cfg/grass/default_common.cfg` 和 `default_unbalanced.cfg` 仅在服务器缺失时直接采用包内默认文件；已有自定义配置先对比，保留主办方设置。

旧 `EcoGuess.json`、`TaggingControl.json`、`Magic.json`、`FOV.json`、`Alias.json` 和 `CaorenCup.json` 内对应的旧节不再生效；升级不会自动删除这些文件或旧节。保留原配置备份，不覆盖玩家的个人偏好文件。

## 网页静态资源排错

资源应位于网页目录内部：

```text
public/js/caoren-audio-controller.js
public/assets/audio/manifest.json
public/assets/audio/music/
public/assets/audio/sfx/
```

若出现 404，先核对解压位置与进程工作目录。使用 PM2 时，通过 `pm2 describe caoren-cup-web` 检查 `exec cwd` 是否指向实际网页目录。

```bash
curl -I http://127.0.0.1:3000/js/caoren-audio-controller.js
curl -I http://127.0.0.1:3000/assets/audio/manifest.json
```

正常响应应为 HTTP 200。不要在 Express 静态资源处理中把所有文件强制设为 `text/html`：HTML 之外的 JS、JSON 与音频应保留正确类型，音频缓存可单独设置。

## 本地文件边界

不要提交 `node_modules/`、`bin/`、`obj/`、`release-build/`、`release-output/`、日志、备份、DLL、压缩包、真实 `.env`、`ecosystem.config.cjs` 或 `caoren_config.json`。身份、数据库和玩家偏好同样属于运行数据。

旧 README 的版本更新文字保留在[历史记录](history/readme-v1.3-notes.md)，不作为当前使用指南。

返回[项目首页](../README.md)。
