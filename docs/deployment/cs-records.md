# CS 战绩中心：配置、迁移与校验

战绩中心用于赛后复盘。登录桌面客户端后从顶栏进入；旧「更多 → 战绩与录像」仍按原归档权限下载。每个游戏实例须使用同批 Contracts、玩法插件和 Web Bridge；网站、桌面客户端也需配套更新。沿用已配置的插件认证、玩家会话、参赛名单及管理员资格。

## 存储与启用

| 进程 | 变量 | 用途 |
|---|---|---|
| 网站 | CAOREN_RECORDS_ROOT | 独立持久目录，绝对路径，限一个网站写者。未设置时战绩中心接口关闭。 |
| 游戏实例 | CAOREN_RECORDS_OUTBOX | 该实例专用、可写、重启后保留的绝对路径。未设置时不启动采集；正式服、普通服及测试服不能共用。 |
| 网站 | CAOREN_FORMAL_ARCHIVE_ROOT | 现有正式比赛归档，每场一个 UUID 子目录及 match.json。迁移只读此目录。 |
| 网站 | CAOREN_RECORDS_DEMO_ROOT | 可选。网站能只读访问的普通服 demos/caorencup 录像目录，文件名须包含完整比赛 UUID。 |

不要将这些目录放在网站 public 下。录像目录、旧归档和永久战绩目录相互独立。新记录按比赛 ID 保存到 matches，按账号保存到 shelves；index-v1 存放列表摘要。结构化记录长期保留，录像沿用原期限，过期不删战绩和收藏。列表只检查当页录像，不下载录像文件。正式归档生成期间显示生成中，已确认文件可用后再下载；旧记录缺失的信息不补零。下载完成后由桌面端按站点和场次记住本机保存位置。

建议先以站点运行账号在隔离环境验证。先部署可兼容旧协议的网站，执行下节检查，再启用游戏端。等待首个已授权的真实比赛或使用测试实例。核对入队、网站 JSON 成功回执和比赛 ID，确认未收到回执时本地待传包保留。被拒绝的 .rejected 文件留作排查，不以手动改名代替修复。

## 离线迁移

使用与网站相同的服务账号、Node 和配置。先备份旧归档和已有战绩目录，暂停该站点所有战绩写者及归档清理，确保只由迁移命令写入。迁移不会移动或删除旧文件，也不会发布、重启或操作游戏服务。

在 web-command-center 目录运行。以下路径仅为示例，替换成该站点的绝对路径。源目录应包含 UUID/match.json，不要指向录像目录。使用已安装的 tsx，无需另行下载包。

```sh
export CAOREN_RECORDS_ROOT=/srv/example/cs-records
export CAOREN_FORMAL_ARCHIVE_ROOT=/srv/example/formal-archive
node --import tsx src/records/migrate.ts dry-run --archives
node --import tsx src/records/migrate.ts apply --archives
node --import tsx src/records/migrate.ts verify --archives
```

依次执行、逐步检查输出。若服务器只安装已编译的产物，可将每行的 `node --import tsx src/records/migrate.ts` 换成 `node dist/records/migrate.js`（确认构建目录内已有该文件）。源码目录也可以用 `npm run records:migrate -- dry-run --archives`。

1. dry-run 不写文件。检查 sources 和预期场次、existing、missing、conflicts、invalid 以及 index.failed。报告中的 stale 是尚待生成或修复的索引。
2. apply 只导入缺失的比赛并初始化或修复索引。存在来源冲突或无效源时不导入该批旧档。出现部分写入中断后，保留已有结果，排查后重跑同一命令；重复执行 imported 应为 0。
3. verify 只读核验来源、参赛者与比分、旧记录字段及摘要。以退出码 0、ok=true、missing=0、无冲突/失败、index.valid=index.total 为通过。逐场冲突保留原档，不要强行覆盖。无法从旧文件确定的玩法、统计资格和回合不会推测。

**仅已有新格式战绩、没有旧归档时**，用以下命令单独建立或校验索引：

```sh
node --import tsx src/records/migrate.ts dry-run --index-only
node --import tsx src/records/migrate.ts apply --index-only
node --import tsx src/records/migrate.ts verify --index-only
```

网站启动时按比赛文件标识、大小、修改时间和摘要校验值检查索引；缺失或损坏时仅重读受影响的比赛重建摘要。旧站首次上线建议提前执行 apply，避免把大量历史回填放到首次启动。校验完毕再启动网站，先确认原玩家有权查看、无关账号不可查看，再恢复游戏实例。需要回退时停新写者、恢复前版配置及程序，保留 matches、shelves、待传队列和原归档。

## 读数边界

2.10 的异能回合按玩家分别记录职业、是否释放主动技能和是否购买充能。规则轮盘的专属统计只显示实际采集的项目。个人图鉴按本人有效的乱斗与轮盘战绩统计；有缺项的旧档不补造卡牌或规则编号，无法确认的条目标为「待确认」。

生化的守卫和感染者按实际转换分段，掉线间隔不计时；旧记录没有分段时只展示原有汇总。非对称购点记录实际扣款和点数增量，消耗记录实际扣点和暂停请求；没有执行回执的人工效果不计作成功。随机乱斗与轮盘使用当时规则文件的版本及指纹、实际生效内容和公开管理调整；资格变更审计只向授权管理员提供。
