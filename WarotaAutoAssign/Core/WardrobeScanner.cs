using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace WarotaAutoAssign.Core
{
    // 单个装备槽的只读快照
    internal sealed class WardrobeSlotInfo
    {
        // PartsSlotTypes 数值
        public int Slot;

        // 中文槽名（上衣/裤子/鞋/护符/饰品）
        public string SlotName;

        // 当前穿着的物品 id，0 表示空槽
        public int ItemId;

        // 强化等级
        public int Rank;

        // 物品显示名
        public string ItemName;

        // 是否带属性/效果（890 饰品与无属性件为 false）
        public bool HasStats;

        // ItemParamData.Type（UpperBody=45 / LowerBody=46 / Shoes=47 / Acces=48）
        public int ItemType;

        // PartsModelParamData.CombinationType（All=0 / None=1 / Setup=2）
        public int Combination;

        // 基础属性加成
        public int Atk;
        public int Mag;
        public int Def;
        public int Life;

        // 叠加数量上限（静态表里装备全为 0，运行时值待实测）
        public int MaxNum;

        // 条件效果需要的帽型
        public int RequestHat;

        // 附加效果文本（游戏自带拼装结果）
        public string EffectText;

        // 游戏自己判定的外观饰品
        public bool IsLookAcces;

        // 是否有连体占用（CombinationType != All）
        public bool IsCombined
        {
            get { return Combination != 0; }
        }
    }

    // 单个村民的装备快照
    internal sealed class VillagerWardrobe
    {
        // 对应村民
        public VillagerSnapshot Villager;

        // 4 个有属性槽 + 1 个外观槽
        public WardrobeSlotInfo Body;
        public WardrobeSlotInfo Leg;
        public WardrobeSlotInfo Shoes;
        public WardrobeSlotInfo Charm;
        public WardrobeSlotInfo Look;

        // 27 个 PartsModelId 原始值（探针用）
        public int[] PartsModelIds;

        // 角色状态里的总属性（探针用，判断是否含装备加成）
        public int StatusAtk;
        public int StatusDef;
        public int StatusMag;
    }

    // 村民装备只读扫描：P0 阶段只读不写，同时输出 4 项待实测的探针数据
    internal static class WardrobeScanner
    {
        // PartsSlotTypes 里与装备相关的槽位数值（元数据已核实）
        public const int SlotBody = 0;
        public const int SlotLeg = 6;
        public const int SlotShoes = 7;
        public const int SlotAcces0 = 11;
        public const int SlotAcces1 = 12;
        public const int SlotLookAcces0 = 25;
        public const int SlotLookAcces1 = 26;

        // 需要读的候选槽（护符/饰品内部索引待实测，所以两个都读）
        static readonly int[] ReadSlots = { SlotBody, SlotLeg, SlotShoes, SlotAcces0, SlotAcces1, SlotLookAcces0, SlotLookAcces1 };

        // 槽位中文名
        public static string SlotLabel(int slot)
        {
            switch (slot)
            {
                case SlotBody:
                    return "上衣";
                case SlotLeg:
                    return "裤子";
                case SlotShoes:
                    return "鞋";
                case SlotAcces0:
                    return "护符/饰品A";
                case SlotAcces1:
                    return "护符/饰品B";
                case SlotLookAcces0:
                    return "外观A";
                case SlotLookAcces1:
                    return "外观B";
                default:
                    return "槽" + slot;
            }
        }

        // 扫描全部村民的装备槽（只读）
        public static List<VillagerWardrobe> Scan(List<VillagerSnapshot> villagers)
        {
            var result = new List<VillagerWardrobe>();
            if (villagers == null)
            {
                return result;
            }

            foreach (var villager in villagers)
            {
                var wardrobe = ReadVillager(villager);
                if (wardrobe != null)
                {
                    result.Add(wardrobe);
                }
            }

            return result;
        }

        // 读单个村民的装备槽
        public static VillagerWardrobe ReadVillager(VillagerSnapshot villager)
        {
            if (villager == null || villager.Instance == null)
            {
                return null;
            }

            object status;
            try
            {
                status = VillagerScanner.ReadStatusOf(villager.Instance);
            }
            catch
            {
                return null;
            }

            if (status == null)
            {
                return null;
            }

            var wardrobe = new VillagerWardrobe { Villager = villager };

            // 先拿 27 槽的模型 id 原始值，兜底与探针都用它
            wardrobe.PartsModelIds = ReadPartsModelIds(status);

            // 逐槽读取：优先用游戏的 GetPartsItemId / GetPartsItemRank
            var bySlot = new Dictionary<int, WardrobeSlotInfo>();
            foreach (var slot in ReadSlots)
            {
                var info = ReadSlot(status, wardrobe.PartsModelIds, slot);
                bySlot[slot] = info;
            }

            // 护符与饰品：按槽位判定（日志实测：890 段在槽 11，896/897 段在槽 12）
            // 不再用 HasStats 猜，避免同一件物品同时被当成护符和饰品
            var accA = bySlot[SlotAcces0];
            var accB = bySlot[SlotAcces1];
            if (accB.ItemId > 0)
            {
                // 槽 12 是护符槽
                wardrobe.Charm = accB;
                wardrobe.Look = accA.ItemId > 0 ? accA : null;
            }
            else if (accA.ItemId > 0)
            {
                // 槽 11 默认是饰品/外观槽；若物品本身是护符段则仍归护符
                if (IsCharmItem(accA.ItemId))
                {
                    wardrobe.Charm = accA;
                }
                else
                {
                    wardrobe.Look = accA;
                }
            }

            wardrobe.Body = bySlot[SlotBody];
            wardrobe.Leg = bySlot[SlotLeg];
            wardrobe.Shoes = bySlot[SlotShoes];

            // 总属性探针：用于判断 Atk 是否已含装备加成
            wardrobe.StatusAtk = ToInt(GameReflect.Read(status, "Atk", "atk"));
            wardrobe.StatusDef = ToInt(GameReflect.Read(status, "Def", "def"));
            wardrobe.StatusMag = ToInt(GameReflect.Read(status, "Mag", "mag"));

            return wardrobe;
        }

        // 判定物品是否属于护符段（日志实测 896/897 为护符；893/895/898 同类预留）
        static bool IsCharmItem(int itemId)
        {
            var prefix = itemId / 1000;
            return prefix == 893 || prefix == 895 || prefix == 896 || prefix == 897 || prefix == 898;
        }

        // 读单个槽位
        static WardrobeSlotInfo ReadSlot(object status, int[] modelIds, int slot)
        {
            var info = new WardrobeSlotInfo { Slot = slot, SlotName = SlotLabel(slot) };

            // 1) 游戏接口：GetPartsItemId / GetPartsItemRank
            info.ItemId = CallSlotMethod(status, "GetPartsItemId", slot);
            info.Rank = CallSlotMethod(status, "GetPartsItemRank", slot);

            // 2) 接口读不到时用模型 id 兜底：itemId = partsModelId + 800000
            if (info.ItemId <= 0 && modelIds != null && slot >= 0 && slot < modelIds.Length && modelIds[slot] > 0)
            {
                info.ItemId = modelIds[slot] + 800000;
            }

            if (info.ItemId <= 0)
            {
                return info;
            }

            FillItemInfo(info);
            return info;
        }

        // 填物品参数
        static void FillItemInfo(WardrobeSlotInfo info)
        {
            var param = ReadItemParamElement(info.ItemId);
            if (param == null)
            {
                info.ItemName = "未知物品(" + info.ItemId + ")";
                return;
            }

            info.ItemName = InvokeString(param, "GetName", info.ItemId);
            if (string.IsNullOrEmpty(info.ItemName))
            {
                info.ItemName = "物品" + info.ItemId;
            }

            info.ItemType = ToInt(GameReflect.Read(param, "Type", "type"));
            info.Atk = ToInt(GameReflect.Read(param, "Atk", "atk"));
            info.Mag = ToInt(GameReflect.Read(param, "Mag", "mag"));
            info.Def = ToInt(GameReflect.Read(param, "Def", "def"));
            info.Life = ToInt(GameReflect.Read(param, "Life", "life"));
            info.MaxNum = ToInt(GameReflect.Read(param, "MaxNum", "maxNum"));
            info.RequestHat = ToInt(GameReflect.Read(param, "innerRequestHatType", "InnerRequestHatType", "requestHatType"));

            // 889/893/895 这类护符走 TypeParam 通道，不参与 HasStats 的 Atk/Def 判断
            var typeParam = 0;
            for (var i = 1; i <= 4; i++)
            {
                typeParam += Math.Abs(ToInt(GameReflect.Read(param, "TypeParam" + i, "typeParam" + i)));
            }

            var effType = ToInt(GameReflect.Read(param, "EquipAddEffType", "equipAddEffType"));
            var effParam = ToInt(GameReflect.Read(param, "EquipAddEffParam", "equipAddEffParam"));

            // 有属性 = 基础属性/成长/效果/护符 TypeParam 任一非 0
            info.HasStats = info.Atk != 0 || info.Mag != 0 || info.Def != 0 || info.Life != 0
                || effType != 0 || effParam != 0 || typeParam != 0;

            info.IsLookAcces = ToBool(GameReflect.Read(param, "IsLookAcces", "isLookAcces"))
                || (info.ItemId / 1000) == 890;

            info.EffectText = InvokeString(param, "GetEquipAddEffString", -1);

            // 连体占用：itemId - 800000 查 PartsModelParam
            info.Combination = ReadCombination(info.ItemId);
        }

        // 读 PartsModelParamData.CombinationType
        static int ReadCombination(int itemId)
        {
            var modelId = itemId - 800000;
            if (modelId <= 0)
            {
                return 0;
            }

            try
            {
                var type = GameReflect.FindType("Game.PartsModelParam");
                var get = type == null ? null : type.GetMethod("Get", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(int) }, null);
                var data = get == null ? null : get.Invoke(null, new object[] { modelId });
                return data == null ? 0 : ToInt(GameReflect.Read(data, "CombinationType", "combinationType"));
            }
            catch
            {
                return 0;
            }
        }

        // 调用带 PartsSlotTypes 参数的实例方法
        static int CallSlotMethod(object status, string methodName, int slot)
        {
            try
            {
                foreach (var method in status.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (method.Name != methodName || method.GetParameters().Length != 1)
                    {
                        continue;
                    }

                    var parameterType = method.GetParameters()[0].ParameterType;
                    var argument = parameterType.IsEnum ? Enum.ToObject(parameterType, slot) : (object)slot;
                    return ToInt(method.Invoke(status, new[] { argument }));
                }
            }
            catch
            {
                // 反射失败时返回 0，由模型 id 兜底
            }

            return 0;
        }

        // 读 27 槽模型 id 数组
        static int[] ReadPartsModelIds(object status)
        {
            try
            {
                foreach (var method in status.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (method.Name != "CopyPartsModelIdArray" || method.GetParameters().Length != 0)
                    {
                        continue;
                    }

                    var raw = method.Invoke(status, null);
                    if (raw == null)
                    {
                        return null;
                    }

                    // Il2CppStructArray<int> 兼容 IEnumerable
                    var list = new List<int>();
                    if (raw is System.Collections.IEnumerable enumerable)
                    {
                        foreach (var item in enumerable)
                        {
                            list.Add(ToInt(item));
                        }
                    }

                    return list.ToArray();
                }
            }
            catch
            {
                // 忽略，探针里会显示为空
            }

            return null;
        }

        // 缓存 ItemParam 元素，避免每个槽都线性扫表
        static readonly Dictionary<int, object> ItemParamCache = new Dictionary<int, object>();

        // 按 itemId 取 ItemParamData：先用游戏接口，再按数组索引，最后线性找 Id
        static object ReadItemParamElement(int itemId)
        {
            if (itemId <= 0)
            {
                return null;
            }

            object cached;
            if (ItemParamCache.TryGetValue(itemId, out cached))
            {
                return cached;
            }

            var manager = GameReflect.FindType("Game.GameManager");
            var itemParam = manager == null ? null : GameReflect.ReadStatic(manager, "ItemParam", "itemParam");
            if (itemParam == null)
            {
                return null;
            }

            object found = null;
            if (GameReflect.TryInvoke(itemParam, "GetParam", new[] { "GetParam", "Get", "GetData" },
                new[] { new object[] { itemId } }, out var direct, out _) && direct != null)
            {
                found = direct;
            }

            var table = found == null
                ? GameReflect.Read(itemParam, "Param", "param", "Params", "paramArray", "ItemParamArray", "Data", "data")
                : null;

            if (found == null && table != null)
            {
                var list = new List<object>();
                foreach (var item in GameReflect.Enumerate(table))
                {
                    list.Add(item);
                    if (list.Count > 4000)
                    {
                        break;
                    }
                }

                if (itemId >= 0 && itemId < list.Count && list[itemId] != null)
                {
                    found = list[itemId];
                }
                else
                {
                    foreach (var item in list)
                    {
                        if (item != null && ToInt(GameReflect.Read(item, "Id", "id", "ItemId", "itemId")) == itemId)
                        {
                            found = item;
                            break;
                        }
                    }
                }
            }

            ItemParamCache[itemId] = found;
            return found;
        }

        // 清空静态缓存（换场景后重建）
        public static void InvalidateCache()
        {
            ItemParamCache.Clear();
        }

        // 调用返回字符串的无参/单参方法
        static string InvokeString(object target, string name, int argument)
        {
            try
            {
                foreach (var method in target.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (method.Name != name)
                    {
                        continue;
                    }

                    var parameters = method.GetParameters();
                    if (parameters.Length == 0)
                    {
                        return method.Invoke(target, null) as string;
                    }

                    if (parameters.Length == 1 && parameters[0].ParameterType == typeof(int))
                    {
                        return method.Invoke(target, new object[] { argument }) as string;
                    }
                }
            }
            catch
            {
                // 文本读不到不影响主流程
            }

            return null;
        }

        // 汇总统计：已穿有属性槽数 / 总槽数 / 外观饰品数
        public static string BuildSummary(List<VillagerWardrobe> all, out int filled, out int total, out int lookCount)
        {
            filled = 0;
            lookCount = 0;
            total = all == null ? 0 : all.Count * 4;

            if (all != null)
            {
                foreach (var wardrobe in all)
                {
                    foreach (var slot in new[] { wardrobe.Body, wardrobe.Leg, wardrobe.Shoes, wardrobe.Charm })
                    {
                        if (slot != null && slot.ItemId > 0 && slot.HasStats)
                        {
                            filled++;
                        }
                    }

                    if (wardrobe.Look != null && wardrobe.Look.ItemId > 0)
                    {
                        lookCount++;
                    }
                }
            }

            return "村民 " + (all == null ? 0 : all.Count) + " 人 | 已穿有属性装备 " + filled + "/" + total
                + " | 外观饰品 " + lookCount + " 件（只读）";
        }

        // F6 探针：输出 4 项待实测数据
        public static void RunProbe(List<VillagerWardrobe> all)
        {
            if (all == null || all.Count == 0)
            {
                Plugin.Logger?.LogWarning("[wardrobe] 没有可输出的装备数据");
                return;
            }

            var modelSum = new Dictionary<int, int>();
            foreach (var wardrobe in all)
            {
                var sb = new StringBuilder();
                sb.Append("[wardrobe] ").Append(wardrobe.Villager.Name).Append(" | 27槽=");
                if (wardrobe.PartsModelIds == null)
                {
                    sb.Append("读不到");
                }
                else
                {
                    for (var i = 0; i < wardrobe.PartsModelIds.Length; i++)
                    {
                        if (wardrobe.PartsModelIds[i] == 0)
                        {
                            continue;
                        }

                        sb.Append(i).Append(':').Append(wardrobe.PartsModelIds[i]).Append(' ');
                    }
                }

                Plugin.Logger?.LogInfo(sb.ToString());
                Plugin.Logger?.LogInfo("[wardrobe] " + wardrobe.Villager.Name
                    + " | 上衣=" + DescribeSlot(wardrobe.Body)
                    + " | 裤子=" + DescribeSlot(wardrobe.Leg)
                    + " | 鞋=" + DescribeSlot(wardrobe.Shoes)
                    + " | 护符=" + DescribeSlot(wardrobe.Charm)
                    + " | 饰品=" + DescribeSlot(wardrobe.Look)
                    + " | 状态Atk/Def/Mag=" + wardrobe.StatusAtk + "/" + wardrobe.StatusDef + "/" + wardrobe.StatusMag);

                // 待实测 2：连体上衣是否清空裤子槽
                if (wardrobe.Body != null && wardrobe.Body.IsCombined)
                {
                    Plugin.Logger?.LogInfo("[wardrobe] 连体检查：" + wardrobe.Villager.Name
                        + " 上衣=" + wardrobe.Body.ItemName + " Combination=" + wardrobe.Body.Combination
                        + " → 裤子槽 itemId=" + (wardrobe.Leg == null ? 0 : wardrobe.Leg.ItemId));
                }

                // 待实测 3：运行时 MaxNum
                foreach (var slot in new[] { wardrobe.Body, wardrobe.Leg, wardrobe.Shoes, wardrobe.Charm })
                {
                    if (slot != null && slot.ItemId > 0)
                    {
                        Plugin.Logger?.LogInfo("[wardrobe] MaxNum 检查：" + wardrobe.Villager.Name + " " + slot.SlotName
                            + " " + slot.ItemName + " MaxNum=" + slot.MaxNum + " RequestHat=" + slot.RequestHat
                            + " HasStats=" + slot.HasStats + " 效果=" + (slot.EffectText ?? "无"));
                    }
                }

                // 待实测 4：装备属性之和与状态总属性对比
                var sumAtk = 0;
                foreach (var slot in new[] { wardrobe.Body, wardrobe.Leg, wardrobe.Shoes, wardrobe.Charm })
                {
                    if (slot != null && slot.ItemId > 0)
                    {
                        sumAtk += slot.Atk;
                    }
                }

                Plugin.Logger?.LogInfo("[wardrobe] 属性对比：" + wardrobe.Villager.Name
                    + " 装备Atk合计=" + sumAtk + " 状态Atk=" + wardrobe.StatusAtk);

                // 待实测 1：统计 890/893/895 落在哪个槽
                foreach (var slot in new[] { wardrobe.Body, wardrobe.Leg, wardrobe.Shoes, wardrobe.Charm, wardrobe.Look })
                {
                    if (slot == null || slot.ItemId <= 0)
                    {
                        continue;
                    }

                    var prefix = slot.ItemId / 1000;
                    if (prefix == 890 || prefix == 893 || prefix == 895 || prefix == 896 || prefix == 897 || prefix == 898)
                    {
                        Plugin.Logger?.LogInfo("[wardrobe] 饰品/护符落点：" + wardrobe.Villager.Name + " " + slot.ItemName
                            + " itemId=" + slot.ItemId + " → " + slot.SlotName + "(index=" + slot.Slot + ")");
                    }
                }
            }

            // 待实测 1 补充：护符/饰品全字段 dump，定位 896/897 的效果到底存在哪个字段
            var dumpedItems = new HashSet<int>();
            foreach (var wardrobe in all)
            {
                foreach (var slot in new[] { wardrobe.Charm, wardrobe.Look })
                {
                    if (slot == null || slot.ItemId < 890000 || !dumpedItems.Add(slot.ItemId))
                    {
                        continue;
                    }

                    DumpItemFields(slot);
                }
            }

            // 对照组：正常衣服也 dump 3 件，用来确认参数表查找本身是否正确
            var armorDumped = 0;
            foreach (var wardrobe in all)
            {
                foreach (var slot in new[] { wardrobe.Body, wardrobe.Leg, wardrobe.Shoes })
                {
                    if (armorDumped >= 3 || slot == null || slot.ItemId <= 0 || !dumpedItems.Add(slot.ItemId))
                    {
                        continue;
                    }

                    DumpItemFields(slot);
                    armorDumped++;
                }
            }

            // 待实测 1 汇总：每个槽位出现过哪些 itemId 前缀
            foreach (var wardrobe in all)
            {
                foreach (var slot in new[] { wardrobe.Body, wardrobe.Leg, wardrobe.Shoes, wardrobe.Charm, wardrobe.Look })
                {
                    if (slot == null || slot.ItemId <= 0)
                    {
                        continue;
                    }

                    var key = slot.Slot * 1000000 + slot.ItemId / 1000;
                    modelSum[key] = modelSum.ContainsKey(key) ? modelSum[key] + 1 : 1;
                }
            }

            foreach (var pair in modelSum)
            {
                var slot = pair.Key / 1000000;
                var prefix = pair.Key % 1000000;
                Plugin.Logger?.LogInfo("[wardrobe] 槽位分布：槽" + slot + "(" + SlotLabel(slot) + ") 前缀" + prefix + "xxx ×" + pair.Value);
            }
        }

        // dump 单件物品的全部非零字段，用于定位效果字段
        static void DumpItemFields(WardrobeSlotInfo slot)
        {
            var param = ReadItemParamElement(slot.ItemId);
            if (param == null)
            {
                Plugin.Logger?.LogInfo("[wardrobe] 物品字段 " + slot.ItemName + "(" + slot.ItemId + ") : 参数表未命中");
                return;
            }

            var fields = new StringBuilder();
            foreach (var field in param.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                string text;
                try
                {
                    text = Convert.ToString(field.GetValue(param));
                }
                catch
                {
                    continue;
                }

                if (string.IsNullOrEmpty(text) || text == "0" || text == "False")
                {
                    continue;
                }

                fields.Append(field.Name).Append('=').Append(text).Append(' ');
            }

            Plugin.Logger?.LogInfo("[wardrobe] 物品字段 " + slot.ItemName + "(" + slot.ItemId + ") : " + fields);
        }

        // 槽位描述
        static string DescribeSlot(WardrobeSlotInfo slot)
        {
            if (slot == null || slot.ItemId <= 0)
            {
                return "空";
            }

            var stats = slot.HasStats ? "有属性" : "无属性";
            return slot.ItemName + "(" + slot.ItemId + ")" + "[" + stats + "]";
        }

        // 布尔兼容读取
        static bool ToBool(object value)
        {
            if (value == null)
            {
                return false;
            }

            try
            {
                return Convert.ToBoolean(value);
            }
            catch
            {
                return false;
            }
        }

        // int 兼容转换
        static int ToInt(object value)
        {
            if (value == null)
            {
                return 0;
            }

            try
            {
                return Convert.ToInt32(value);
            }
            catch
            {
                return 0;
            }
        }
    }
}
