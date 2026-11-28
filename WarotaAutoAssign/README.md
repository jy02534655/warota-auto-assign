# Warota 自动分配（BepInEx 插件）

针对《ワロタ、俺の家のとなり魔王城www》（Steam AppID 2860490，Unity 6000.2.15f1，IL2CPP x64）的独立面板插件：

1. **岗位自动推荐**（`F10`）：按特性给每个岗位推荐村民，显示得分、命中特性、跨岗代价，支持手选、锁定、单行派工与批量派工。
2. **村民帽子 / 装备**（`F10` 内页签）：战斗向帽子推荐、帽子缺口与一键穿帽、四槽服装推荐与一键穿服装。
3. **远程开箱**（`F9`）：直接呼出游戏原生储物箱界面，顶部浮动条切换当前场景的其它箱子。

> 详细架构、算法与部署说明见 [设计文档](../docs/设计文档_v0.3.0.md)；玩家上手见 [使用说明](../docs/使用说明.md)。

## 当前状态

| 项目 | 状态 |
|---|---|
| 版本 | 0.3.0（配置结构 v18） |
| 编译 | `dotnet build -c Release`，产物 `bin/Release/net6.0/WarotaAutoAssign.dll` |
| 默认规则 | 9 条岗位规则 + 兜底，首次运行生成 `rules.json` |
| 游戏内运行 | 需按第 6 节做一次校准；写回通道按「回读一致」判定 |

---

## 1. 前置条件

1. **BepInEx 6 Bleeding Edge（IL2CPP x64）**，构建号 789 及以上。
   下载页：<https://builds.bepinex.dev/projects/bepinex_be>，选 `BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.xxx+xxxx.zip`。
   BepInEx 5 不适用于本游戏（IL2CPP）。
2. 游戏本体（Steam 正常安装，x64，无 EAC/BattlEye/Denuvo）。
3. 编译时才需要：.NET SDK 6+。

---

## 2. 安装

1. 备份存档：复制游戏目录下 `userdata\` 与 `userdataBackup\`。
2. 把 BepInEx zip 解压到游戏根目录（与 `Warota.exe` 同级）。
3. 启动游戏一次，进入标题后退出，让 BepInEx 生成 `BepInEx\interop\`。
4. 把 `WarotaAutoAssign.dll` 复制到 `BepInEx\plugins\`。
5. 启动游戏，日志应出现：

```
[WarotaAutoAssign] 开始加载
[WarotaAutoAssign] 规则条目数 = 9，快捷键 = F10
[WarotaAutoAssign] 加载完成，按 F10 打开岗位自动推荐面板，按 F9 远程打开随机储物箱
[ui] AutoAssignPanel 已挂载
[ui] RemoteBoxPanel 已挂载
```

6. 进存档后按 **F10** 打开主面板，按 **F9** 远程开箱。

**卸载**：删除 `BepInEx\plugins\WarotaAutoAssign.dll` 与 `BepInEx\config\warota.autoassign\`；彻底还原再删除 `winhttp.dll`、`doorstop_config.ini`、`BepInEx\`。

> 插件本身不写存档结构、不改游戏目录内文件；但派工/换帽/换装会真实改变游戏状态，并可能被自动存档记录。

---

## 3. 编译

```powershell
cd WarotaAutoAssign
dotnet build -c Release
```

- 不传参数时，工程默认使用仓库内 `tools\BepInEx\BepInEx\core` 与 `tools\unityref`。
- `InteropDir` 优先指向游戏目录 `BepInEx\interop`（提供 `UnityEngine.*` 代理），找不到时回退 `tools\unityref`。
- 需要覆盖时：

```powershell
dotnet build -c Release `
  -p:BepInExDir="F:\Steam\steamapps\common\WarotaDemonKingCastle\BepInEx\core" `
  -p:InteropDir="F:\Steam\steamapps\common\WarotaDemonKingCastle\BepInEx\interop"
