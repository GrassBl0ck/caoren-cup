# 共用网站

[返回目录](README.md) · [上一章](02-environment.md) · [下一章](04-cs.md)

## Windows 客户端下载

网页与 CS2 共用服务器时，保留原站下载限速。可选的 `CAOTAI_INSTALLER_MIRROR_URL`（HTTPS、路径以 `.msi` 结尾）和 `CAOTAI_DESKTOP_PATCH_MIRROR_URL`（HTTPS、路径以 `.exe` 结尾）分别让下载页和更新页直接链接独立分发地址，不让游戏服务器转发大文件。没有配置时沿用原链接。官网本地安装包仍作为版本、大小和可用性依据。

镜像应使用带版本的地址、提供附件文件名和 HTTP Range，发布前核对与官网原包逐字节一致。启用后先测试实际下载线路；不提高 CS2 同机下载上限来替代独立分发。

官网版客户端直接连接官网站点。2.8.8 起，用户点「更新」即可自动下载、验签、安装并重启。2.8.7 及更早版本需要先运行一次过渡更新。自建服请使用独立站点配置，保留自己的下载入口。

提供签名增量更新时，请一起核对以下配置：

| 变量 | 用途 |
|---|---|
| `CAOTAI_INSTALLER_PATH`、`CAOTAI_INSTALLER_VERSION` | 本地安装包路径与三段版本号，例如 `2.10.0` |
| `CAOTAI_DESKTOP_MIN_VERSION` | 最低可用版本。发布强制更新时应与签名清单和目标版本一致，且高于待升级版本 |
| `CAOTAI_DESKTOP_PATCH_PATH`、`CAOTAI_DESKTOP_MANIFEST_PATH` | 本地增量程序和配套签名清单 |
| `CAOTAI_DESKTOP_PUBLIC_KEY_PATH` | 与客户端信任的签名密钥配套的 Ed25519 公钥文件。私钥由打包端保管 |

用 `/api/public/desktop-installer` 核对版本、最低版本、可用状态和签名信息。下载 `/downloads/caotai-cup-update.exe`，核对字节数、SHA-256 及签名，再用旧版客户端实际更新。客户端按三段版本号比较，不能用同号新包替换已发布的客户端。

## 1. 解压并确认入口

新安装先确认 `web` 目录为空。Ubuntu SSH 终端执行，文件名替换为所选 Release。

```bash
unzip "$HOME/caoren/downloads/CaotaiCupWeb-网页端-v2.10.0.zip" -d "$HOME/caoren/web"
cd "$HOME/caoren/web"
ls package.json package-lock.json src/server.ts pages/cs.html
npm ci
```

Windows 服务端路线未验证。在开服机器 PowerShell 执行。

```powershell
Expand-Archive -LiteralPath 'C:\Caoren\downloads\CaotaiCupWeb-网页端-v2.10.0.zip' -DestinationPath 'C:\Caoren\web'
Set-Location 'C:\Caoren\web'
Get-Item package.json, package-lock.json, src/server.ts, pages/cs.html
npm.cmd ci
```

应能找到四个文件且 npm 成功退出。若多解压了一层，进入实际有 `package.json` 的目录。`tsx` 位于开发依赖中，运行源码版网站需要完整依赖，安装时保持 npm 的 dev 依赖可用，检查现有 `NODE_ENV` 或 npm 配置是否省略了它们。

## 2. 本机首次启动

先为桥接插件生成一个随机 Token。安装 Node 后，在终端运行以下命令，并私人保存结果。

```text
node -e "process.stdout.write(require('crypto').randomBytes(32).toString('hex'))"
```

主持比赛需要客户端管理员账号。创建一个仅网站服务可读的 JSON 文件，例如 /etc/caotai-cup/room-admins.json，写入下列内容，并把示例邮箱换成管理员账号已验证的邮箱。用 CAOREN_ROOM_ADMIN_CONFIG 指向此文件，重启网站后从客户端选择「管理员身份」。只有旧网页密码的站点升级前也要完成这一步。已有账号 ID 授权名单的旧站点可以继续使用原名单；配置文件优先。

{"adminEmails":["host@example.org"]}

在 Ubuntu 网站目录的终端执行，先替换桥接 Token 和管理员文件路径。

```bash
export NODE_ENV=development
export WEB_BIND_HOST=127.0.0.1
export PORT=3000
export CAOREN_ROOM_ADMIN_CONFIG='/etc/caotai-cup/room-admins.json'
export PLUGIN_TOKEN='REPLACE_BRIDGE_TOKEN'
export GAME_SERVER_CONNECT_URL='steam://connect/127.0.0.1:27015'
npm start
```

Windows 网站目录的 PowerShell 执行。

```powershell
$env:NODE_ENV='development'
$env:WEB_BIND_HOST='127.0.0.1'
$env:PORT='3000'
$env:CAOREN_ROOM_ADMIN_CONFIG='C:\Caoren\room-admins.json'
$env:PLUGIN_TOKEN='REPLACE_BRIDGE_TOKEN'
$env:GAME_SERVER_CONNECT_URL='steam://connect/127.0.0.1:27015'
npm.cmd start
```

