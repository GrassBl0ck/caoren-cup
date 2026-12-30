# 生化模式：十张原版地图领地首测

v2.8.4 开放 `infection` 领地首测。需要草台杯现有 Core、Contracts 与 CounterStrikeSharp。领地配置 `maps/<地图名>.territory.json` 随插件分发，不包含原版地图或 NAV 文件。参考 SimpleZombieMode 固定提交 `fa05c5c5b6250c39b9018266ac1f65e2796f94ab` 的 `src/services/PlayerService.cs`，完整 MIT 许可随 DLL 输出。

支持的地图：de_dust2、de_ancient、de_anubis、de_cache、de_cbble、de_inferno、de_mirage、de_nuke、de_overpass、de_train。

- 在支持的地图上，管理员用 `/gm infection` 选模式、`/gm start` 开始。统一热身后，至少 3 名真人选队才开打。隔离测试请使用无机器人的服务器。
- `/gm infection status` 查看本回合时间与有效击杀数；`/gm stop` 回到统一等待模式。开打后普通转队被拦截，后加入先观战；回合间可正常选队。
- 初始时间 5 分钟，守卫每次有效击杀减少 0.5 秒。首测默认值：守卫比例 25%（至少 1 人、严格少于 T）、感染者 2 秒复活、180 基础生命；可在插件的 CounterStrikeSharp 配置中调节，不是正式平衡。
- 双方出生区永久保留。其余开局为灰区，任一方单独进入立即占领，夺取对方区域需连续独占 1 秒。新红区预警后才成为候选复活区。没有通过净空、距离和视线检查的候选点不会用于复活。地图版本、导航或 A/B 点预检不通过时，开赛会中止并提示原因。
- 隔离实测建议分别跑满 5 分钟、验证击杀减时、最后守卫阵亡，再测试最后守卫掉线和等待复活时停用；连打三回合后切回普通模式，确认普通 C4、队伍、装备和复活设置恢复。尤其要核验引擎原生换队、地图出生点、结算和下一回合的事件顺序。

HUD、完整装备、补给和特殊事件仍需联合验收；BOT 测试不能替代真人看到的光幕、落点和提示。

### 单人核对领地角边

管理员进服后，不启动生化比赛，直接在聊天框输入：

- `/infectionhud green`：显示守卫区的绿色四角。
- `/infectionhud red`：显示感染区的红色四角。
- `/infectionhud gray`：显示普通区的灰色四角。
- `/infectionhud wall`：在前方空地预览红区与普通区之间的透明墙，穿过去回看是红，近侧是灰。
- `/infectionhud wallgreen`：同样在前方预览，穿过去回看是绿。
- `/infectionhud capturered` 或 `/infectionhud capturegreen`：预览四角在 1 秒内从对方颜色渐变到夺取方颜色。
- `/infectionhud off`：提早关闭；不操作则 20 秒后自动关闭。

这是个人画面预览，不切换模式、不改领地，不需要其他玩家。正式对局中的颜色跟脚下领地走。客户端需已加载包含四角布局的菜单工坊资源。
