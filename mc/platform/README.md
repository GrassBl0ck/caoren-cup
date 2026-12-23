# MC 2.9 · 本机隔离入口

只用于本机联测。拓扑为正版 Velocity → 常驻大厅 → 单个按需起床后端。旧玩法保留原入口和存档；本大厅的四个旧入口只提示未适配，不连接旧世界。

发行包用户将 `network/` 的内容复制到新的运行目录，从包内 `source/platform/host/stack.py` 启动，无须从源码再构建。源码命令对应仓库根目录。发行包里已安装菜单 ZIP；不要再复制一份同名数据包。

## 固定输入

- JDK 25、Python 3.11+。[Purpur](https://purpurmc.org/downloads) 26.4.1 build 2668（服务端 SHA-256 2c5b990c0524a3d28fc93987fc6880c65f06d44568416aeb71a317497fd3e886），[Velocity](https://papermc.io/downloads/velocity) 4.4.1 build 1（SHA-256 b42e65870c967e066c4ec464fcebfa115658facb676e0cce6077116b094e0b78）。运行依赖另取，不打包上游程序。
- 私服大厅：[Dempedius，aphom 发布](https://www.planetminecraft.com/project/dempedius-minigames-lobby-spawn-download/)。原始 ZIP 的 SHA-256 为 0076b2f282783705a20939d6ca7d0a6ba6a7699cd125db201619ba6c7448b33f。请从作者页获取；作者禁止未经允许重新上传。禁止把地图或转换后的副本放进公开包。只用独立副本的地形区块，不导入旧玩家、身份文件或服务器配置。
- 起床模板见 [起床说明](../bedwars/README.md)。自研模块按本仓 MIT 约定，具体条款见[同仓自研许可](../spirit-sky/LICENSE)。公共资源包使用原创字形和原版声音事件引用。

## 目录与启动

从旧版升级时，停服后保留独立的配置、地图、偏好和战绩备份。按下列固定文件名成套替换本次构建的组件，两个后端的 Core、Menu、Players 必须逐字节相同；启动器会在启动任何服务前检查混装、缺件和重复后端地址。同步更新两份菜单数据包和公共资源包校验值。旧玩法原目录和存档保持独立。

在空白工作目录中准备 control、proxy、lobby、game 四个子目录。不要从生产服复制玩家数据。以下命令在仓库根执行，路径指向工作目录，构建输出及 ZIP 需为新路径：

```text
python -B mc/bedwars/build.py <游戏服libraries目录> <构建输出> --velocity <工作目录>/proxy/velocity.jar --checker-qual <checker-qual-4.2.3.jar>
python -B mc/platform/pack/build_pack.py <工作目录>/control/caotaicup.zip
python -B mc/platform/host/test_lifecycle.py
python -B mc/platform/host/stack.py <工作目录>
```

- --checker-qual 只用于编译模拟代理事件测试；正常编译插件可以省略。构建同时执行起床规则、SQLite 结算回归。
- proxy/plugins 放 CaotaiCupProxy.jar。velocity.toml 绑定 127.0.0.1:32900，正版验证开启，MODERN 转发，禁用 BungeeCord 通道；lobby 和 bedwars 分别到 127.0.0.1:32901、127.0.0.1:32902，默认只进 lobby。每套独立生成 forwarding.secret，不提交。配置参考 [Velocity 身份转发](https://docs.papermc.io/velocity/player-information-forwarding/) 和 [后端访问控制](https://docs.papermc.io/velocity/security/)。
- lobby 和 game 都使用 purpur-26.4.1-2668.jar。server.properties 限定本机回环、仅由代理验证账号；在 config/paper-global.yml 启用代理现代转发、代理正版模式及相同的私有密钥。两个主世界都将 menu/pack 目录作为数据包安装；两个 plugins 均放 CaotaiCupCore、CaotaiCupPlayers、CaotaiCupMenu，另分别放 CaotaiCupLobby 或 CaotaiCupGamemode_BedWars。
- 两个后端都设置 require-resource-pack=true、resource-pack=http://127.0.0.1:32903/caotaicup.zip 和实际 resource-pack-sha1。仅限同机客户端。控制进程只提供这一份资源包。
- lobby/plugins/CaotaiCupLobby/config.yml 填 world、x、y、z、yaw、floor。原始大厅实测主世界 world 的 563、136、-294，地面 BIRCH_PLANKS；修改地形后复核点位。等待区出生区块由插件持有加载票。
- control/whitelist.txt 每行一个正版 UUID，空文件拒绝所有账号。可选 roles.properties 每行 UUID=MANAGER 或 UUID=SUPER，未列者为 PLAYER。角色在后端初始化时读取。权限和白名单由服主管理配置，OP 操作走控制台，游戏菜单不授予权限。偏好按 UUID 存入 control/preferences，仅本人通过大厅和起床菜单修改。当前开放音效音量、视觉和庆祝；音乐和大厅装饰后续接入，隐藏期间保留已存偏好。不要发布 control、日志、真实配置、玩家档及调试探针。
- Windows 本机测试后端单独选用 Parallel GC。初测 Microsoft JDK 25.0.3 的 G1 在 JVM 定时线程出现内部断言，未修改系统默认参数。
- Ctrl+C 正常停服。启动器在全部进程退出后释放 active.lock。CS2 与 MC 同机互斥时，两个入口必须在同一操作系统、同一台主机使用同一个运行目录。不要分别在 Windows 和 WSL 中各持一把锁。

## 与 CS2 共用启动锁

同一 Linux 环境的手动开服命令和 systemd 模板的 ExecStart 都应由下列入口直接启动前台进程。参数一是实际 MC 运行根目录（包含 control），不是源码目录。先正常退出另一端，不能直接运行裸服务命令绕开锁。

```text
python3 /绝对路径/host/cs2_slot.py /绝对路径/MC运行根目录 /绝对路径/cs2 -dedicated <原有其余参数>
```

使用相同服务账号，或只授予共享锁文件所需的访问权限，不共享转发密钥。入口先非阻塞取得 control/active.lock，冲突时退出，不停止另一方。正式场次把包装命令放在实际前台进程处，不要包在会立即返回的 systemctl start 外。原有工作目录、环境与场次参数保持不变。仅使用模拟进程验过争锁；未改动现有 systemd 单元。
