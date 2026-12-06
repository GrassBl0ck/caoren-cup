# 草台杯桌面客户端

首页、候场、Steam 检测和图库由 Windows 客户端提供。账户、换肤、比赛与管理窗口从配套的草台杯服务加载。设备登录凭据由 Electron 主进程使用 `safeStorage` 保存。

## 开发预览

```powershell
cd desktop-client
npm install
$env:CAOREN_COMMAND_CENTER_URL="http://127.0.0.1:3000"
npm run dev
```

本目录的 `.npmrc` 已配置 Electron 相关二进制镜像，用来减少国内网络下载超时。

首次启动前请按[服务器配置说明](SERVER-SETUP.md)填写本站网址。自建或本地调试时，服务端须支持桌面登录、Steam 绑定和比赛房间接口。

## 正式打包

安装程序包含本地图库，玩家可以在向导中选择安装目录。使用可分发的完整图片目录重新构建时，先安装 Python、Pillow 和 Node 依赖，再运行：

```powershell
npm ci
python scripts/pack-images.py <完整图片目录> dist/image-bundle
npm run package:installer
```

也可以用 `CAOREN_IMAGE_BUNDLE` 指向已准备好的图库目录，目录中需要有 `index.json` 和 `images.pack`。生成的 `.msi` 位于 `dist/installer/`。便携 EXE 和完整 ZIP 的构建命令分别为 `npm run package:win` 和 `npm run package:full`，后者可用 `CAOREN_PUBLIC_IMAGES` 指定图片来源。

## 玩家使用

1. 从项目 GitHub Release 下载 Windows x64 安装程序，运行后选择安装位置。从 Windows「已安装的应用」可以卸载。未登录时可看「使用指引」，也可以主动点首页「开始教程」，跟着真实页面操作；随时可以退出教程。
2. 在首页点「登录 / 注册」。登录后可从右上角账户菜单管理资料、昵称头像或换肤。
3. 点「进入房间」，核对当前 Steam 账户。首次绑定时点击「绑定此账号」，在 Steam 完成授权，再回到房间加入比赛。
4. 管理员在首页选择「管理员身份」可单独主持。选「玩家身份」参赛时也会打开管理员窗口。
5. 房间顶栏的「赛前指引」打开本局选定模式的说明。如果服务器正在跑另一个模式（例如等人的自由死斗），房间另有「服内」指引入口，不会替换本局选择。开服后点击「进入 CS2」，或复制连接指令。
6. 开赛前可用「退出本场」取消参赛，账号保持登录。客户端退到后台时，轮到你操作或可以进服会闪任务栏。
7. 在「游戏键位」按当前 Steam 账号保存自己的操作键。不同模式的专属动作可以共用同一键；与同模式、通用动作或 CS2 原有绑定冲突时，先看原用途，再决定是否替换。
8. 在「更多 → 关于客户端」查当前和本站推荐版本；「战绩与 Demo」可打开已下载录像的位置。

官网的 Windows 客户端已配好服务器地址。官网版 2.7.0 可在[官网更新页](https://caorencup.icu/desktop-update)下载增量包；GitHub 自建服安装包仍需自行配置站点。新版启动时会检查站点的最低版本。通过客户端点「进入 CS2」连接官服时，菜单与音频资源过期会交给 Steam 更新；如果游戏已经打开，按提示退出 CS2 后重试。

## 注意

- 第一版只支持 Windows。
- 客户端检测本机当前登录的 Steam 账号，用来核对参赛身份。绑定通过 Steam 的网页授权完成；选择使用 Steam 头像时会读取公开头像。客户端不读取 Steam 密码、Cookie 或令牌。
- 完整设备令牌只留在主进程；页面只接收短时单次玩家中心引导票据。
- 公开版默认不配置网站。设备凭证在公网只通过 HTTPS 传输；HTTP 仅允许本机开发地址。网页不再自行保存密码，浏览器会话保持登录，客户端设备凭据仍由主进程加密保存。
- `nodeIntegration` 保持关闭，`contextIsolation` 和 sandbox 保持开启；文件与凭据能力只通过固定 preload/IPC 提供。
- `steam://connect/...` 会交给系统打开，用于连接 CS2 服务器。
- 普通“退出玩家中心”只清除网页 Cookie；桌面端“退出账号并忘记此设备”会尝试撤销当前设备令牌并清除本机 `safeStorage` 凭据。

## 验证

```powershell
npm run check
npm test
```