终端应显示服务已启动。保持这个窗口运行，另开同机终端执行 `curl -I http://127.0.0.1:3000/`，Windows 用 `curl.exe`。预期 HTTP 200。浏览器打开同一地址，应显示客户端下载和使用指引。是否显示网页玩家入口取决于下文的站点设置。新装尚未配置邮件时，注册功能需要继续完成下一节。

远程 Ubuntu 的 `127.0.0.1` 属于服务器。在 Windows 另开 PowerShell 执行 `ssh -L 3000:127.0.0.1:3000 operator@SERVER_IP`，保持连接，再用本机浏览器访问上述地址。本机 3000 已占用时改成 `-L 3001:127.0.0.1:3000`，浏览器访问 3001。

## 3. 账户邮件和地址

在专用网易邮箱开启 SMTP 并取得客户端授权码。新增以下进程环境变量，语法沿用上节的 `export` 或 `$env:`，然后停止网站并重新启动。[账户设置说明](../../web-command-center/ACCOUNT-SETUP.md)

| 变量 | 示例与用途 |
|---|---|
| `SMTP_HOST` | 163 邮箱填 `smtp.163.com`，126 邮箱填对应服务器 |
| `SMTP_PORT` | `465` |
| `SMTP_SECURE` | `true` |
| `SMTP_USER` | 完整发信邮箱 |
| `SMTP_PASSWORD` | 邮箱客户端授权码 |
| `SMTP_FROM` | 可留空，使用发信邮箱 |
| `MC_SERVER_ADDRESS` | 玩家实际访问的 MC 地址，例如 `mc.example.com:25565` |
| `MC_SERVER_VERSION` | 所选 MC 版本 |
| `GAME_SERVER_CONNECT_URL` | 玩家实际访问的 `steam://connect/地址:端口` |

`.env.example` 用来说明变量，配置由启动进程的环境变量提供。只保存 `.env` 文件还需要相应的加载方式，通过启动终端、进程管理器或服务配置提供变量后才会生效。用自己的邮箱完成注册、验证码、登录和恢复测试，以实际收信为准。SMTP 报错时检查授权码、端口、DNS 及机器到邮件服务器的出站连接。

例如 Ubuntu 在网站启动终端执行下面配置，再以同样方式补齐表内其余变量并重启。

```bash
export SMTP_HOST=smtp.163.com
export SMTP_PORT=465
export SMTP_SECURE=true
export SMTP_USER='REPLACE_MAILBOX@163.com'
export SMTP_PASSWORD='REPLACE_MAIL_AUTH_CODE'
```

Windows 在网站启动终端执行对应语法。

```powershell
$env:SMTP_HOST='smtp.163.com'
$env:SMTP_PORT='465'
$env:SMTP_SECURE='true'
$env:SMTP_USER='REPLACE_MAILBOX@163.com'
$env:SMTP_PASSWORD='REPLACE_MAIL_AUTH_CODE'
```

### CS 登录和参赛

官网首页只提供下载、更新、使用指引和隐私说明。登录、参赛、换肤和连接游戏服都在客户端操作。设置 `CAOREN_WEB_PLAYERS=0` 关闭浏览器玩家入口，旧的玩家链接回到下载页；显式设置 `CAOREN_WEB_PLAYERS=1` 则重新开启。未设置时，启用 `CAOREN_DESKTOP_PLAY=1` 的站点默认关闭，其他站点默认开启。配置生效后核对[网站与游戏联通](06-integration.md)。

- 将 `STEAM_BINDING_ORIGIN` 设为玩家实际访问的 HTTPS 站点来源，例如 `https://cup.example.org`。非默认端口要写明，不能带路径。用浏览器测试 Steam 官方验证及回调。
- 按需启用 `CAOREN_DESKTOP_PLAY=1`。玩家登录客户端、验证邮箱并确认年龄后，可一键绑定 Steam。自动关联旧档案需要网站和游戏服能核对同一玩家的网络出口及实际进服身份。自建站未启用时沿用 Steam 官方授权。
- 如需从 Steam 获取房间昵称，启用 `CAOREN_STEAM_ROOM_NAMES=1`。重名时只区分本场显示名，保留自定义昵称。

## 4. 公网运行与持久化启动

在发布给其他人前，先完成[HTTPS 配置](07-networking.md)。同机反向代理情况下使用 `NODE_ENV=production`、`WEB_BIND_HOST=127.0.0.1`、`TRUST_PROXY=loopback`。开发模式的本机 HTTP 仅用于前面自检。

反向代理需转发 Socket.IO 的 WebSocket 升级请求，并保留实际站点的 Host、来源和会话。用客户端分别打开管理员和玩家视角，确认两边都能进入对应页面。连接被拒绝时检查站点来源、会话和角色，不要关闭验证。

不登录也应能打开 `/rules`、`/rules.html` 和 `/downloads/caotai-cup-full-rules.pdf`，并加载指引使用的样式与图标。单独放行这些公开资源和指定下载文件；个人资料、管理、插件和比赛录像仍按原权限校验。