```

---

## 4. 快捷键

| 键 | 作用 |
|---|---|
| `F10` | 打开 / 关闭主面板（`hotkey` 可配） |
| `ESC` | 关闭主面板 |
| `F5` | 重新扫描村民 / 岗位 / 库存 |
| `F6` | 诊断（写日志） |
| `F8` | 导出快照 Markdown 到 `BepInEx\plugins\` |
| `F9` | 远程开箱（`containerHotkey` 可配） |
| `← / →` | 远程开箱时切换箱子 |

---

## 5. 面板功能

### 5.1 岗位视角

| 区域 | 行为 |
|---|---|
| 表格列 | 岗位 / 岗位帽子 / 当前村民 / 当前特性（★命中） / 村民（推荐 / 选择） / 所选特性（★命中） / 结果 / 操作 |
| 排序 | 点表头升序/降序，同值按岗位 key 稳定排序 |
| 手选 | 点「村民（推荐 / 选择）」展开下拉，可选「自动（按推荐）」或任一村民；手选持久化到 `rules.json` |
| 单行 | 「分配」立即派工；跨岗需 5 秒内二次确认 |
| 锁定 | 行首「锁/解」只锁当前岗位实例；锁定后不参与推荐与批量，手动分配仍可用 |
| 解雇 | 游戏侧有工人、本地无占用者时出现；只处理运行时残留登记 |
| 批量 | 「按推荐批量应用」→ 只读预检 → 3 秒内「确认执行（N）」 |
| 撤销 | 工具条「撤销上一步(N)」/「全部撤销」；手动改过的条目不覆盖 |

批量预检会跳过：岗位已变化、村民不可读、满员且无更高分、跨岗无补位。执行结果以回读为准。

### 5.2 村民帽子

- 表格列：村民 / 当前岗位 / 当前帽子 / 特性（前 3 项） / 推荐帽子（攻/防/魔：分数） / 切换帽子；
- 「推荐帽子」是战斗向建议，只展示，不自动改岗位帽；
- 「换帽 ▾」选中即应用；
- 工具条「帽子库存」进入按帽型的缺口页：需求 / 背包 / 回收 / 全图 / 缺口 / 计划状态 / 制作建议；
- 「一键穿帽子」两段式确认；共享帽型（采矿/瞭望/弩炮共用猎人帽、渔业帽无映射）会跳过。

### 5.3 村民装备

- 表格列：村民 / 上衣 / 裤子 / 鞋 / 护符 / 推荐服装 / 属性变化；
- 只读展示当前装备与推荐；890xxx 外观饰品不参与评分；
- 连体上衣占上衣+裤子两格，推荐会提示；
- 「一键穿服装」两段式确认，失败逆序回滚。

### 5.4 远程开箱（F9）

- 只列当前场景、主角自己的储物箱；
- 调用游戏原生 `IndicatorManager.OpenStorageBoxMenu`，不修改容器内容；
- 顶部浮条「◀ 箱名 ▶」，键盘左右或手柄十字键切换；关闭箱子界面后浮条自动收起。

---

## 6. 首次运行校准（建议）

面板依赖运行期反射，方法签名不符时只会降级失败，不会让插件加载失败。建议：

1. 进游戏 → 按 `F6` → 退出；
2. 打开 `BepInEx\LogOutput.log`，搜 `[reflect]` / `[scan]` / `[diag]`；
3. 确认村民来源是 `Game.Chara.CharaList`、岗位来源是 `SceneManager.CurrentField.ObjectDataList`；
4. 若岗位/村民为空，把 `[reflect]`、`[scan]` 两段日志发回来，按实际字段调整。

日志前缀：

| 前缀 | 内容 |
|---|---|
| `[reflect]` | 类型解析结果 |
| `[scan]` | 村民/岗位扫描计数、占用差异 |
| `[dim]` | 六维 K 与耗时 |
| `[call]` | 反射调用与参数不匹配 |
| `[apply]` | 单行派工/换帽结果 |
| `[batch]` | 批量预检与执行 |
| `[verify]` | 派工后只读复核 |
| `[wardrobe]` | 服装推荐/执行 |
| `[container]` | 远程开箱 |
| `[export]` | F8 快照 |
| `[diag]` | F6 诊断 |
| `[config]` | 配置迁移/写回 |

---

## 7. 配置文件

`BepInEx\config\warota.autoassign\rules.json`（首次运行自动生成，中文不转义）。

主要字段：

| 字段 | 默认 | 说明 |
|---|---|---|
| `Hotkey` / `ContainerHotkey` | F10 / F9 | 面板与远程开箱快捷键 |
| `OnlyExistingBuildings` | true | 只推荐存档里已建好的建筑 |
| `Rules[]` | 9 条 | 规则：特性（权重）→ 工作 + 帽子 + 权重 |
| `Fallback` | 默认采集 | 一条特性都没命中时使用 |
| `LockedHats` / `HatPreferences` | 空 | 村民名 → 锁定帽 / 偏好帽 |
| `LockedWorkplaces` | 空 | 锁定的岗位（楼层:地址） |
| `ManualPicks` | 空 | 场景+岗位 → 手选村民 |
| `ExcludedWorkplaceNames` | 营火、篝火 | 名称包含即不显示 |
| `ExcludedWorkplaceWhitelist` | 篝火锅 | 命中排除词也保留 |
| `DimensionModel` | 内置 | 六维模型（当前只诊断） |

默认规则：伐木 / 采矿 / 农业 / 畜牧 / 渔业 / 制作 / 巡逻 / 瞭望塔 / 弩炮 + 兜底采集。完整字段与默认值见 [设计文档第 8 节](../docs/设计文档_v0.3.0.md#82-配置字段)。

调参示例（把「爱偷懒」也允许去钓鱼，并降低规则权重）：

```json
{
  "Id": "fishing",
  "DisplayName": "渔业",
  "Attributes": ["Attribute_Fast", "Attribute_Lucky", "Attribute_Lazy"],
  "AttributeWeights": { "Attribute_Fast": 2, "Attribute_Lucky": 1, "Attribute_Lazy": 1 },
  "NegativeAttributes": { "Attribute_Slow": 2 },
  "Work": "WorkTypeDesignatedWorkplace_WorkHut_FishingHut",
  "Hat": "Hat_Job13_Fi_T1",
  "Weight": 8
}
```

改完保存，重启游戏或按 F5 生效。

---

## 8. 已知限制与风险

1. **运行期写回未全量验证**：方法按候选名宽松匹配，失败会记录 `[call]` 并降级；先单行试，再批量。
2. **游戏更新风险**：Il2CppInterop 代理与偏移可能失效，需重新生成 `BepInEx\interop`；配置与源码不受影响。
3. **岗位容量**：读不到 `WorkerMax` 时按 1 假设并在面板标注。
4. **隐藏占用**：游戏侧 WorkerNum 大于本地占用时只提示；内部残留登记无法清除，建议拆除重建。
5. **共享帽型**：采矿/瞭望/弩炮共用猎人帽、巡逻复用伐木帽、渔业帽无枚举映射，换帽会跳过。
6. **只扫当前场景**：切换场景后需 F5。
7. **IMGUI 中文**：依赖系统字体回退，显示方框时把别名改成英文。
8. **容器转移能力未接入 UI**：`ContainerTransferService` 已实现，当前无入口。

---

## 9. 代码结构

```
WarotaAutoAssign/
├─ Plugin.cs                    BepInEx 入口：读配置、注册面板、安装光标补丁
├─ Core/
│  ├─ RuleConfig.cs             JSON 配置、默认规则、迁移
│  ├─ RuleEngine.cs             规则打分与建筑匹配
│  ├─ AttributeNames.cs         特性中文名
│  ├─ VillagerScanner.cs        村民/岗位/帽子库存只读扫描
│  ├─ JobBoard.cs               岗位板 + 全局贪心推荐
│  ├─ DimensionScorer.cs        六维评分（P0 只诊断）
│  ├─ AllocationArbiter.cs      帽子仲裁
│  ├─ BatchPlanner.cs           批量预检
│  ├─ HatPreferenceEngine.cs    战斗向帽子推荐
│  ├─ EquipmentPlanner.cs       帽子需求/缺口/分配
│  ├─ WardrobeScanner.cs        服装槽只读扫描
│  ├─ WardrobePlanner.cs        服装推荐
│  ├─ WardrobeService.cs        穿服装与回滚
│  ├─ ContainerInventory.cs     容器句柄与读取
│  ├─ ContainerScanner.cs       全图容器聚合
│  ├─ ContainerMenuService.cs   远程开箱
│  ├─ ContainerTransferService.cs 容器转移（预留）
│  ├─ AssignService.cs          派工/换帽写回
│  ├─ DismissService.cs         解雇残留登记
│  ├─ UndoService.cs            撤销栈
│  ├─ SnapshotExporter.cs       F8 快照
│  ├─ DiagnosticsProbe.cs       F6 诊断
│  ├─ GameReflect.cs            反射层（无编译期游戏依赖）
│  └─ HatProbe.cs               换帽探针（默认关闭）
└─ UI/
   ├─ AutoAssignPanel.cs        主面板（岗位 / 帽子 / 装备）
   ├─ RemoteBoxPanel.cs         远程开箱浮条
   ├─ CursorGuard.cs            光标与输入补丁
   └─ LocalizeProbe.cs          本地化探针
