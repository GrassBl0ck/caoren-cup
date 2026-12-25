# MC 2.9.2 · 代理、大厅与按需玩法

拓扑为正版 Velocity → 常驻大厅 → 单个按需游戏后端。默认仅安装经典起床战争。旧玩法保留原入口和存档。可选的三个网络版各用独立新世界，不连接旧服。

发行包用户将 `network/` 的内容复制到新的运行目录，从包内 `source/platform/host/stack.py` 启动，无须从源码再构建。源码命令对应仓库根目录。发行包里已安装菜单 ZIP；不要再复制一份同名数据包。

## 大厅娱乐

在公共大厅右键指南针，或按 Esc 打开游戏菜单。也可以自己走到场地：

| 去哪里 | 怎么玩 |
|---|---|
| 北侧绿色弹射板 | 踩上去飞到跑酷入口，冷却 3 秒。 |
| 北侧计时跑酷 | 踩金块开始，依次踩过 17 座浮岛中央的标记。跌落回上一个检查点，计时不停。 |
| 南侧 30 秒打靶 | 站上蓝色标记，切到空手，左键瞄准亮靶。第一击开始计时，亮靶会换位置；提前离开靶位取消。 |

跑酷比用时，打靶比命中次数。只保存自己的最佳成绩，不设榜、不发奖励。换项目或离厅会取消未完成的挑战。进起床等待区后仍可互相轻击。

大厅插件的 `config.yml` 默认开启 `entertainment`。娱乐点位按原大厅地形和出生点（563、136、-294）布置，须使用匹配的地图副本。自建地形可设 `entertainment: false`，保留普通大厅。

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
- control/whitelist.txt 每行一个正版 UUID，空文件拒绝所有账号。可选 roles.properties 每行 UUID=MANAGER 或 UUID=SUPER，未列者为 PLAYER。角色在后端初始化时读取。权限和白名单由服主管理配置，OP 操作走控制台，游戏菜单不授予权限。偏好按 UUID 存入 control/preferences，本人可在大厅、两种起床及三个网络玩法中打开「个人设置」，调整音效音量、视觉和庆祝。2.9.2 只开放音效，音乐不播放，设置入口隐藏并保留旧值。不要发布 control、日志、真实配置、玩家档及调试探针。
- Windows 本机测试后端单独选用 Parallel GC。初测 Microsoft JDK 25.0.3 的 G1 在 JVM 定时线程出现内部断言，未修改系统默认参数。
- Ctrl+C 正常停服。启动器在全部进程退出后释放 active.lock。CS2 与 MC 同机互斥时，两个入口必须在同一操作系统、同一台主机使用同一个运行目录。不要分别在 Windows 和 WSL 中各持一把锁。

## 已接入玩法之间的管理员切换

只有配置了第二个已适配玩法，管理菜单才显示「切换玩法」。大厅走「选择游戏 → 大厅管理」，起床走「对局管理」。两处都先选目标再确认；取消不影响原局。确认后如果对局已变化，需要重新选择。正在进行的对局先中止，不记战绩；结算及换图期间不接受新切换。

- 以代理收到有效确认时的在线连接为准，游戏服内参赛者、旁观者和管理员一起回厅。原大厅玩家（含发起操作的大厅管理员）不自动加入。途中断线再上线不会补带，需从大厅手动进入。
- 全员安全离开后旧服才正常停服，随后在同一后端地址启动新进程。代理只在本次进程和玩法都就绪后带队。回厅失败不停止仍有人的旧服；目标启动失败不恢复作废的对局，玩家留在大厅重选。正常空闲关闭后恢复默认起床入口。
- 普通玩家只能手动进入当前玩法或回厅。安装网络版后，灵空战锋和坐垫战争不再显示旧入口。跨时代和小游戏合集仍未适配。

### 服主接入额外玩法

默认不创建 `control/modes.toml`。每个额外玩法由服主在该文件的 `[games]` 表中登记一行 `玩法ID = "显示名称"`。ID 为小写英文字母开头的字母、数字、下划线组合，最多 24 字符。显示名称唯一，最多 24 字符，内置网络版的 ID 和名称按构建生成的清单配对，其余玩法不得使用旧入口名。不要把当前未适配的旧服登记为新玩法。

1. 准备全新的 `modes/<玩法ID>/` 目录，放置与 game 相同版本的 Purpur 程序、公共三插件、公共资源包参数、转发配置及 Esc 数据包；使用独立世界、存档及背包恢复空间，只装一个 `plugins/CaotaiCupGamemode_<玩法ID>.jar`。网络端口与 game 相同。Velocity 的 bedwars 是固定的活动服端点，不为额外玩法添加第二个运行端口。
2. 玩法在主线程调用 `CaotaiCupMenu.bind` 注册玩家菜单和回厅逻辑，为管理员提供 `switchMenu(player)` 入口；调用 `switchHandler` 注册对局状态与中止回调。状态应包含唯一局号与阶段，仅使用 ASCII 字母、数字、冒号、下划线和连字符，最多 80 字符。载入、结算或故障中返回 null。中止回调只能在当前局仍可安全中止时返回 true，并在玩家离服前锁定不记战绩；`switching()` 期间不要自动开启新局。
3. 真正可进入时才调用 `available(true)`。启停和名单由同机控制目录与代理协调。仅入口配置、权限和白名单由服主管理，运行中的 game.slot、game.round、switch.* 等状态不手工复制或编辑。新增玩法与公共组件一起在隔离副本验证，停服后成套更新。未接入插件不能靠改显示名直接启用。

