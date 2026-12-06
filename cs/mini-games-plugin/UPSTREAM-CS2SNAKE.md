# CS2Snake 派生代码来源

贪吃蛇规则、速度范围、积分和数据库格式来自 BoinK 的 GPL-3.0 项目 [CS2Snake](https://github.com/Wngui/CS2Snake/tree/09da49e943fc98da24c1aa899e4e3d7aaad26e2e)，固定提交 `09da49e943fc98da24c1aa899e4e3d7aaad26e2e`。旧插件模块版本为 2.0.0。本目录的 [GPL-3.0 许可证](LICENSE) 同样适用于迁入的派生代码。

草台杯改动：将贪吃蛇接入已有小游戏的会话、输入、绘制节流和移动恢复；显示中文操作说明，转义榜单昵称；保留原棋盘尺寸、穿墙、得分、设置、榜单和旧命令。使用现有 SQLite 依赖处理同一数据格式，迁移时单独保留旧数据库。
