# 草人杯 CS 板块

此目录管理既有 CS2 插件源码。网站、通用账户和 CS 大厅页面位于根目录的 `web-command-center/`；登录后通过 `/cs` 进入现有大厅，返回 `/` 可切换 MC。

| 目录 | 内容 |
|---|---|
| `game-plugin/`、`game-plugin.Tests/` | 娱乐插件与已拆分模块、相关测试 |
| `mini-games-plugin/` | CS2 小游戏插件及测试 |
| `duel-plugin/`、`duel-plugin.Tests/` | 单挑模式 `CaorenCupGamemode_Duel` 及测试；保留原工程名，由 `/gm duel` 选择 |
| `web-bridge/CaorenCupPlugin/`、对应 `.Tests/` | CS2 与网站的可信桥接、游戏身份码、比赛状态 |
| `weaponpaints-plugin/` | 保留的既有文件；当前换肤实现仍在 `game-plugin/PluginSplit/CaorenCupQOLs/CaorenWeaponPaints/` |

2.7 将单挑纳入游戏内模式管理。升级时不要同时加载旧 `CaorenDuel` 和新模式插件。规则轮盘的抽取、预算与自定义词条见[Chaos 配置说明](game-plugin/PluginSplit/CaorenCupGamemode_Chaos/README.md)。服务器插件的构建项目与安装目录以[发行清单](../scripts/server-package-manifest.json)为准。

2.7.2 调整了随机乱斗的回合经济、强化券交易和基础属性升级。玩法与操作见[随机乱斗说明](../docs/random-brawl/README.md)，工坊资源与服务端兼容要求见[发行说明](../docs/releases/v2.7.2.md)。

从仓库根目录构建和测试：

```powershell
dotnet test cs/game-plugin.Tests/CaorenCup.GamePlugin.Tests.csproj -c Release
dotnet test cs/web-bridge/CaorenCupPlugin.Tests/CaorenCupPlugin.Tests.csproj -c Release
dotnet test cs/duel-plugin.Tests/CaorenDuel.Tests.csproj -c Release
dotnet test cs/mini-games-plugin/CS2MiniGames.sln -c Release
```

构建、打包入口仍在根 `scripts/`。暂停组件、私有性能工具、异能开发工作树及归档内容仍遵守既有边界，不因目录整理自动恢复或发布。各第三方组件保留其原许可，见对应目录。