## 与 CS2 共用启动锁

同一 Linux 环境的手动开服命令和 systemd 模板的 ExecStart 都应由下列入口直接启动前台进程。参数一是实际 MC 运行根目录（包含 control），不是源码目录。先正常退出另一端，不能直接运行裸服务命令绕开锁。

```text
python3 /绝对路径/host/cs2_slot.py /绝对路径/MC运行根目录 /绝对路径/cs2 -dedicated <原有其余参数>
```

使用相同服务账号，或只授予共享锁文件所需的访问权限，不共享转发密钥。入口先非阻塞取得 control/active.lock，冲突时退出，不停止另一方。正式场次把包装命令放在实际前台进程处，不要包在会立即返回的 systemctl start 外。原有工作目录、环境与场次参数保持不变。仅使用模拟进程验过争锁；未改动现有 systemd 单元。

## 灵空战锋与坐垫战争（可选，26.4.1）

1. 发行包使用 `optional/modes/<玩法ID>/` 内已配套的插件和菜单数据包，按 `optional/modes.example.toml` 登记所选玩法。仅从源码构建时，完成上方公共组件构建，再执行 `python -B mc/platform/network-games/build_games.py <游戏服libraries目录> <公共构建输出> <新目录>`。更新大厅插件与各服一致的公共插件。把生成的三个玩法 JAR 分别安装到上方对应的独立实例，按需合并生成的 modes.toml 到 control。网络版依赖公共插件，不和独立版混装。所有后端都须安装公共 Esc 菜单数据包。
2. 三服使用独立主世界 world，设置冒险模式、出生保护 0、pause-when-empty-seconds=0。spiritsky 使用 [固定地图](../spirit-sky/map-template.json) 的全新副本，解压后 world/level.dat 应直接存在；plugins/CaorenSpiritSky/config.yml 设 world: world。首次启动会转换存储格式，先备份。cushion_a、cushion_b 各用新平坦世界，B 的 plugins/CushionWarsRealtime/config.yml 将 board.world 设为 world。棋盘和候场点由各自插件初始化，无需旧服切图数据包或启动参数。
3. 大厅指南针首页显示已配置的玩法。当前玩法可直接进入；其他玩法只有管理员能点击并确认切换，也可走「大厅管理 → 切换玩法」。原大厅玩家点当前玩法进入，原游戏服成员自动跟随。开局后让出快捷栏，保留职业道具和驾驶员载具指南针。
4. 分别备份各玩法插件数据目录中的 `network-history.db` 和相关旁文件。战绩保存失败时暂停新局并自动重试。不要混用独立版数据或用空库覆盖。

## 网络版玩家指南

以下只适用于从大厅进入的灵空战锋、坐垫战争 A 和 B。独立版仍用各自原流程。

**准备与开局**：候场用第 9 格指南针或 Esc 打开菜单，第 8 格染料可准备或取消。人数、队伍和职业满足要求且参赛者全员准备后倒数 5 秒。坐垫战争未选队时，点准备会优先加入人少的一队。准备条件变化会取消倒数。管理员可以跳过准备倒数，人数和阵容要求仍生效。下一局保留玩法参数，重新选队、选职业和准备。

| 玩法与指令 | 怎么加入 | 对局中断线 | 娱乐榜统计 |
|---|---|---|---|
| 灵空战锋 `/sss` | 「选队、职业与准备 → 加入准备区」。正式 4v4，每队 1 名 Director，最多 2 名 Defender；管理员可开少人数测试。 | 可重连归队 | 成功部署哨站 |
| 回合制坐垫 `/cw status` | 管理员设每队 1～8 人，双方满员开局。用 `/cw join red` 或 `/cw join blue` 入队，开场介绍可跳过。 | 淘汰，重连旁观 | 实际射箭 |
| 即时制坐垫 `/cwb help` | 同样按每队 1～8 人开局。用 `/cwb join red` 或 `/cwb join blue` 入队，点床选择或取消出生点。 | 淘汰，重连旁观 | 成功铺垫 |

**局中按 Esc**：

- 聊天与设置：默认全局，有队伍时可切到团队。队聊时用 `!内容` 临时发全局。私信用 `/msg 玩家 内容`，回复用 `/r 内容`。队伍变化导致队聊已失效时，该条消息不发到全局。
- 灵空驾驶：Director 离线后，合资格队友可从「职业与载具菜单」自愿接任。原驾驶员临时断线回来后按交接流程归还；原驾驶员和代理都已退赛时，其他合资格队友仍能接任。
- 暂停：仅回合制坐垫可点「申请回合间暂停」。在场参赛者每局一次。双方行动及投射物结算完、缩圈和补给前生效。多人共用最多 60 秒，后来申请不延长。取消或离线撤销自己的申请，次数不退；无人申请就继续。管理员可立即清除全部暂停。
- 回厅与管理：计分局中主动确认退出会失去本局资格并记负；被管理员移出不计个人胜负。候场回厅会撤销准备，若传送失败需重新准备。「已发起回厅请求」表示正在转移，仍在原服时可重试。
- 「本玩法战绩与排行榜」：分玩法看累计战绩、最近 50 局、胜场榜和娱乐榜。少人数测试、强制停止、切换玩法中止和异常作废的对局整局不计。
