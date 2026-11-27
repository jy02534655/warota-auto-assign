# Warota 自动分配帽子与工作（BepInEx 插件）

针对《ワロタ、俺の家のとなり魔王城www》（Steam AppID 2860490，Unity 6000.2.15f1，IL2CPP x64）的独立面板插件，包含两个功能：

1. **自动分配帽子与工作**（`F10`）：按特性给每个村民推荐「工作 + 帽子」，可逐行手动改，再一次性批量应用。
2. **全图容器物品总览**（`F9`）：只读列出当前存档所有箱子/储物设施/房屋容器里的物品，按物品汇总总量并给出每处容器的名称、房屋、场景与坐标。

## 当前状态

| 项目 | 状态 |
|---|---|
| 版本 | 0.2.0 |
| 源码 | 完成 |
| 编译 | 通过（0 警告 / 0 错误，产物 `bin/Release/net6.0/WarotaAutoAssign.dll`） |
| 默认配置 JSON 生成 | 已离线验证（7 条规则 + 兜底，可回读） |
| 游戏内运行 | **未验证**（本机不具备启动游戏做注入验证的条件），两个面板均是 |

> 因此下面第 7 节「首次运行校准」是必经步骤，不是可选项。

---

## 1. 前置条件

1. **BepInEx 6 Bleeding Edge（IL2CPP x64）**，构建号 789 及以上。
   下载页：<https://builds.bepinex.dev/projects/bepinex_be>，选 `BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.xxx+xxxx.zip`。
   BepInEx 5 不适用于本游戏（IL2CPP）。
2. 游戏本体（Steam 正常安装，x64，无 EAC/BattlEye/Denuvo）。
3. 编译时才需要：.NET SDK 6+（本仓库用 SDK 9 编译通过）。

---

## 2. 安装步骤（手动，不改动任何已有游戏文件）

1. 备份存档：复制 `WarotaDemonKingCastle\userdata\` 与 `userdataBackup\` 到别处。
2. 把 BepInEx zip **解压到游戏根目录**（与 `Warota.exe` 同级）。
   这一步只会新增 `winhttp.dll`、`doorstop_config.ini`、`BepInEx\` 目录，不会覆盖游戏原文件。
3. 启动游戏一次，等待进入标题画面后退出。
   目的：让 BepInEx 生成 `BepInEx\interop\`（IL2CPP 代理程序集）。日志见 `BepInEx\LogOutput.log`。
4. 把 `WarotaAutoAssign.dll` 复制到 `BepInEx\plugins\`。
5. 启动游戏，日志应出现：

   ```
   [WarotaAutoAssign] 开始加载
   [WarotaAutoAssign] 规则条目数 = 7，快捷键 = F10
   [WarotaAutoAssign] 加载完成，按 F10 打开自动分配面板，按 F9 打开容器总览
   [ui] AutoAssignPanel 已挂载
   [ui] ContainerPanel 已挂载
   ```

6. 进游戏后按 **F10** 打开自动分配面板，按 **F9** 打开容器物品总览。

**卸载**：删除 `BepInEx\plugins\WarotaAutoAssign.dll`、`BepInEx\config\warota.autoassign\`。
彻底还原游戏目录：再删除 `winhttp.dll`、`doorstop_config.ini`、`BepInEx\` 整个目录。

> 插件本身不写存档、不改游戏目录内任何文件；但「全部应用」会真实改变游戏内派工与装备，随后的自动存档会记录这些变化，所以第 1 步备份建议照做。

---

## 3. 编译

```powershell
cd WarotaAutoAssign
dotnet build -c Release `
  -p:BepInExDir="F:\Steam\steamapps\common\WarotaDemonKingCastle\BepInEx\core" `
  -p:InteropDir="F:\Steam\steamapps\common\WarotaDemonKingCastle\BepInEx\interop"
