# 管理员插件派生来源

来源：[daffyyyy/CS2-SimpleAdmin 固定提交 91615ffc](https://github.com/daffyyyy/CS2-SimpleAdmin/tree/91615ffc67f7053492d3c98225049e4d624ceb34)，保留 [GPL-3.0 许可](LICENSE)。本地纳入 CS2-SimpleAdmin 主插件、API 与 FunCommands 源码、数据库迁移、帮助和翻译，不收录上游预编译 DLL 或官服运行数据。

保留原程序内部名称，供已有配置、数据与代码接口识别。草台杯版由本仓库构建，菜单通过 CounterStrikeSharp 和草台杯自身界面呈现，不依赖 MenuManagerCore、PlayerSettings 和 AnyBaseLib。原 `css_noclip` 的全局开关和玩家目标操作由 Core 路由，避免重复注册；目标权限仍由管理员插件验证。MySQL 使用 MySqlConnector 2.6.1；SQLite 沿用旧库结构和迁移脚本，使用 Microsoft.Data.Sqlite 及 Linux 原生库。

迁移时沿用旧配置和处置数据，但不得让两个版本同时注册命令或操作同一份运行状态。官服现装使用 MySQL，停用旧插件并备份后保留原连接与库；SQLite 自建服需要按[安装说明](../../docs/release-installation.md)把备份副本放到新版主插件配置指定的相对路径，不能只移动 DLL。隔离联测只使用合成数据。

## 官服现装功能对照

| 功能 | 2.8 的拥有者和入口 | 保留内容 |
| --- | --- | --- |
| 封禁、解封与处罚记录 | 管理员主模块；快捷指令「玩家管理」及原 `/ban`、`/addban`、`/banip`、`/unban`、`/penalties` | 历史处罚、跨服共享设置、免疫和旧别名。 |
| 文字／语音限制与警告 | 管理员主模块；按用途在快捷指令及原 `/gag`、`/mute`、`/silence`、`/warn` 等命令 | 同时保留离线添加、撤销、记录查询和处罚方式开关。 |
| 管理员及权限组 | 管理员主模块；原 `/addadmin`、`/deladmin`、`/addgroup`、`/delgroup`、`/reloadadmins` | 直接权限与组继承、免疫、临时授权、服务器范围和全局授权。按 Steam 身份区分同名账号，不覆盖 CounterStrikeSharp 独立定义的权限。 |
| 玩家操作与会话查询 | 管理员主模块；快捷指令和原踢出、换队、改名、击杀、拍打、传送、拉人、查询管理员／离线人员命令 | 原目标选择、权限检查和日志保留；手动踢出与引擎挂机自动踢出是两项不同设置。 |
| 广播、私聊、管理员频道与投票 | 管理员主模块；快捷指令「通信」和原命令 | 继续保留各自可见范围，以及隐藏管理员、全局语音、隐藏处罚提示等原有选择。 |
| 地图、重开、服务器变量和模块工具 | 管理员主模块；快捷指令「服务器工具」、原地图／工坊图／重开／变量／控制台／模块管理命令 | 沿用配置里的命令别名、地图列表和权限；当前禁用的危险操作不会因迁移开启。 |
| 装备、重生与玩家效果 | FunCommands；快捷指令「装备与效果」与已登记的原命令 | 保留发放／移除武器、重生、无敌、定身／解定身、血量、移速、重力、金钱、体型与目标 noclip；核心模式优先控制自己的暂态效果。 |
| 旧菜单后端 | 草台杯自有界面或 CounterStrikeSharp 内置菜单 | 不再依赖旧菜单后端的单独安装，原命令及现有菜单配置仍可读取。 |

以现服配置为准，升级时不要用示例覆盖。已核对为 `false` 的 `ReloadAdminsEveryMapChange` 和 `UserMessageGagChatType` 仍保持关闭，对应代码保留。指标、更新检查、Discord 日志、自定义服务器命令和跨服选项均保留原配置项，测试实例不接入生产端点。

权限配置可用 `dotnet test cs/admin-plugin.Tests/CaorenCup.Admin.Tests.csproj -c Release` 回归。本地测试仅构造合成账号和内存 SQLite。Linux 隔离服亦验证：同名账号不混权，临时授权在线到期，删组与删除本服授权时不会清掉其他来源的权限。独立 MySQL 8.4 测试库用合成旧记录从迁移 014 升至 016；旧封禁、禁言、警告和管理员授权仍在，并通过实际游戏服的封禁、解封、禁言、解禁指令。仓库的 MySQL 和 SQLite 迁移脚本逐份对照了固定上游源码。
