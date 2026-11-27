# Warota Auto Assign

《Warota / 魔王城》的 BepInEx 插件：岗位自动分配、村民帽子推荐、容器快速存取。

- 面板：`F10` 自动分配，`F9` 容器
- 配置：`BepInEx/config/WarotaAutoAssign/rules.json`
- 日志：`BepInEx/LogOutput.log`

## 换帽验证流程（EnableHatProbe）

插件换帽采用的是「按名字尝试多个游戏方法 + 回读校验 + 兜底」的策略，不同游戏版本的原生换帽路径可能不同。建议按下面步骤校准一次，再决定插件该走哪条路径。

1. 关闭游戏。
2. 打开 `BepInEx/config/WarotaAutoAssign/rules.json`，把 `EnableHatProbe` 改为 `true`，保存。
3. 启动游戏并进入存档。
4. 在游戏里**手动**给一个村民换一次帽子（使用游戏自己的 UI，不要用插件面板）。
5. 退出游戏，打开 `BepInEx/LogOutput.log`，搜索 `[hatprobe]`：
   - `[hatprobe] 探针安装完成，共 N 个方法`：探针已生效；
   - `[hatprobe] #序号 进入 <类型>.<方法>(参数)`：游戏实际调用的方法；
   - 紧随其后的 `调用栈` 与 `返回` 行：真实调用顺序和返回值。
6. 记录游戏真正使用的方法名与参数，反馈给插件维护者，把 `AssignService` 里的换帽调用顺序与该路径对齐。
7. 校准完成后把 `EnableHatProbe` 改回 `false`。

注意：

- 探针只用于诊断，不改变游戏行为；它会通过 Harmony 给原生方法挂补丁，长期开启有崩溃风险。
- 日志里没有 `[hatprobe]` 行时，先确认修改的是游戏实际加载的那份 `rules.json`（以启动日志里的配置路径为准）。
- 插件自己的换帽尝试会打印 `[hat] ... 尝试：...`，可与 `[hatprobe]` 的原生路径对照。