Ubuntu 可使用 PM2。在 Ubuntu 网站目录，先用 Ctrl+C 结束前台网站，再执行。

```bash
npm install -g pm2
cp ecosystem.config.cjs.example ecosystem.config.cjs
```

用文本编辑器打开 `ecosystem.config.cjs`，把 `cwd` 改为自己的完整网站路径，例如 `/home/operator/caoren/web`。在 `env` 中填写本章变量，替换原示例中的站点和游戏地址。换肤数据库变量按下一节处理。该文件含秘密，执行 `chmod 600 ecosystem.config.cjs` 后启动。

```bash
pm2 start ecosystem.config.cjs
pm2 describe caotai-cup-web
pm2 logs caotai-cup-web --lines 50
```

应显示 `online`，工作目录指向实际网站目录。日志查看用 Ctrl+C 退出后，执行 `pm2 save`，再执行 `pm2 startup` 并按其输出安装当前用户的开机启动服务。Node 使用用户目录安装时，生成的服务 PATH 也要包含该 Node 路径。[PM2 启动管理](https://pm2.keymetrics.io/docs/usage/startup/)

Windows 未验证路线先使用前台 PowerShell 启动。需要持久化时，在 `C:\Caoren\start-web.ps1` 保存自己的启动文件，下例用于已配置 HTTPS 的环境，替换秘密并补齐 SMTP。`node.exe` 路径以 `Get-Command node` 的结果为准。

```powershell
Set-Location 'C:\Caoren\web'
$env:NODE_ENV='production'
$env:WEB_BIND_HOST='127.0.0.1'
$env:TRUST_PROXY='loopback'
$env:PORT='3000'
$env:CAOREN_ROOM_ADMIN_CONFIG='C:\Caoren\room-admins.json'
$env:PLUGIN_TOKEN='REPLACE_BRIDGE_TOKEN'
$env:GAME_SERVER_CONNECT_URL='steam://connect/REPLACE_GAME_ADDRESS:27015'
& 'C:\Program Files\nodejs\node.exe' '.\node_modules\tsx\dist\cli.mjs' '.\src\server.ts' *>> 'C:\Caoren\web.log'
exit $LASTEXITCODE
```

在任务计划程序中创建任务，运行用户选择开服账号，触发器按需要选择启动时或登录时。操作中的程序填写实际 PowerShell 7 路径，参数填写 `-NoProfile -File C:\Caoren\start-web.ps1`，起始位置填写 `C:\Caoren\web`。账户需要读取私有配置和写入运行数据的权限。先手动运行任务、查看 `web.log` 和监听端口，再验证重启后的网站与代理都正常。测试前结束原前台网站，避免端口冲突。

## 5. 可选换肤数据库

需要网站换肤时，另行准备匹配插件的 MySQL 数据库及专用用户，按换肤组件说明配置插件和网站的 `WEAPONPAINTS_DB_*`。发行网页包有独立 `weaponpaints-data/`，核对 `WEAPONPAINTS_DATA_ROOT` 指向包内该目录的完整路径。只装网站基础功能时，移除 PM2 示例中尚未配置的换肤数据库项，以实际功能健康检查判断可用范围。[换肤组件说明](../../cs/game-plugin/PluginSplit/CaotaiCupQOLs/CaorenWeaponPaints/README.md)

## 6. 保留哪些数据

网站的 `runtime/` 保存长期账户、会话和比赛状态。账户库同目录的 `quick-play.json` 保存管理员上次选择的首页直连开关，升级时一并保留。首次启动后确认其写入权限，升级前停下相关写入并完整备份。数据损坏时根据错误定位主副本，按[维护章节](08-maintenance.md)恢复。


开启网页玩家功能的站点可从 `/room` 进入，与客户端共用房间、名单和比赛进度。完整网页包附带按需加载的换肤缩略图。自行构建时按[打包说明](../release-packaging.md#网页端)提供同版图库和缩略图清单。部署时保留现有 `runtime/`、换肤数据库、安装包和进程配置。详情见[账户与网页参赛说明](../../web-command-center/ACCOUNT-SETUP.md)。

## 2.10 异能职业与源码入口

异能默认开放 13 个职业。若自定义职业池，将 `CAOREN_ABILITY_ROLE_SETTINGS_PATH` 指向与游戏服一致的 `ability-roles.json`。未配置时使用默认名单；指定文件无法读取时先修复路径和内容，再重启网站。详见[异能禁选与配置同步](../../web-command-center/docs/ability-v223-integration.md)。

网站的 `/source` 页面列出对应版本和源码下载入口。切换服务时须同步核对实际运行版本和下载内容，见[源码入口配置](../source-access.md)。

## 启用 CS 战绩中心

使用同版网站、游戏插件、桥接和桌面客户端。先备份并预演旧档迁移，再开启网站存储和游戏端采集。配置、校验与回退步骤见[战绩中心部署指南](cs-records.md)。