```

- 不传参数时，工程默认使用仓库内 `tools\BepInEx\BepInEx\core` 与 `tools\unityref`（已随本工作区准备好，可直接 `dotnet build -c Release`）。
- `InteropDir` 必须指向 BepInEx 首次运行后生成的 `interop` 目录（提供 `UnityEngine.*.dll` 代理）。找不到时自动回退到 `tools\unityref` 的 Unity 参考程序集，仅用于编译，运行期仍由 BepInEx interop 接管。
- 产物：`WarotaAutoAssign\bin\Release\net6.0\WarotaAutoAssign.dll`（只依赖 BepInEx，不需要附带其它 dll）。

---

## 4. 面板功能

| 区域 | 行为 |
|---|---|
| 快捷键 | 自动分配面板默认 `F10`（`hotkey`）；容器总览默认 `F9`（`containerHotkey`），两者相同会自动把容器面板退到 F9 |
| 表格列 | 勾选 / 名字 / 当前工作 / 当前帽子 / 建议工作 / 建议帽子 / 建议理由（命中特性） |
| 下拉 | 点「建议工作」或「建议帽子」按钮展开，可选「自动（按规则重算）」、任一规则、兜底规则 |
| 刷新 | 重新扫描场景内村民并重算建议 |
| 诊断 | 把关键类型的成员/方法签名与扫描结果写进 `BepInEx\LogOutput.log` |
| 严格校验库存 | 勾选时，读不到帽子库存的村民默认不勾选；取消勾选可放行 |
| 全部应用 | 对已勾选行依次调用游戏自己的派工 / 换帽方法，明细写日志 |
| 取消 | 关闭面板，不做任何修改 |

**默认勾选规则**：出现以下任一情况时会标 ⚠ 并默认不勾选（仍可手动勾上）：

1. 工位冲突：同一工作被超过 `maxPerWork`（默认 1）人选中；
2. 帽子不在库存（能读到库存时）；
3. 无法校验库存（`strictInventory = true` 时）；
4. 工作与帽子组合不在规则表内。

---

## 5. 全图容器物品总览（`F9`）

针对「为了找一样东西满地图跑」的场景，只读汇总当前存档里所有容器中的物品。

| 区域 | 行为 |
|---|---|
| 快捷键 | 默认 `F9`（配置项 `containerHotkey`），与自动分配面板互不干扰 |
| 物品行 | 物品键 / 全图总量 / 位置数 / 前 4 处分布摘要 |
| 展开 | 点物品名展开，逐条列出：容器名 / 容器类型 / 所属房屋 / 场景 / 网格坐标 |
| 搜索 | 按物品键子串过滤，大小写不敏感 |
| 刷新 | 重新扫描当前存档的所有容器 |
| 诊断 | 输出数据源、数组元素数量、物品/场景参数表解析情况 |
| 关闭 | 仅关闭面板 |

聚合逻辑：

1. 数据源是存档模型，不是场景对象：`Game.GameManager.GameData` → `storageBoxDataArray`（`StorageBoxData` 数组）；
2. 每个箱子读 `FieldId` + `Pos`（`Vector3Int` 网格坐标）+ `StorageBoxItemDataArray`（`Id`/`Rank`/`Num`）；
3. 玩家随身背包单独汇总：`GameData.itemInvntory.Data`；
4. 物品显示名走 `GameManager.ItemParam.GetName(int)`，场景名走 `GameManager.FieldParam` 的 `Param[].NameArray`；
5. 同一物品跨容器累加总量，列表按总量降序排列。

只读保证：本功能只有静态属性/字段读取，不调用任何 setter、不改存档、不移动物品。

---

## 6. 配置文件 `BepInEx\config\warota.autoassign\rules.json`

首次运行自动生成（中文不转义，可直接手改）。字段：

| 字段 | 说明 |
|---|---|
| `hotkey` | 自动分配面板快捷键，默认 `F10` |
| `containerHotkey` | 容器总览面板快捷键，默认 `F9` |
| `maxPerWork` | 同一工作最多几人，超出算工位冲突，默认 `1` |
| `strictInventory` | 无法校验帽子库存时是否默认不勾选，默认 `true` |
| `allowAnyWorkHatPair` | 是否允许规则表内不存在的工作+帽子组合，默认 `false` |
| `rules[]` | 决策规则数组 |
| `rules[].id` | 规则标识（日志用） |
| `rules[].displayName` | 下拉列表显示名 |
| `rules[].attributes` | 特性键，可写 `Attribute_Workaholic` 或简写 `Workaholic` |
| `rules[].match` | `any`（命中任一，默认）/ `all`（必须全部命中） |
| `rules[].work` | 建议工作，优先写 `WorkType` 枚举名 |
| `rules[].hat` | 建议帽子，写 HatType 枚举名或帽子资源名（如 `Hat_Job02_Ln_T1`） |
| `rules[].weight` | 权重，得分 = 命中特性数 × weight，取最高分规则 |
| `rules[].reason` | 理由前缀，面板会自动追加命中的特性中文名 |
| `fallback` | 一条特性都没命中时使用的兜底规则，可为 `null` |
| `workAliases` / `hatAliases` / `attributeAliases` | 键 → 中文显示名 |
| `hatItemIds` | 帽子键 → 数字 itemId；目标方法只接受 int 时用得上 |

调参示例（把「懒惰」也允许去钓鱼，并降低伐木权重）：

```json
{
  "Id": "fishing",
  "DisplayName": "渔业",
  "Attributes": ["Attribute_Slow", "Attribute_Introvert", "Attribute_Lazy"],
  "Work": "WorkTypeDesignatedWorkplace_WorkHut_FishingHut",
  "Hat": "Hat_Job13_Fi_T1",
  "Weight": 8
}
```

---

## 7. 首次运行校准（重要）

文件分析只能确认**类型名与字段名**，无法确认运行期方法签名。插件因此走「按名字 + 按参数类型宽松匹配」的反射调用，并在失败时输出可用签名。建议流程：

1. 进游戏 → F10 / F9 各点一次「诊断」→ 退出游戏。
2. 打开 `BepInEx\LogOutput.log`，搜 `[diag]`：
   - 村民来源已是 `Game.Chara.CharaList`，日志应出现 `[scan] CharaList 共 N 个角色，其中村民 M 个`；
   - 容器来源已是 `GameManager.GameData`，日志应出现 `storageBoxDataArray = N 个元素`；
   - 工作 / 换帽的写入入口仍待确认，`[call]` 会打印实际调用与签名不匹配信息。
3. 若面板显示「未扫描到村民 / 没有符合条件的物品」或建议全为空，把 `[diag]`、`[reflect]`、`[scan]` 三段日志发回来，按实际字段调整即可。

### 容器总览数据源（已用 interop 元数据确认）

| # | 项 | 实际来源 |
|---|---|---|
| 1 | 存档模型 | `Game.GameManager.GameData`（public static） |
| 2 | 箱子数组 | `GameData.storageBoxDataArray`（`StorageBoxData[]`） |
| 3 | 箱子字段 | `FieldId` / `Pos:Vector3Int` / `IsUsed` / `StorageBoxItemDataArray` |
| 4 | 物品字段 | `StorageBoxItemData.Id` / `Rank` / `Num` |
| 5 | 玩家背包 | `GameData.itemInvntory.Data`（`sItemData` 同样是 `Id`/`Rank`/`Num`） |
| 6 | 物品显示名 | `Game.GameManager.ItemParam.GetName(int)` |
| 7 | 场景显示名 | `Game.GameManager.FieldParam.Param[].NameArray`（按 `FieldParamData.Id == FieldId` 匹配） |

第二阶段的待补项：容器所属房屋/建筑名。`StorageBoxData` 本身不存名字，需要关联 `Game.field.StorageBoxLink.objectData` → `ObjectData.Param` → `ObjectParamData.NameArray`，或按 `(FieldId, Pos)` 关联 `ObjectData`。

搜这些关键字定位：

- `[diag]` 类型成员与方法签名
- `[reflect]` 类型解析结果 / 方法参数不匹配
- `[call]` 每次实际调用及抛错
- `[apply]` 批量应用明细
- `[scan]` 扫描数量、库存来源

---

## 8. 已知限制与风险

1. **运行期未验证**：若 `CharaVillager` 的字段名与猜测不同，面板会空列表但不影响游戏；改候选名后重启即可。
2. **派工入口可能不是 `WorkType`**：若游戏要求传「工位对象」而非工作枚举，`ApplyWork` 会失败并在日志给出签名；届时需要在 `AssignService` 里补一个「按工作类型查找工位对象」的分支。
3. **换帽同理**：若只接受 int itemId，请在 `rules.json` 的 `hatItemIds` 里补齐映射。
4. **DOTS/ECS 状态延迟**：派工与换帽通过游戏方法触发，实际生效可能在下一帧或次日结算时体现，面板「当前值」需点刷新才更新。
5. **容器可能不在托管对象上**：若储物设施由 ECS 实体承载，容器总览会扫不到；诊断日志表现为「容器数=0」。
6. **容器总量依赖实时场景**：面板只统计当前已加载（激活）的场景对象，切场景后需点「刷新」；未流式加载的区域不会出现在列表里。
7. **EA 更新**：游戏更新后 Il2CppInterop 代理与偏移可能失效，需重新生成 `BepInEx\interop`；配置与源码不受影响。
8. **IMGUI 中文**：面板用 Unity 内置 IMGUI，中文字形依赖系统字体回退；若显示方框，把 `rules.json` 的别名改成英文即可。

---

## 9. 代码结构

```
WarotaAutoAssign/
├─ Plugin.cs                    BepInEx 入口：读配置、注册并挂载两个面板
├─ Core/
│  ├─ RuleConfig.cs             JSON 配置模型、默认规则表、读写
│  ├─ RuleEngine.cs             特性打分决策、理由文本
│  ├─ VillagerScanner.cs        只读扫描村民/属性/工作/帽子 + 安全性校验
│  ├─ AssignService.cs          执行层：调用游戏派工/换帽方法
│  ├─ ContainerScanner.cs       只读扫描全图容器与物品，按物品聚合与定位
│  └─ GameReflect.cs            按名字反射解析类型/成员/方法（无编译期游戏依赖）
├─ UI/
│  ├─ AutoAssignPanel.cs        IMGUI 自动分配面板（F10）
│  └─ ContainerPanel.cs         IMGUI 容器物品总览面板（F9）
└─ WarotaAutoAssign.csproj
```

设计要点：

- **不编译期依赖游戏类型**：全部通过 `GameReflect` 按名字解析，因此不需要 Il2CppDumper 产物，签名不符时只会降级失败，不会让插件加载失败。
- **只读扫描 + 方法调用执行**：读取走属性/字段，写入一律调用游戏入口方法，避免与 DOTS 系统抢状态；容器总览全程只读。
- **不碰存档**：插件不打开、不写 `userdata` 下任何文件。
