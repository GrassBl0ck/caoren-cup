# 草台杯 MC 分模块许可（自 2.10 起）

Copyright (c) 2026 Caoren Cup Contributors

[逐玩法清单](publication.json)记录目录、别名、公开决定及许可。下列约定适用于项目有权授权的自研代码，包括各玩法专用的构建脚本与测试。

| 范围 | 适用许可 |
|---|---|
| 清单中标为 public 的玩法目录，包括起床战争的经典与复古、坐垫战争 A/B 及其共用代码 | [AGPL-3.0-only](bedwars/LICENSE)，各目录附完整条款 |
| `platform/` 下的共用框架、平台实现和公共接口，包括 Arena 与 Switchboard.java | [MPL-2.0](platform/LICENSE) |
| MC 通用工具与模板 | [GPL-3.0-only](../LICENSE) |
| private、pending 或未登记玩法 | 暂不公开，保留权利。公开菜单中的名称、介绍和对接入口不授权其实现 |

平台文件适用 Mozilla Public License, v. 2.0。This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0. If a copy of the MPL was not distributed with this file, You can obtain one at https://mozilla.org/MPL/2.0/.

此前以 MIT 发布的版本及沿用的 MIT 代码保留原版权与[许可声明](../LICENSES/Legacy-MIT.txt)。单独获取组件时请一并保留版权、许可及第三方声明。旧版预编译插件按其实际发布版本授权。

地图、音频、图像等素材按各自来源授权。灵空战锋 2.10 起新生成的原创地图采用 GPL-3.0-only，旧版按发布时许可使用。第三方代码、Gradle Wrapper、OCM 及外部地图沿用原许可，参见[来源说明](README.md#许可与来源)。对未获再分发授权的资源，仅提供获准的获取说明。

## 给服主和开发者

运行修改过的 AGPL 玩法时，须向通过网络与修改版交互的所有用户显著提供免费获取对应源码的机会。可在玩法菜单放置指向实际运行版本的下载链接，包含修改、构建与安装所需脚本。上游地址只有在能取得实际对应源码时才适用。分发 MPL 组件时须告知接收者如何获取受许可文件的源码和改动。

新增玩法须在开发前单独向负责人确认是否开源，使用独立的 MC 一级目录。未决定时登记 pending。确认公开后登记 public、别名与许可证，补齐许可正文并同步忽略规则。私有及待定玩法的专属资源、客户端、构建文件和产物都留在私有范围。已有玩法更新沿用原决定，独立新玩法须另行确认。

在仓库根运行 `python -B scripts/mc_public.py --worktree` 预检工作区，暂存后、提交前运行 `python -B scripts/mc_public.py` 检查 Git 索引。清单变化须复核依赖、共用目录、资源与历史记录。发布时同时核对实际运行的二进制版本及源码。