```

设计要点：

- **不编译期依赖游戏类型**：全部通过 `GameReflect` 按名字解析，签名不匹配只降级失败。
- **只读扫描 + 方法调用执行**：读取走属性/字段，写入一律调用游戏入口方法，写后回读。
- **不碰存档**：插件不打开、不写 `userdata` 下任何文件。

---

## 10. 部署脚本

```powershell
powershell -ExecutionPolicy Bypass -File .\deploy.ps1
powershell -ExecutionPolicy Bypass -File .\deploy.ps1 -TargetDir "D:\test-plugins"
```

脚本会：检测 `Warota` 进程 → 找 `bin` 下最新 dll → 复制 dll/pdb → SHA256 校验 → 提示启动游戏。默认目标 `F:\Steam\steamapps\common\WarotaDemonKingCastle\BepInEx\plugins`。

脚本保持纯 ASCII：PowerShell 5.1 读取无 BOM 的 .ps1 时按 ANSI 解释，中文路径会损坏。

---

## 11. 文档

- [设计文档 v0.3.0](../docs/设计文档_v0.3.0.md)：架构、数据模型、算法、执行流程、UI、配置、项目结构、部署、测试、维护。
- [使用说明](../docs/使用说明.md)：安装、三页用法、快捷键、常见问题、卸载。
