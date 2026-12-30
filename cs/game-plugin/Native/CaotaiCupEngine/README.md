# 随机乱斗与规则轮盘原生辅助组件

提供逐颗烟雾覆盖查询与只作用于移动散布的武器查询。卡牌规则由 Random 插件维护，个人效果通过既有娱乐模块应用。规则轮盘复用同一组件，例如判定烟雾覆盖时要区分实际烟区和炸开的烟洞。

当前支持 Linux x64，原生 ABI 版本为 2。随机乱斗只接受已核验的 `libserver.so`：

- `ee0cc32a4b83c4a11bdd6bc32c5347000165ee236b5c6ff0b1901f49827405e3`
- Steam BuildID 26879581：`03a9bf867f1582024e13f59810229f51bbc1158ea57de05421acf61980310a84`。烟雾布局未变，武器精准函数的位置和指纹按该镜像单独匹配。
- Steam BuildID 27459479（1.42.0.2）：`dd8056de261ea692f7b7b9fff26a0591ee13db3cd126fc851321dfd86ad29942`。与 26879581 共用已核验的 ABI 2 接口布局及武器入口指纹，仍按完整引擎摘要匹配。

引擎镜像变化后仍会拒绝启用，需重新验证 ABI、偏移和指纹后再新增支持。娱乐插件读取已验证镜像的精准函数指纹，部署此类更新时需与共享契约 DLL 一起更新。

在 Linux x64 的本目录构建，需要 g++ 与 CMake。

```sh
cmake -S . -B build -DCMAKE_BUILD_TYPE=Release
cmake --build build
ctest --test-dir build --output-on-failure
mkdir -p bin/linux-x64
cp build/libcaotaicup_engine.so bin/linux-x64/libcaotaicup_engine.so
```

随后构建服务器包。Random 的 Release 构建要求该文件存在，并复制到插件目录的 `native/libcaotaicup_engine.so`。规则轮盘从同一目录加载，无需复制第二份。原生组件不可用时，随机乱斗不能开赛；轮盘排除依赖该组件的玩法与小修改，若启用池中没有可运行的完整玩法，开赛检查不会通过。共享契约、FunCommands、Random、Chaos 与菜单使用同一发行版本。

组件采用[AGPL-3.0-only](../../../../LICENSES/AGPL-3.0-only.txt) 许可。烟雾使用引擎本身的体素密度回调，移动散布查询仅在同步调用期间替换当前武器的数据副本，并在所有退出路径恢复原指针。原生调用限定在插件初始化所属线程。
