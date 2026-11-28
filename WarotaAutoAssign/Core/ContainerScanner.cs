using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace WarotaAutoAssign.Core
{
    // 某堆物品所在的位置信息（用于让玩家能找到箱子）
    internal sealed class ItemLocation
    {
        // 容器名（箱子/储物设施的显示名）
        public string ContainerName;

        // 容器类型名
        public string ContainerType;

        // 所属房屋/建筑名（第二阶段再补）
        public string HouseName;

        // 所在场景名
        public string SceneName;

        // 网格坐标文本
        public string Position;
    }

    // 一种物品的汇总：总量 + 分布
    internal sealed class ItemSummary
    {
        // 物品键（显示名）
        public string Key;

        // 全图总量
        public int Total;

        // 分布位置
        public List<ItemLocation> Locations = new List<ItemLocation>();

        // 汇总进来的原始物品 id（用于诊断 id 映射是否错位）
        public HashSet<int> ItemIds = new HashSet<int>();
    }

    // 单次扫描结果
    internal sealed class ContainerScanResult
    {
        // 按总量排序后的物品列表
        public List<ItemSummary> Items = new List<ItemSummary>();

        // 扫到的容器数量
        public int ContainerCount;

        // 扫到的物品堆叠数量
        public int StackCount;

        // 扫描过程中的提示（数据源未就绪、字段未命中）
        public List<string> Notes = new List<string>();
    }

    // 全图容器扫描器：严格只读
    // 数据源：Game.GameManager.GameData.storageBoxDataArray（存档模型，实时状态）
    internal static class ContainerScanner
    {
        // 物品 id -> 显示名 缓存
        static readonly Dictionary<int, string> ItemNameCache = new Dictionary<int, string>();

        // 场景 id + 语言 -> 显示名 缓存
        static readonly Dictionary<string, string> FieldNameCache = new Dictionary<string, string>();

        // 缓存的 GameManager 类型
        static Type _gameManagerType;

        // 缓存的 ItemParam.GetName(int) 方法
        static MethodInfo _itemGetName;

        // 扫描全图所有容器
        public static ContainerScanResult Scan()
        {
            var result = new ContainerScanResult();

            // 物品键 -> 汇总
            var dict = new Dictionary<string, ItemSummary>(StringComparer.OrdinalIgnoreCase);

            // 存档数据模型（GameManager 的静态属性）
            var gameData = ReadGameData();
            if (gameData == null)
            {
                result.Notes.Add("未读到 Game.GameManager.GameData，请先进入存档");
                return result;
            }

            // 储物箱
            ScanStorageBoxes(gameData, result, dict);

            // 玩家随身背包
            ScanPlayerInventory(gameData, result, dict);

            // 按总量从多到少排序
            result.Items = dict.Values.OrderByDescending(v => v.Total).ThenBy(v => v.Key, StringComparer.Ordinal).ToList();

            // 给面板提供诊断提示
            if (result.ContainerCount == 0)
            {
                result.Notes.Add("没有读到任何有物品的容器，请按 F6 查看诊断日志");
            }

            return result;
        }

        // 扫描所有储物箱
        static void ScanStorageBoxes(object gameData, ContainerScanResult result, Dictionary<string, ItemSummary> dict)
        {
            // 存档里所有已放置的箱子（跨场景）
            var boxes = GameReflect.Read(gameData, "storageBoxDataArray", "StorageBoxDataArray");
            if (boxes == null)
            {
                result.Notes.Add("GameData 上没有 storageBoxDataArray 字段");
                return;
            }

            foreach (var box in GameReflect.Enumerate(boxes))
            {
                if (box == null)
                {
                    continue;
                }

                // IsUsed 明确为 false 才跳过，读不到时保持纳入
                var usedObj = GameReflect.Read(box, "IsUsed", "isUsed");
                if (usedObj is bool used && !used)
                {
                    continue;
                }

                // 场景 id 与网格坐标
                var fieldId = ToInt(GameReflect.Read(box, "FieldId", "fieldId"), -1);
                var posObj = GameReflect.Read(box, "Pos", "pos");
                var location = BuildBoxLocation(fieldId, posObj);

                // 箱子里的物品数组
                var itemsRaw = GameReflect.Read(box, "StorageBoxItemDataArray", "storageBoxItemDataArray");
                var stacks = AddItems(result, dict, location, itemsRaw);
                if (stacks > 0)
                {
                    result.ContainerCount++;
                }
            }
        }

        // 扫描玩家随身背包
        static void ScanPlayerInventory(object gameData, ContainerScanResult result, Dictionary<string, ItemSummary> dict)
        {
            var inventory = GameReflect.Read(gameData, "itemInvntory", "ItemInvntory", "itemInventory");
            if (inventory == null)
            {
                return;
            }

            var fieldId = ToInt(GameReflect.Read(gameData, "fieldId", "FieldId"), -1);

            var location = new ItemLocation
            {
                ContainerName = "随身背包",
                ContainerType = "ItemInvntory",
                SceneName = ResolveFieldName(fieldId),
                Position = "-"
            };

            // 背包的 Data 是固定 2048 槽的数组，未使用区域可能有脏数据
            // 必须用游戏自己的 GetNum() 限定有效范围，再逐槽 GetItemData(i)
            var count = ToInt(InvokeNoArg(inventory, "GetNum"), -1);
            var stacks = 0;

            if (count >= 0)
            {
                for (var i = 0; i < count; i++)
                {
                    if (AddEntry(result, dict, location, InvokeIntArg(inventory, "GetItemData", i)))
                    {
                        stacks++;
                    }
                }
            }
            else
            {
                // 读不到 GetNum 时退回整数组遍历
                var data = GameReflect.Read(inventory, "Data", "data");
                stacks = AddItems(result, dict, location, data);
            }

            if (stacks > 0)
            {
                result.ContainerCount++;
            }
        }

        // 把物品数组累加进汇总，返回有效堆叠数
        static int AddItems(ContainerScanResult result, Dictionary<string, ItemSummary> dict, ItemLocation location, object itemsRaw)
        {
            if (itemsRaw == null)
            {
                return 0;
            }

            var added = 0;

            foreach (var entry in GameReflect.Enumerate(itemsRaw))
            {
                if (AddEntry(result, dict, location, entry))
                {
                    added++;
                }
            }

            return added;
        }

        // 累加单个物品堆叠
        static bool AddEntry(ContainerScanResult result, Dictionary<string, ItemSummary> dict, ItemLocation location, object entry)
        {
            if (entry == null)
            {
                return false;
            }

            // StorageBoxItemData / sItemData 都是 { Id, Rank, Num }
            var id = ToInt(GameReflect.Read(entry, "Id", "id"), 0);
            var num = ToInt(GameReflect.Read(entry, "Num", "num"), 0);

            // 空槽位
            if (id <= 0 || num <= 0)
            {
                return false;
            }

            var key = ResolveItemName(id);

            if (!dict.TryGetValue(key, out var summary))
            {
                summary = new ItemSummary { Key = key };
                dict[key] = summary;
            }

            summary.Total += num;
            summary.Locations.Add(location);
            summary.ItemIds.Add(id);
            result.StackCount++;
            return true;
        }

        // 组装箱子位置信息
        static ItemLocation BuildBoxLocation(int fieldId, object posObj)
        {
            var fieldName = ResolveFieldName(fieldId);
            var pos = FormatGrid(posObj);

            return new ItemLocation
            {
                ContainerType = "储物箱",
                ContainerName = (string.IsNullOrEmpty(fieldName) ? "储物箱" : fieldName + "储物箱") + "(" + pos + ")",
                HouseName = null,
                SceneName = fieldName,
                Position = "(" + pos + ")"
            };
        }

        // 把 Vector3Int 网格坐标格式化成 "x,y,z"
        static string FormatGrid(object vector)
        {
            if (vector == null)
            {
                return "?";
            }

            var x = GameReflect.Describe(GameReflect.Read(vector, "x", "X"));
            var y = GameReflect.Describe(GameReflect.Read(vector, "y", "Y"));
            var z = GameReflect.Describe(GameReflect.Read(vector, "z", "Z"));

            return x + "," + y + "," + z;
        }

        // 通过 ItemParam.GetName(int) 取物品显示名
        internal static string ResolveItemName(int id)
        {
            if (ItemNameCache.TryGetValue(id, out var cached))
            {
                return cached;
            }

            string name = null;

            var itemParam = ReadGameManagerStatic("ItemParam", "itemParam");
            if (itemParam != null)
            {
                if (_itemGetName == null)
                {
                    _itemGetName = itemParam.GetType().GetMethod(
                        "GetName",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                        null,
                        new[] { typeof(int) },
                        null);
                }

                if (_itemGetName != null)
                {
                    try
                    {
                        name = _itemGetName.Invoke(itemParam, new object[] { id }) as string;
                    }
                    catch
                    {
                        // 取不到名字时退回 id
                    }
                }
            }

            // 参数表还没加载时不要缓存兜底名，避免之后一直显示 id
            if (string.IsNullOrEmpty(name))
            {
                return "物品#" + id;
            }

            // 首次解析时记录 id->名称，便于核对映射是否错位
            if (ItemNameCache.Count < 80)
            {
                Plugin.Logger?.LogInfo("[diag] 物品 id " + id + " -> " + name);
            }

            ItemNameCache[id] = name;
            return name;
        }

        // 通过 FieldParam 取场景显示名（按游戏当前语言取对应项）
        internal static string ResolveFieldName(int fieldId)
        {
            if (fieldId < 0)
            {
                return null;
            }

            var language = ReadCurrentLanguage();
            var cacheKey = fieldId + ":" + language;
            if (FieldNameCache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }

            string name = null;

            var fieldParam = ReadGameManagerStatic("FieldParam", "fieldParam");
            if (fieldParam != null)
            {
                var paramArray = GameReflect.Read(fieldParam, "Param", "param");
                if (paramArray != null)
                {
                    foreach (var data in GameReflect.Enumerate(paramArray))
                    {
                        if (data == null)
                        {
                            continue;
                        }

                        // 按 FieldParamData.Id 匹配存档里的 FieldId
                        if (ToInt(GameReflect.Read(data, "Id", "id"), -1) != fieldId)
                        {
                            continue;
                        }

                        // NameArray 按语言索引，取当前界面语言；越界时退回第一个非空值
                        var nameArray = GameReflect.Read(data, "NameArray", "nameArray");
                        name = StringAt(nameArray, language);
                        if (string.IsNullOrEmpty(name))
                        {
                            name = FirstString(nameArray);
                        }

                        break;
                    }
                }
            }

            // 参数表还没加载时不要缓存兜底名
            if (string.IsNullOrEmpty(name))
            {
                return "#" + fieldId;
            }

            FieldNameCache[cacheKey] = name;
            return name;
        }

        // 读游戏当前界面语言（ConfigData.language）
        internal static int ReadCurrentLanguage()
        {
            var config = ReadGameManagerStatic("ConfigData", "configData");
            return config == null ? -1 : ToInt(GameReflect.Read(config, "language", "Language"), -1);
        }

        // 从字符串数组按索引取值，越界或失败返回 null
        static string StringAt(object array, int index)
        {
            if (array == null || index < 0)
            {
                return null;
            }

            try
            {
                var prop = array.GetType().GetProperty("Item");
                if (prop != null)
                {
                    return prop.GetValue(array, new object[] { index }) as string;
                }
            }
            catch
            {
                // 继续尝试 IList
            }

            try
            {
                var list = array as System.Collections.IList;
                if (list != null && index < list.Count)
                {
                    return list[index] as string;
                }
            }
            catch
            {
                // 取不到按 null 处理
            }

            return null;
        }

        // 取字符串数组里的第一个非空值
        static string FirstString(object array)
        {
            if (array == null)
            {
                return null;
            }

            foreach (var value in GameReflect.Enumerate(array))
            {
                if (value is string text && !string.IsNullOrEmpty(text))
                {
                    return text;
                }
            }

            return null;
        }

        // 读取 GameManager 上的静态参数表
        static object ReadGameManagerStatic(params string[] names)
        {
            if (_gameManagerType == null)
            {
                _gameManagerType = GameReflect.FindType("Game.GameManager");
            }

            return _gameManagerType == null ? null : GameReflect.ReadStatic(_gameManagerType, names);
        }

        // 读取存档数据模型
        static object ReadGameData()
        {
            return ReadGameManagerStatic("GameData", "gameData");
        }

        // 安全转 int
        static int ToInt(object value, int fallback)
        {
            if (value == null)
            {
                return fallback;
            }

            try
            {
                return Convert.ToInt32(value);
            }
            catch
            {
                return fallback;
            }
        }

        // 调用无参实例方法
        static object InvokeNoArg(object target, string name)
        {
            try
            {
                var method = target.GetType().GetMethod(
                    name,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                    null,
                    Type.EmptyTypes,
                    null);

                return method == null ? null : method.Invoke(target, null);
            }
            catch
            {
                return null;
            }
        }

        // 调用单 int 参数的实例方法
        static object InvokeIntArg(object target, string name, int arg)
        {
            try
            {
                var method = target.GetType().GetMethod(
                    name,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                    null,
                    new[] { typeof(int) },
                    null);

                return method == null ? null : method.Invoke(target, new object[] { arg });
            }
            catch
            {
                return null;
            }
        }

        // 诊断：输出数据源与字段命中情况
        public static void RunDiagnostics()
        {
            Plugin.Logger?.LogInfo("[diag] ===== 容器扫描诊断开始 =====");

            var gameData = ReadGameData();
            Plugin.Logger?.LogInfo("[diag] GameData = " + (gameData == null ? "未读到" : gameData.GetType().FullName));

            if (gameData != null)
            {
                var boxes = GameReflect.Read(gameData, "storageBoxDataArray", "StorageBoxDataArray");
                Plugin.Logger?.LogInfo("[diag] storageBoxDataArray = " + DescribeArray(boxes));

                // 箱子里的异常堆叠同样逐条打印
                DumpBoxLargeStacks(boxes);

                var inventory = GameReflect.Read(gameData, "itemInvntory", "ItemInvntory", "itemInventory");
                Plugin.Logger?.LogInfo("[diag] itemInvntory = " + (inventory == null ? "未读到" : inventory.GetType().FullName));

                if (inventory != null)
                {
                    Plugin.Logger?.LogInfo("[diag] 背包 max = " + GameReflect.Describe(GameReflect.Read(inventory, "max", "Max")));

                    // 有效槽位数：Data 是 2048 长度的固定数组，未使用区域有脏数据
                    var validCount = ToInt(InvokeNoArg(inventory, "GetNum"), -1);
                    Plugin.Logger?.LogInfo("[diag] 背包 GetNum = " + validCount);

                    var invData = GameReflect.Read(inventory, "Data", "data");
                    Plugin.Logger?.LogInfo("[diag] 背包 Data = " + DescribeArray(invData));

                    // 只打印有效槽位里的大数值
                    DumpInventoryLargeStacks(inventory, validCount, invData);
                }

                // 与物品汇总交叉验证：如果 money 恰好等于某个异常总量，说明读到了货币槽
                Plugin.Logger?.LogInfo("[diag] GameData.money = " + GameReflect.Describe(GameReflect.Read(gameData, "money", "Money")));
                Plugin.Logger?.LogInfo("[diag] GameData.totalVillagerNum = " + GameReflect.Describe(GameReflect.Read(gameData, "totalVillagerNum", "TotalVillagerNum")));

                var fieldId = ToInt(GameReflect.Read(gameData, "fieldId", "FieldId"), -1);
                Plugin.Logger?.LogInfo("[diag] 当前 fieldId = " + fieldId + " (" + ResolveFieldName(fieldId) + ")");
            }

            Plugin.Logger?.LogInfo("[diag] ItemParam = " + DescribeObject(ReadGameManagerStatic("ItemParam", "itemParam")));
            Plugin.Logger?.LogInfo("[diag] FieldParam = " + DescribeObject(ReadGameManagerStatic("FieldParam", "fieldParam")));

            var result = Scan();
            Plugin.Logger?.LogInfo("[diag] 容器数=" + result.ContainerCount + " 物品堆叠=" + result.StackCount + " 物品种类=" + result.Items.Count);

            foreach (var item in result.Items.Take(10))
            {
                var first = item.Locations.FirstOrDefault();
                Plugin.Logger?.LogInfo("[diag] 物品 " + item.Key + " 总量=" + item.Total
                    + " 位置数=" + item.Locations.Count
                    + " ids=[" + string.Join(",", item.ItemIds) + "]"
                    + " 首处=" + (first == null ? "-" : first.ContainerName));
            }

            foreach (var note in result.Notes)
            {
                Plugin.Logger?.LogWarning("[diag] " + note);
            }

            Plugin.Logger?.LogInfo("[diag] ===== 容器扫描诊断结束 =====");
        }

        // 数组描述：数量 + 元素类型
        static string DescribeArray(object array)
        {
            if (array == null)
            {
                return "未读到";
            }

            var count = GameReflect.Enumerate(array).Count();
            return count + " 个元素 (" + array.GetType().Name + ")";
        }

        // 对象描述：类型名
        static string DescribeObject(object obj)
        {
            return obj == null ? "未读到" : obj.GetType().FullName;
        }

        // 打印数量异常的背包堆叠，帮助确认 Num 字段是否读错
        static void DumpLargeStacks(object itemsRaw, string label)
        {
            if (itemsRaw == null)
            {
                return;
            }

            var index = 0;
            var printed = 0;

            foreach (var entry in GameReflect.Enumerate(itemsRaw))
            {
                if (entry == null)
                {
                    index++;
                    continue;
                }

                var num = ToInt(GameReflect.Read(entry, "Num", "num"), 0);
                if (num >= 10000)
                {
                    var id = ToInt(GameReflect.Read(entry, "Id", "id"), 0);
                    var rank = ToInt(GameReflect.Read(entry, "Rank", "rank"), 0);
                    var time = GameReflect.Describe(GameReflect.Read(entry, "Time", "time"));
                    Plugin.Logger?.LogInfo("[diag] " + label + " 槽" + index + ": Id=" + id + " Rank=" + rank + " Num=" + num + " Time=" + time);
                    printed++;

                    // 避免刷爆日志
                    if (printed >= 40)
                    {
                        Plugin.Logger?.LogInfo("[diag] " + label + " 大数值槽位过多，已截断");
                        break;
                    }
                }

                index++;
            }

            if (printed == 0)
            {
                Plugin.Logger?.LogInfo("[diag] " + label + " 没有 Num>=10000 的槽位");
            }
        }

        // 只遍历有效槽位（GetNum 范围），避免固定数组里的脏数据
        static void DumpInventoryLargeStacks(object inventory, int validCount, object invData)
        {
            if (validCount < 0)
            {
                DumpLargeStacks(invData, "背包");
                return;
            }

            var printed = 0;

            for (var i = 0; i < validCount; i++)
            {
                var entry = InvokeIntArg(inventory, "GetItemData", i);
                var num = ToInt(GameReflect.Read(entry, "Num", "num"), 0);

                if (num < 10000)
                {
                    continue;
                }

                var id = ToInt(GameReflect.Read(entry, "Id", "id"), 0);
                var rank = ToInt(GameReflect.Read(entry, "Rank", "rank"), 0);
                var time = GameReflect.Describe(GameReflect.Read(entry, "Time", "time"));
                Plugin.Logger?.LogInfo("[diag] 背包 有效槽" + i + ": Id=" + id + " Rank=" + rank + " Num=" + num + " Time=" + time);
                printed++;

                // 避免刷爆日志
                if (printed >= 40)
                {
                    Plugin.Logger?.LogInfo("[diag] 背包有效槽位大数值过多，已截断");
                    return;
                }
            }

            if (printed == 0)
            {
                Plugin.Logger?.LogInfo("[diag] 背包有效槽位没有 Num>=10000");
            }
        }

        // 打印箱子里数量异常的堆叠
        static void DumpBoxLargeStacks(object boxes)
        {
            if (boxes == null)
            {
                return;
            }

            var printed = 0;

            foreach (var box in GameReflect.Enumerate(boxes))
            {
                if (box == null)
                {
                    continue;
                }

                var used = GameReflect.Read(box, "IsUsed", "isUsed");
                if (used is bool u && !u)
                {
                    continue;
                }

                var itemsRaw = GameReflect.Read(box, "StorageBoxItemDataArray", "storageBoxItemDataArray");
                if (itemsRaw == null)
                {
                    continue;
                }

                var fieldId = ToInt(GameReflect.Read(box, "FieldId", "fieldId"), -1);
                var pos = FormatGrid(GameReflect.Read(box, "Pos", "pos"));

                foreach (var entry in GameReflect.Enumerate(itemsRaw))
                {
                    if (entry == null)
                    {
                        continue;
                    }

                    var num = ToInt(GameReflect.Read(entry, "Num", "num"), 0);
                    if (num < 10000)
                    {
                        continue;
                    }

                    var id = ToInt(GameReflect.Read(entry, "Id", "id"), 0);
                    var rank = ToInt(GameReflect.Read(entry, "Rank", "rank"), 0);
                    Plugin.Logger?.LogInfo("[diag] 箱 field=" + fieldId + " pos=(" + pos + "): Id=" + id + " Rank=" + rank + " Num=" + num);
                    printed++;

                    // 避免刷爆日志
                    if (printed >= 40)
                    {
                        Plugin.Logger?.LogInfo("[diag] 箱子大数值堆叠过多，已截断");
                        return;
                    }
                }
            }

            if (printed == 0)
            {
                Plugin.Logger?.LogInfo("[diag] 箱子没有 Num>=10000 的堆叠");
            }
        }
    }
}
