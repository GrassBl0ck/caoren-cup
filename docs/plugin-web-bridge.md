# Plugin Web Bridge

`cs/web-bridge/CaotaiCupPlugin/` 是 CS2 与网页指挥台之间的桥接插件。

## 1. Purpose

桥接插件负责把 CS2 服务器中的比赛数据同步到网页后端。

同步内容包括：

- heartbeat：插件心跳
- snapshot：当前快照
- round_start：回合开始
- player_death：玩家死亡
- player_hurt：玩家受伤
- round_end：回合结束

## 2. 玩家登录与 CS 身份绑定

在客户端点「进入游戏」即可连接普通服。参赛时使用邮箱登录。启用一键绑定后，在客户端「账户中心」点「绑定此账号」即可参赛、设置头像和键位。登录不代表报名，点击「加入比赛」才会占用本场席位。

| 游戏聊天指令 | 网页操作 |
|---|---|
| `/ccbind` | 仅限启用网页玩家功能的站点：点「游戏码登录」，输入收到的一次性登录码。 |
| `/ccbind bind` | 兼容旧版：在提供绑定码入口的「个人资料 → Steam 账号」填写，不用于网页登录。 |

桥接插件会定期读取当前网页大厅的 SteamID 集合。真实玩家连接 CS2、但其 SteamID 尚未进入当前网页大厅时，插件每秒在聊天区域提示先打开草台杯客户端。网页状态从未同步成功或缓存已过期时，插件停止所有此类提醒，避免网络故障时向全服误刷。Bot、HLTV 和无效玩家不会收到提醒。

## 3. Config

复制示例配置：

```bash
cp caoren_config.example.json caoren_config.json
```

配置示例：

```json
{
  "CommandCenterBaseUrl": "http://127.0.0.1:3000",
  "PluginToken": "CHANGE_ME_TO_THE_SAME_VALUE_AS_BACKEND_PLUGIN_TOKEN",
  "HeartbeatSeconds": 5,
  "EnableDebugLog": false
}
```

`PluginToken` 必须与网页端 `PLUGIN_TOKEN` 一致。`HeartbeatSeconds` 以秒计，须短于网站的在线判定时间（默认 15 秒）。旧配置若为 30 秒，请调整为 5 秒，否则网站可能反复显示离线。

网页登录还需要在网页端环境变量中配置服务器连接地址：

```bash
GAME_SERVER_CONNECT_URL=steam://connect/play.cup.example.org:27015
# 可选：默认 21600 秒
GAME_LOGIN_CODE_TTL_SECONDS=21600
# 可选：默认 15000 毫秒
PLUGIN_ONLINE_TTL_MS=15000
```

## 4. Security

不要把 `caoren_config.json` 提交到 GitHub。仓库里只保留 `caoren_config.example.json`。

玩家点击绑定后即可设置头像和键位，但客户端上报的 SteamID 不是账号所有权凭证。第一次从客户端进服，网站核对同一网络出口、游戏服上报的 SteamID 和实际到场情况等信息后，自动关联已有游戏档案。账号或桌面设备登录只建立玩家中心会话，不创建当前场次 Membership；玩家明确点击“加入本场比赛”后，插件仍只能确认完全一致的绑定，不能改绑或合并其他身份。生产环境设备凭证只允许通过 HTTPS 传输。同机游戏桥接继续使用 `http://127.0.0.1:3000` 内部接口，不传输玩家设备凭证；不要把内部端口开放给公网玩家。

## 7. 一次性验证码

网页服务和桥接插件配套升级。签码请求按 `purpose` 区分 `login` 与 `bind`，缺少用途的旧插件只签发绑定码。两种码不可混用。插件在游戏线程核对收件人的 SteamID 后只发给本人，不把验证码记入日志。

同一 Steam 账号重新领取同用途的验证码后旧码失效。每个验证码只可成功使用一次，过期时间按 `GAME_LOGIN_CODE_TTL_SECONDS` 设置。
