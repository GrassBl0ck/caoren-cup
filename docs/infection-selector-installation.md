## v2.8.1 生化服务器选枪资源

- 服务器合集和包含生化模块的局部包都把选枪脚本放在 ZIP 根目录下的 `maps/scripts/caoren_infection_select_rifle.vjs_c`。安装到 `game/csgo/maps/scripts/caoren_infection_select_rifle.vjs_c`，不要放进插件目录，也不要覆盖 Valve 地图文件。它是服务器独立资源，不通过工坊分发。
- `package-manifest.json` 的 `infectionSelector` 记录源码及编译物的 SHA-256；`files` 同时列出安装路径、大小与编译物哈希。包内不含 JS 源码、编译见证、编译器或测试文件。
- 打包时明确提供 `-InfectionSelectorAssetPath`（固定版本 Valve 资源编译器预编译的 `.vjs_c`）、`-InfectionSelectorSourcePath`（同次构建的 `caoren_infection_select_rifle.js`）和 `-InfectionSelectorReceiptPath`（总控复核的 JSON，含 `input_sha256` 与 `output_sha256`）。打包器核对文件与见证中的哈希，不代替编译或正式放行。`-ValidateOnly` 可不提供这三个文件，仅列出所需参数及安装路径。
