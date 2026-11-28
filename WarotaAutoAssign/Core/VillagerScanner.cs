using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Il2CppInterop.Runtime;

namespace WarotaAutoAssign.Core
{
    // 一个村民的只读快照 + 建议结果
    internal sealed class VillagerSnapshot
    {
        // 村民实例（游戏对象，只在游戏线程使用）
        public object Instance;

        // 显示用名字
        public string Name;

        // 当前工作键（枚举名或字段值）
        public string CurrentWorkKey;
        // 当前岗位地址（用于按“岗位实例”统计占用）
        public string CurrentWorkLayer;
        public int CurrentWorkAddr;
        // 按实例分配后建议的具体岗位（如“瞭望塔#2”）
        public string SuggestedWorkDisplay;

        // 村民自己的帽子偏好（非空时优先于岗位绑定帽）
        public string HatPreference;

        // 村民视角的战斗向帽子推荐（多顶，按分数降序）
        public List<HatRecommendation> HatRecommendations;

        // 当前帽子键
        public string CurrentHatKey;

        // 同分排序用的稳定唯一标识（CharaId / UniqueId），不使用显示名
        public string StableId;

        // 当前帽子的具体名称（物品表本地化名）
        public string CurrentHatName;

        // 命中的特性键集合
        public HashSet<string> Attributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 六维结果（P0 只存内存，不参与推荐）
        public DimensionResult Dimensions;

        // 状态里的 Atk / Def / Mag 原值（Combat 数值通道用）
        public int Atk;
        public int Def;
        public int Mag;

        // 自动计算出的建议
        public AssignRule Suggested;

        // 玩家在下拉里手动选择的规则（非空时优先生效）
        public AssignRule Override;

        // 是否勾选（默认由安全性决定）
        public bool Selected;

        // 安全性问题（非空即默认不勾选）
        public List<string> Warnings = new List<string>();

        // 最终生效的规则
        public AssignRule Effective { get { return Override ?? Suggested; } }

        // 是否有阻塞性问题
        public bool Blocked { get { return Warnings.Count > 0; } }
    }

    // 帽子库存信息
    internal sealed class HatInventory
    {
        // 是否成功读到库存
        public bool Known;

        // 已拥有的帽子键 / itemId 字符串
        public HashSet<string> Keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 帽型/物品 id -> 拥有数量（背包 + 已佩戴）
        public Dictionary<string, int> Counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    }

    // 村民当前帽子状态（回读校验用）
    internal sealed class HatState
    {
        // 帽型枚举名（Clear/None 表示没戴）
        public string TypeName;

        // 当前装备帽子的首个 itemId，0 表示没读到
        public int ItemId;

        // 装备数组的完整文本，便于比对变化
        public string ItemIds;

        // 是否确实戴着帽子
        public bool HasHat;

        // 是否读到了状态对象
        public bool Known;
    }

    // 岗位实例：这张地图上真实存在的一个工作点（建筑）
    internal sealed class WorkplaceSlot
    {
        // 楼层:地址，用于和村民的 WorkPlaceAddress 对应
        public string Key;

        // 建筑原始名称
        public string Name;

        // 带编号的展示名（伐木小屋#1）
        public string Display;

        // 匹配到的规则 id，未匹配时为 null
        public string RuleId;

        // 建筑实例地址
        public int BaseIdx;

        // 游戏对象本身，派工时直接作为参数传回游戏
        public object ObjectData;

        // 单实例容量，未知时按 1 处理
        public int Capacity = 1;

        // 容量字段没读到，按 1 假设
        public bool CapacityAssumed;

        // 游戏存档里的当前工人数（Data.WorkerNum），-1 表示没读到
        public int GameWorkerNum = -1;

        // 是否带工作点说明（说明非空通常代表真实岗位）
        public bool HasComment;

        // 同名建筑合并用的世界坐标
        public bool HasPos;
        public float PosX;
        public float PosY;
        public float PosZ;

        // 只靠容量命中、无规则、无说明的生活设施（商店/装饰）
        public bool WeakFacility;

        // 合并进本条的代表对象所属的其他部件 key（楼层:地址）
        // 村民可能挂在被合并的部件上，占用匹配时必须把这些 key 也算进来
        public List<string> MergedKeys = new List<string>();
    }

    // 村民扫描器：只读，不修改任何游戏状态
    internal static class VillagerScanner
    {
        // 缓存找到的村民类型
        static Type _villagerType;

        // 缓存 Il2CppObjectBase.TryCast<T>() 方法
        static MethodInfo _tryCast;

        // 缓存找到的村民工作组件类型
        static Type _villagerWorkType;

        // 缓存帽子库存
        static HatInventory _inventory;

        // 村民类型解析
        public static Type VillagerType
        {
            get
            {
                if (_villagerType == null)
                {
                    _villagerType = GameReflect.FindType("Game.CharaVillager", "CharaVillager");
                }

                return _villagerType;
            }
        }

        // 村民工作组件类型解析（有些字段挂在这个组件上）
        public static Type VillagerWorkType
        {
            get
            {
                if (_villagerWorkType == null)
                {
                    _villagerWorkType = GameReflect.FindType("Game.CharaVillagerWork", "CharaVillagerWork");
                }

                return _villagerWorkType;
            }
        }

        // 扫描所有村民并生成快照
        public static List<VillagerSnapshot> Scan(RuleConfig config)
        {
            var list = new List<VillagerSnapshot>();
            var villagerType = VillagerType;

            // 类型解析失败：返回空列表，由面板显示诊断提示
            if (villagerType == null)
            {
                return list;
            }

            // 村民都在 Game.Chara 的静态列表里，不是场景 MonoBehaviour，也不是 ECS 实体
            var objects = FindVillagers();

            var index = 0;
            var skipped = 0;
            foreach (var obj in objects)
            {
                index++;

                try
                {
                    list.Add(BuildSnapshot(obj, index));
                }
                catch (Exception ex)
                {
                    // 读不到数据的村民才允许缺席，并明确记录原因
                    skipped++;
                    Plugin.Logger?.LogWarning("[scan] 跳过无法读取的村民 #" + index + "：" + ex.GetType().Name + " " + ex.Message);
                }
            }

            Plugin.Logger?.LogInfo("[scan] 村民读取：成功 " + list.Count + " 人，跳过 " + skipped + " 人（读取异常）");

            // 读取一次帽子库存
            var inventory = GetInventory();

            // 读取场景里实际存在的建筑名称，供规则过滤使用
            RuleEngine.UpdateAvailability(ReadExistingObjectNames());

            // 先算建议，再做安全性校验（校验依赖建议结果）
            RuleEngine.Decide(list, config);

            // 统一做冲突与合法性检查
            Validate(list, config, inventory);

            // 把配置文件里的村民帽偏好写进快照，供仲裁器使用
            foreach (var snap in list)
            {
                snap.HatPreference = config == null || config.HatPreferences == null
                    ? null
                    : (config.HatPreferences.TryGetValue(snap.Name, out var preference) ? preference : null);

                // 战斗向帽子推荐（只展示，不参与岗位帽仲裁）
                snap.HatRecommendations = HatPreferenceEngine.Recommend(snap, config);
            }

            // 按名字排序，避免每次刷新顺序跳动
            return list.OrderBy(v => v.Name, StringComparer.Ordinal).ToList();
        }

        // 从 Game.Chara.CharaList 取全部角色，再筛出村民
        static List<object> FindVillagers()
        {
            var result = new List<object>();

            // 列表挂在 Game.Chara 上，不是 CharaVillager 上
            var charaType = GameReflect.FindType("Game.Chara", "Chara");
            if (charaType == null)
            {
                return result;
            }

            var raw = GameReflect.ReadStatic(charaType, "CharaList", "ActiveCharaList");
            if (raw == null)
            {
                Plugin.Logger?.LogWarning("[scan] 未读到 Game.Chara.CharaList，可能还没进入存档");
                return result;
            }

            // 游戏可能在遍历期间增删角色，先固化一份快照再过滤
            var all = new List<object>();
            foreach (var item in GameReflect.Enumerate(raw))
            {
                if (item != null)
                {
                    all.Add(item);
                }
            }

            foreach (var obj in all)
            {
                if (IsVillager(obj))
                {
                    // 列表元素的包装类型通常按声明类型 Chara 创建，转成 CharaVillager 才能读到 workType
                    result.Add(TryCastVillager(obj));
                }
            }

            Plugin.Logger?.LogInfo("[scan] CharaList 共 " + all.Count + " 个角色，其中村民 " + result.Count + " 个"
                + (all.Count > result.Count ? "（非村民或无法转换 " + (all.Count - result.Count) + " 个）" : ""));
            return result;
        }

        // 判断一个 Chara 是否为村民
        static bool IsVillager(object obj)
        {
            // 包装类型正好是 CharaVillager 时最直接
            var villagerType = VillagerType;
            if (villagerType != null && villagerType.IsInstanceOfType(obj))
            {
                return true;
            }

            // 包装对象可能按声明类型 Chara 创建，这时改看数据：Status.Category == Villager
            var status = ReadStatus(obj);
            var categoryText = status == null ? null : GameReflect.Describe(GameReflect.Read(status, "Category", "category"));
            if (!string.IsNullOrEmpty(categoryText) && categoryText != "None")
            {
                return categoryText == "Villager";
            }

            // 兜底：workType 是 CharaVillager 的特有成员
            return GameReflect.Read(obj, "workType", "WorkType") != null;
        }

        // 读取角色状态对象：Chara.data.Status
        static object ReadStatus(object chara)
        {
            var data = GameReflect.Read(chara, "data", "Data");
            return data == null ? null : GameReflect.Read(data, "Status", "status");
        }

        // 对外暴露状态对象，供换帽后校验 HatType 是否真的变了
        public static object ReadStatusOf(object villager)
        {
            return ReadStatus(villager);
        }

        // 读取角色当前工作类型（CharaVillager.workType），-1 表示读不到
        // 只写岗位地址、workType 仍为 None(0) 时，游戏不认为该村民在岗
        public static int ReadWorkType(object chara)
        {
            if (chara == null)
            {
                return -1;
            }

            // workType 属于 CharaVillager 本体，不在 CharaStatus 上
            var direct = GameReflect.Read(chara, "workType", "WorkType");
            if (direct != null)
            {
                return ToInt(direct, -1);
            }

            var status = ReadStatus(chara);
            return status == null ? -1 : ToInt(GameReflect.Read(status, "workType", "WorkType"), -1);
        }

        // 对外暴露状态对象，供派工后补写 workType 时定位成员
        public static object ReadStatusPublic(object chara)
        {
            return chara == null ? null : ReadStatus(chara);
        }

        // 对外暴露特性集合，供写回后的未知副作用比对
        public static HashSet<string> ReadAttributeSet(object villager)
        {
            return ReadAttributes(villager, ReadStatus(villager));
        }

        // 把基类包装对象转成 CharaVillager 包装（否则 workType 这类派生类成员读不到）
        static object TryCastVillager(object obj)
        {
            var villagerType = VillagerType;
            if (villagerType == null || villagerType.IsInstanceOfType(obj))
            {
                return obj;
            }

            if (_tryCast == null)
            {
                _tryCast = FindTryCastMethod(obj.GetType());
            }

            if (_tryCast == null)
            {
                return obj;
            }

            try
            {
                var cast = _tryCast.MakeGenericMethod(villagerType).Invoke(obj, null);
                return cast ?? obj;
            }
            catch
            {
                // 原生类不是村民时 TryCast 会抛错，退回原对象
                return obj;
            }
        }

        // 在类型链上找 Il2CppObjectBase.TryCast<T>()
        static MethodInfo FindTryCastMethod(Type type)
        {
            for (var current = type; current != null; current = current.BaseType)
            {
                foreach (var method in current.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (method.Name == "TryCast" && method.IsGenericMethodDefinition && method.GetParameters().Length == 0)
                    {
                        return method;
                    }
                }
            }

            return null;
        }

        // 读取显示名：优先调用游戏自己的 GetName()
        public static string ReadName(object chara)
        {
            try
            {
                for (var type = chara.GetType(); type != null; type = type.BaseType)
                {
                    var method = type.GetMethod("GetName", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
                    if (method == null)
                    {
                        continue;
                    }

                    var text = method.Invoke(chara, null) as string;
                    if (!string.IsNullOrEmpty(text))
                    {
                        return text;
                    }
                }
            }
            catch
            {
                // GetName 失败时退回字段读取
            }

            return GameReflect.Describe(GameReflect.Read(chara, "charaName", "CharaName", "name", "Name", "nameString", "charaNameString", "fullName", "dispName"));
        }

        // 构建单个村民快照
        static VillagerSnapshot BuildSnapshot(object villager, int index)
        {
            var snap = new VillagerSnapshot();
            snap.Instance = villager;

            // 名字：优先用游戏自己的 GetName()
            var nameText = ReadName(villager);
            snap.Name = string.IsNullOrEmpty(nameText) ? "村民#" + index : nameText;

            // 状态对象：特性与帽子都在 Chara.data.Status 上
            var status = ReadStatus(villager);

            // 特性集合
            snap.Attributes = ReadAttributes(villager, status);

            // 战斗数值：读不到就保持 0，Combat 数值通道默认关闭，不会影响现状
            snap.Atk = ToInt(GameReflect.Read(status, "Atk", "atk"), 0);
            snap.Def = ToInt(GameReflect.Read(status, "Def", "def"), 0);
            snap.Mag = ToInt(GameReflect.Read(status, "Mag", "mag"), 0);

            // 当前工作：优先 workType，其次 workType2，最后 workTypeOld
            var workRaw = GameReflect.Read(villager, "workType", "WorkType");
            var workRaw2 = GameReflect.Read(villager, "workType2", "WorkType2");
            var workRawOld = GameReflect.Read(villager, "workTypeOld", "WorkTypeOld");

            var workKey = DescribeKey(workRaw);
            if (string.IsNullOrEmpty(workKey) || workKey == "None")
            {
                var key2 = DescribeKey(workRaw2);
                if (!string.IsNullOrEmpty(key2) && key2 != "None")
                {
                    workKey = key2;
                }
            }

            if (string.IsNullOrEmpty(workKey) || workKey == "None")
            {
                var keyOld = DescribeKey(workRawOld);
                if (!string.IsNullOrEmpty(keyOld) && keyOld != "None")
                {
                    workKey = keyOld;
                }
            }

            // workType 只是动作状态；指定工作地点时具体岗位挂在 Status.WorkPlaceAddressIdx 上
            var workplaceNumber = status == null ? 0 : ToInt(GameReflect.Read(status, "WorkPlaceAddressIdx", "workPlaceAddressIdx"), 0);
            var workplaceLayer = status == null ? null : DescribeKey(GameReflect.Read(status, "WorkPlaceAddressLayer", "workPlaceAddressLayer"));
            var workplaceName = ResolveWorkplaceName(workplaceLayer, workplaceNumber);

            if (string.IsNullOrEmpty(workKey) || workKey == "None")
            {
                workKey = workplaceName ?? (workplaceNumber > 0 ? "指定工作地点" : "None");
            }
            else if (workKey == "DesignatedWorkplace")
            {
                workKey = workplaceName ?? "指定工作地点";
            }

            snap.CurrentWorkKey = workKey;

            // 记录地址，供“岗位实例”占用统计使用
            snap.CurrentWorkLayer = workplaceLayer;
            snap.CurrentWorkAddr = workplaceNumber;

            // 当前帽子：Status.HatType
            var hatRaw = status == null ? null : GameReflect.Read(status, "HatType", "hatType");
            if (hatRaw == null)
            {
                hatRaw = GameReflect.ReadNested(
                    villager,
                    new[] { "charaHat", "hat", "CharaHat", "hatData" },
                    "hatType", "HatType", "currentHatType", "CurrentHatType", "equipHatId", "EquipHatItemId", "hatId", "HatId", "currentHatIdx", "CurrentHatIdx", "hatIdx");
            }

            snap.CurrentHatKey = DescribeKey(hatRaw);

            // 当前戴着的具体帽子名称：只有确实戴了帽子（HatType 非空）时才解析
            var hasHat = !string.IsNullOrEmpty(snap.CurrentHatKey) && !string.Equals(snap.CurrentHatKey, "None", StringComparison.OrdinalIgnoreCase);
            snap.CurrentHatName = hasHat ? ResolveEquippedHatName(status) : null;

            // 稳定 ID：同分排序的最后决胜项，避免依赖显示名
            snap.StableId = ReadStableId(villager, snap);

            return snap;
        }

        // 读取村民的稳定唯一标识：优先 CharaId，其次 UniqueId
        static string ReadStableId(object villager, VillagerSnapshot snap)
        {
            foreach (var name in new[] { "CharaId", "charaId", "UniqueId", "uniqueId" })
            {
                var raw = GameReflect.Read(villager, name);
                if (raw == null)
                {
                    continue;
                }

                var text = raw.ToString();
                if (!string.IsNullOrEmpty(text) && text != "0")
                {
                    return text;
                }
            }

            // 读不到唯一编号时退回确定性属性组合（不含名字），并明确告警
            var attributes = snap.Attributes == null
                ? string.Empty
                : string.Join(",", snap.Attributes.OrderBy(key => key, StringComparer.Ordinal));
            var fallback = "attr:" + attributes + "@" + (snap.CurrentWorkLayer ?? "-") + ":" + snap.CurrentWorkAddr;
            Plugin.Logger?.LogWarning("[sort] 村民无法读取 CharaId/UniqueId，稳定排序退回属性组合：" + fallback);
            return fallback;
        }

        // 读取当前戴着的帽子的本地化名称
        static string ResolveEquippedHatName(object status)
        {
            var ids = GameReflect.Read(status, "equipHatItemIdArray", "EquipHatItemIdArray");

            foreach (var rawId in GameReflect.Enumerate(ids))
            {
                var id = ToInt(rawId, 0);
                if (id <= 0)
                {
                    continue;
                }

                var name = GetItemName(id);
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                // 排除 NPC 专属装备（如“索净专用帽子”），这类不是玩家可分配的帽子
                if (name.IndexOf("专用", StringComparison.Ordinal) >= 0 || name.IndexOf("専用", StringComparison.Ordinal) >= 0)
                {
                    continue;
                }

                return name;
            }

            return null;
        }

        // 读取特性集合
        static HashSet<string> ReadAttributes(object villager, object status)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 特性在 Status.Attributes 上（枚举数组），优先从这里读
            var raw = status == null ? null : GameReflect.Read(status, "Attributes", "attributes");

            // 兼容旧路径：特性也可能直接挂在村民上
            if (raw == null)
            {
                raw = GameReflect.Read(villager,
                    "attributes", "attributeList", "attributeArray", "charaAttributes", "Attributes", "attributeFlags", "attributeData", "attribute");
            }

            if (raw == null)
            {
                var attributeComponent = GameReflect.Read(villager, "charaAttribute", "attribute", "charaAttributes", "attributeData");
                if (attributeComponent != null && !(attributeComponent is string))
                {
                    raw = GameReflect.Read(attributeComponent, "attributes", "attributeList", "attributeArray", "Attributes", "attributeFlags");
                }
            }

            // 没读到就返回空集合，面板会标记“未命中特性”
            if (raw == null)
            {
                return result;
            }

            // 位标志或单个枚举值
            if (raw.GetType().IsEnum)
            {
                AddEnumValue(result, raw, raw.GetType());
                return result;
            }

            // 整型位掩码无法还原语义，直接放弃（会体现在诊断日志里）
            if (raw is int || raw is long || raw is uint)
            {
                Plugin.Logger?.LogWarning("[scan] 特性字段是整数位掩码，无法还原成 Attribute_* 键，请在诊断里确认字段名");
                return result;
            }

            // 集合：逐个元素解析
            foreach (var item in GameReflect.Enumerate(raw))
            {
                if (item == null)
                {
                    continue;
                }

                // 元素本身就是枚举或字符串
                if (item.GetType().IsEnum)
                {
                    AddEnumValue(result, item, item.GetType());
                    continue;
                }

                if (item is string text)
                {
                    var key = GameReflect.ToAttributeKey(text, null);
                    if (key != null)
                    {
                        result.Add(key);
                    }

                    continue;
                }

                // 元素是结构体/类：读它内部的类型字段
                var inner = GameReflect.Read(item, "attributeType", "AttributeType", "type", "Type", "attribute", "kind", "attrType");
                var declared = item.GetType();
                var key2 = GameReflect.ToAttributeKey(inner, declared);
                if (key2 != null)
                {
                    result.Add(key2);
                }
            }

            return result;
        }

        // 把一个枚举值（可能是 Flags）展开成特性键
        static void AddEnumValue(HashSet<string> target, object value, Type enumType)
        {
            var isFlags = enumType.GetCustomAttribute<FlagsAttribute>() != null;

            if (!isFlags)
            {
                // None 不是真实特性，不参与规则匹配
                var name = value?.ToString();
                if (string.IsNullOrEmpty(name) || name == "None")
                {
                    return;
                }

                var key = GameReflect.ToAttributeKey(value, enumType);
                if (key != null)
                {
                    target.Add(key);
                }

                return;
            }

            // Flags：逐位判断
            foreach (var flag in Enum.GetValues(enumType))
            {
                if (Convert.ToInt64(flag) == 0)
                {
                    continue;
                }

                if (((Enum)value).HasFlag((Enum)flag))
                {
                    target.Add("Attribute_" + flag);
                }
            }
        }

        // 把工作/帽子的原始值转成显示键
        static string DescribeKey(object raw)
        {
            if (raw == null)
            {
                return null;
            }

            var text = GameReflect.Describe(raw);
            return string.IsNullOrEmpty(text) ? null : text;
        }

        // 安全性校验：冲突、帽子不匹配、库存缺失
        static void Validate(List<VillagerSnapshot> list, RuleConfig config, HatInventory inventory)
        {
            // 规则里出现过的合法 工作+帽子 组合
            var validPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rule in config.Rules)
            {
                if (!string.IsNullOrEmpty(rule.Work) && !string.IsNullOrEmpty(rule.Hat))
                {
                    validPairs.Add(rule.Work + "|" + rule.Hat);
                }
            }

            if (config.Fallback != null && !string.IsNullOrEmpty(config.Fallback.Work) && !string.IsNullOrEmpty(config.Fallback.Hat))
            {
                validPairs.Add(config.Fallback.Work + "|" + config.Fallback.Hat);
            }

            foreach (var snap in list)
            {
                var rule = snap.Effective;

                // 没有可用建议
                if (rule == null)
                {
                    snap.Warnings.Add("无可用建议规则");
                    continue;
                }

                // 工作与帽子组合不在规则表内
                if (!config.AllowAnyWorkHatPair)
                {
                    var pair = (rule.Work ?? "") + "|" + (rule.Hat ?? "");
                    if (!validPairs.Contains(pair))
                    {
                        snap.Warnings.Add("工作与帽子组合不在规则表内");
                    }
                }

                // 库存校验
                if (inventory != null && inventory.Known && !string.IsNullOrEmpty(rule.Hat))
                {
                    var itemId = config.HatItemIdOf(rule.Hat);
                    var hatType = RuleConfig.HatTypeOf(rule.Hat);
                    var owned = inventory.Keys.Contains(rule.Hat)
                        || (itemId.HasValue && inventory.Keys.Contains(itemId.Value.ToString()))
                        || (hatType != null && inventory.Keys.Contains(hatType));

                    // 只有能确定对应的物品/帽子类型时才阻断；资源名对不上的规则放行并保持可选
                    if (!owned && (itemId.HasValue || hatType != null))
                    {
                        snap.Warnings.Add("帽子不在库存：" + config.HatLabel(rule.Hat));
                    }
                }
                else if (config.StrictInventory)
                {
                    // 严格模式：读不到库存就默认不勾选，避免误派
                    snap.Warnings.Add("无法校验帽子库存（可在配置里关闭 strictInventory）");
                }
            }

            // 按“岗位实例”分配：同名建筑各自独立占位，不再按类型计数
            if (!AllocateWorkplaceInstances(list))
            {
                // 读不到建筑实例时退回旧的按类型计数逻辑
                var limit = Math.Max(1, config.MaxPerWork);
                foreach (var group in list.Where(v => v.Effective != null && !string.IsNullOrEmpty(v.Effective.Work)).GroupBy(v => v.Effective.Work))
                {
                    var members = group.ToList();
                    for (var i = limit; i < members.Count; i++)
                    {
                        members[i].Warnings.Add("工位冲突：" + config.WorkLabel(group.Key) + " 已超过 " + limit + " 人");
                    }
                }
            }

            // 有了警告就默认不勾选
            foreach (var snap in list)
            {
                snap.Selected = !snap.Blocked;
            }
        }

        // HatTypes 名称 -> 帽子物品 id
        static Dictionary<string, int> _hatItemIdByType;

        // 调用游戏自己的 HatTypes2ItemId 把帽型换成物品 id
        static MethodInfo _hatTypeToItemMethod;

        // itemId -> 本地化名称
        static readonly Dictionary<int, string> _itemNames = new Dictionary<int, string>();

        // (层:地址) -> 建筑名称
        static Dictionary<string, string> _workplaceNames;

        // 建立帽型 -> 帽子物品 id 映射（用游戏自己的接口，避免把肥料之类的物品误认成帽子）
        static void EnsureHatMaps()
        {
            if (_hatItemIdByType != null)
            {
                return;
            }

            _hatItemIdByType = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            var itemParam = ReadItemParam();
            if (itemParam == null)
            {
                return;
            }

            _hatTypeToItemMethod = itemParam.GetType().GetMethod("HatTypes2ItemId");
            if (_hatTypeToItemMethod == null)
            {
                return;
            }

            var enumType = _hatTypeToItemMethod.GetParameters()[0].ParameterType;

            foreach (var value in Enum.GetValues(enumType))
            {
                var name = value.ToString();
                if (name == "None" || name == "Clear")
                {
                    continue;
                }

                try
                {
                    var id = ToInt(_hatTypeToItemMethod.Invoke(itemParam, new[] { value }), 0);
                    if (id > 0)
                    {
                        _hatItemIdByType[name] = id;
                    }
                }
                catch
                {
                    // 个别帽型没有对应物品时忽略
                }
            }
        }

        // itemId -> 本地化名称
        static string GetItemName(int id)
        {
            if (_itemNames.TryGetValue(id, out var cached))
            {
                return cached;
            }

            var itemParam = ReadItemParam();
            var name = itemParam == null ? null : InvokeIntArg(itemParam, "GetName", id) as string;
            if (string.IsNullOrEmpty(name))
            {
                name = null;
            }

            _itemNames[id] = name;
            return name;
        }

        // 规则帽子键 -> 具体帽子名称（物品表本地化名），失败返回 null
        public static string ResolveHatTypeItemName(string hatKey)
        {
            var hatType = RuleConfig.HatTypeOf(hatKey);
            if (hatType == null)
            {
                return null;
            }

            EnsureHatMaps();
            return _hatItemIdByType.TryGetValue(hatType, out var id) ? GetItemName(id) : null;
        }

        // 读取当前场景对象：Game.SceneManager.CurrentField
        public static object CurrentField()
        {
            // 优先从 SceneManager.CurrentField（静态属性）取，最可靠
            var sceneManagerType = GameReflect.FindType("Game.SceneManager");
            var field = sceneManagerType == null ? null : GameReflect.ReadStatic(sceneManagerType, "CurrentField", "currentField");
            if (field != null)
            {
                return field;
            }

            var fieldType = GameReflect.FindType("Game.field.Field");
            if (fieldType == null)
            {
                return null;
            }

            // 退路：Unity 的按类型查找接口（用反射调用，避免过时警告）
            var finder = typeof(UnityEngine.Object).GetMethod("FindFirstObjectByType", new[] { typeof(Type) });
            field = finder == null ? null : finder.Invoke(null, new object[] { fieldType });

            // 场景里没有激活的 Field 时，再连未激活对象一起找
            if (field == null)
            {
                var includeInactive = typeof(UnityEngine.Object).GetMethod("FindObjectOfType", new[] { typeof(Type), typeof(bool) });
                field = includeInactive == null ? null : includeInactive.Invoke(null, new object[] { fieldType, true });
            }

            return field;
        }

        // 建立 (楼层:地址) -> 建筑名称 的映射
        static void EnsureWorkplaceMap()
        {
            if (_workplaceNames != null)
            {
                return;
            }

            _workplaceNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                var field = CurrentField();
                if (field == null)
                {
                    return;
                }

                var paramNames = ReadObjectParamNames(ReadObjectParam());
                var list = GameReflect.Read(field, "ObjectDataList", "objectDataList");

                // 先收集全部建筑，稍后给同名建筑编号（伐木小屋#1、#2）
                var entries = new List<Tuple<string, int, int, string>>();

                foreach (var data in GameReflect.Enumerate(list))
                {
                    if (data == null)
                    {
                        continue;
                    }

                    var name = ResolveObjectName(data, paramNames);
                    if (string.IsNullOrEmpty(name))
                    {
                        continue;
                    }

                    var save = GameReflect.Read(data, "Data", "data");
                    var layer = save == null ? null : DescribeKey(GameReflect.Read(save, "ObjectLayer", "objectLayer"));
                    if (string.IsNullOrEmpty(layer))
                    {
                        continue;
                    }

                    // 两个候选索引都取出来，命中哪个用哪个
                    var baseIdx = ToInt(GameReflect.Read(data, "BaseIdx", "baseIdx"), 0);
                    var model = GameReflect.Read(data, "ModelData", "modelData");
                    var modelIdx = model == null ? 0 : ToInt(GameReflect.Read(model, "Idx", "idx"), 0);

                    entries.Add(Tuple.Create(layer, baseIdx, modelIdx, name));
                }

                // 同名建筑按 BaseIdx 排序编号，只有存在多个同名时才加 #序号
                var nameGroups = entries.GroupBy(entry => entry.Item4).ToDictionary(group => group.Key, group => group.OrderBy(entry => entry.Item2).ToList());

                foreach (var entry in entries)
                {
                    var sameName = nameGroups[entry.Item4];
                    var display = entry.Item4;

                    if (sameName.Count > 1)
                    {
                        var number = sameName.IndexOf(entry) + 1;
                        display = entry.Item4 + "#" + number;
                    }

                    if (entry.Item2 > 0)
                    {
                        _workplaceNames[entry.Item1 + ":" + entry.Item2] = display;
                    }

                    if (entry.Item3 > 0 && !_workplaceNames.ContainsKey(entry.Item1 + ":" + entry.Item3))
                    {
                        _workplaceNames[entry.Item1 + ":" + entry.Item3] = display;
                    }
                }
            }
            catch
            {
                // 找不到 Field 时保持空表，面板回退显示“指定工作地点”
            }
        }

        // 按岗位实例分配建议；读不到建筑实例时返回 false，由调用方回退
        static bool AllocateWorkplaceInstances(List<VillagerSnapshot> list)
        {
            var slots = ReadWorkplaceSlots();
            if (slots.Count == 0)
            {
                return false;
            }

            var byKey = new Dictionary<string, WorkplaceSlot>();
            foreach (var slot in slots)
            {
                if (!byKey.ContainsKey(slot.Key))
                {
                    byKey[slot.Key] = slot;
                }
            }

            // 先用村民当前岗位统计每个实例的占用人数
            var occupied = new Dictionary<string, int>();
            foreach (var snap in list)
            {
                if (string.IsNullOrEmpty(snap.CurrentWorkLayer) || snap.CurrentWorkAddr <= 0)
                {
                    continue;
                }

                var key = snap.CurrentWorkLayer + ":" + snap.CurrentWorkAddr;
                if (byKey.ContainsKey(key))
                {
                    occupied.TryGetValue(key, out var count);
                    occupied[key] = count + 1;
                }
            }

            // 按规则分组，同一类建筑的多个实例按 BaseIdx 排队
            var pools = new Dictionary<string, List<WorkplaceSlot>>();
            foreach (var slot in slots)
            {
                if (string.IsNullOrEmpty(slot.RuleId))
                {
                    continue;
                }

                if (!pools.TryGetValue(slot.RuleId, out var pool))
                {
                    pool = new List<WorkplaceSlot>();
                    pools[slot.RuleId] = pool;
                }

                pool.Add(slot);
            }

            var ordered = list.Where(v => v.Effective != null).OrderByDescending(v => RuleEngine.Score(v, v.Effective)).ToList();
            foreach (var snap in ordered)
            {
                if (!pools.TryGetValue(snap.Effective.Id, out var pool))
                {
                    continue;
                }

                WorkplaceSlot free = null;
                foreach (var slot in pool)
                {
                    occupied.TryGetValue(slot.Key, out var used);
                    if (used < slot.Capacity)
                    {
                        free = slot;
                        break;
                    }
                }

                // 同类岗位全部占满时给出明确提示
                if (free == null)
                {
                    snap.Warnings.Add("岗位不足：" + snap.Effective.DisplayName + " 已满");
                    continue;
                }

                occupied.TryGetValue(free.Key, out var usedCount);
                occupied[free.Key] = usedCount + 1;
                snap.SuggestedWorkDisplay = free.Display;
            }

            return true;
        }

        // 读取场景里真实存在的工作点：只保留建筑名能匹配到规则的实例
        // 注意：不再每栋建筑调用 ObjectData.IsWorkPlaceObject()，避免大量原生调用引发崩溃
        // 纳入原因只记录一次，便于确认“营火”这类对象究竟命中了哪个字段
        static readonly HashSet<string> _workplaceReasonLogged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 归最近一次读取岗位时的场景 id，供手选持久化做键
        public static int LastFieldId;

        // occupiedKeys：村民当前岗位 key 集合，用于“被村民占用的岗位必定保留”
        public static List<WorkplaceSlot> ReadWorkplaceSlots(ISet<string> occupiedKeys = null)
        {
            var result = new List<WorkplaceSlot>();

            EnsureWorkplaceMap();

            var field = CurrentField();
            if (field == null)
            {
                return result;
            }

            LastFieldId = ToInt(GameReflect.Read(field, "FieldId", "fieldId"), 0);

            var objectParam = ReadObjectParam();
            var paramNames = ReadObjectParamNames(objectParam);

            // 参数对象按 ObjectParamIdx 排列，容量从这里读，避免碰 byref 的 ObjectData.Param
            var paramList = new List<object>();
            var paramArray = objectParam == null ? null : GameReflect.Read(objectParam, "Param", "param");
            foreach (var param in GameReflect.Enumerate(paramArray))
            {
                paramList.Add(param);
            }

            var list = GameReflect.Read(field, "ObjectDataList", "objectDataList");

            // 游戏自己维护的商店/本村对象列表，用于核对归属（只记录，不做过滤）
            var storeBases = CollectBaseIdx(GameReflect.Read(field, "storeList", "StoreList"));
            var innBases = CollectBaseIdx(GameReflect.Read(field, "innAndVillageList", "InnAndVillageList"));
            Plugin.Logger?.LogInfo("[scan] 游戏侧列表：storeList=" + storeBases.Count
                + " 个，innAndVillageList=" + innBases.Count + " 个");

            // 村庄范围判据：用 VillageCenterPos + VillageRange，并先用验证集自检
            float villageCx;
            float villageCz;
            float villageRange;
            string villageReport;
            var villageFilterEnabled = TryBuildVillageFilter(list, paramNames, out villageCx, out villageCz,
                out villageRange, out villageReport);
            Plugin.Logger?.LogInfo("[scan] 本村范围判据：" + villageReport);

            // 同一个建筑可能由多个对象部件组成，按 楼层:BaseIdx 去重
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 同名 + 同楼层 的候选分组，用于按坐标距离合并同一栋建筑
            var clusters = new Dictionary<string, List<WorkplaceSlot>>(StringComparer.OrdinalIgnoreCase);

            // 未匹配规则的工作建筑名称，用于诊断（补规则或补别名）
            var unmatchedNames = new List<string>();

            // 参数索引 -> 容量，避免重复反射
            var capacityCache = new Dictionary<int, int>();

            // 参数索引 -> 是否带工作点说明，用来兜底识别没有 WorkerMax 的岗位
            var workplaceCache = new Dictionary<int, bool>();

            foreach (var data in GameReflect.Enumerate(list))
            {
                if (data == null)
                {
                    continue;
                }

                var name = ResolveObjectName(data, paramNames);
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                var save = GameReflect.Read(data, "Data", "data");
                var layer = save == null ? null : DescribeKey(GameReflect.Read(save, "ObjectLayer", "objectLayer"));
                var baseIdx = ToInt(GameReflect.Read(data, "BaseIdx", "baseIdx"), 0);
                if (string.IsNullOrEmpty(layer) || baseIdx <= 0)
                {
                    continue;
                }

                var key = layer + ":" + baseIdx;
                if (!seenKeys.Add(key))
                {
                    continue;
                }

                var ruleId = RuleEngine.MatchRuleId(name);
                if (!string.IsNullOrEmpty(ruleId))
                {
                    // 输出“真实建筑名 → 规则”，方便核对聚落/巡逻路线这类别名是否归类正确
                    var ruleLabel = ruleId;
                    if (Plugin.Settings != null)
                    {
                        foreach (var rule in Plugin.Settings.Rules)
                        {
                            if (string.Equals(rule.Id, ruleId, StringComparison.OrdinalIgnoreCase))
                            {
                                ruleLabel = string.IsNullOrEmpty(rule.DisplayName) ? ruleId : rule.DisplayName;
                                break;
                            }
                        }
                    }

                    Plugin.Logger?.LogInfo("[scan] 岗位 " + name + " → 规则 " + ruleLabel);
                }
                var capacity = ReadCapacityFromParams(data, paramList, capacityCache);
                // 游戏存档里的当前工人数：与本地扫描对照，可发现“隐藏占用”
                var gameWorkerNum = ReadGameWorkerNum(data);
                // 同一存档结构里的 Num 一并读出来，用于判断 WorkerNum 是当前数还是上限
                var gameNum = ReadGameDataInt(data, "Num");

                // 排除名单：先记录一次命中字段，再跳过；营火这类非岗位对象不应进入列表
                var workplaceConfig = Plugin.Settings;
                var excludedBy = workplaceConfig == null ? null : workplaceConfig.MatchExcludedKeyword(name);
                if (excludedBy != null)
                {
                    Plugin.Logger?.LogInfo("[scan] 已排除：" + name + " ← 关键词 " + excludedBy);
                    LogExcludedReason(data, name, capacity, paramList);
                    continue;
                }

                // 规则命中的岗位，参数表里需要工人的岗位，或带工作点说明的岗位都列出来
                // 这样即使建筑名没进关键词表（例如教堂、巡逻所），也不会从列表里消失
                var hasComment = HasWorkplaceComment(data, paramList, workplaceCache);
                var isWorkplace = capacity > 0 || hasComment;

                // 诊断：把名字里带巡逻/警备/塔等字样的对象全部记下来，
                // 即使它没进岗位列表，也能从这里确认真实建筑名
                if (LooksLikePatrolCandidate(name))
                {
                    Plugin.Logger?.LogInfo("[scan] 候选岗位对象：" + name + " | layer=" + layer + " base=" + baseIdx
                        + " | 容量=" + capacity + " | 说明=" + (hasComment ? "有" : "无"));
                }

                if (string.IsNullOrEmpty(ruleId) && !isWorkplace)
                {
                    continue;
                }

                // 只靠容量命中、无规则、无说明，且不在“必须显示”名单里 → 生活设施，默认折叠
                var weakFacility = string.IsNullOrEmpty(ruleId)
                    && !hasComment
                    && capacity > 0
                    && (Plugin.Settings == null || !Plugin.Settings.IsAlwaysShownWorkplace(name));

                // 教堂/教会/神殿属于“必须显示”名单，但仍然是固定建筑，可以按村庄范围过滤；
                // 巡逻类虽然也在必须显示名单里，但巡逻点可能本来就在村外，不能按距离删
                var rulelessChurch = string.IsNullOrEmpty(ruleId)
                    && !hasComment
                    && IsChurchName(name);

                // 计算坐标与聚类的参数提前准备好，归属日志也要用到
                var mergeDistance = Plugin.Settings == null ? 2.5 : Plugin.Settings.WorkplaceMergeDistance;
                float posX = 0f;
                float posY = 0f;
                float posZ = 0f;
                var hasPos = TryGetPosition(save, out posX, out posY, out posZ);
                var groupKey = name + "|" + layer;
                var mergedInto = false;

                // 本村归属过滤：
                // 1) 优先读存档 Flag 的 Village 位（E9 实测：本村正例全 True、外村反例全 False）
                // 2) Flag 读不到时才退回距离判据；坐标也读不到时直接保留，避免误删
                // 3) 被村民占用的岗位一律保留
                // 有规则岗位与巡逻类不参与过滤
                var filterable = weakFacility || rulelessChurch;
                if (filterable)
                {
                    var occupied = gameWorkerNum > 0
                        || (occupiedKeys != null && occupiedKeys.Contains(key));
                    var villageFlag = ReadVillageFlag(save);

                    if (villageFlag == 1)
                    {
                        // Village 位为真：本村设施，保留
                    }
                    else if (villageFlag == 0)
                    {
                        if (occupied)
                        {
                            Plugin.Logger?.LogInfo("[scan] 保留非本村但被占用的设施：" + name + " | base=" + baseIdx
                                + " | Flag.Village=False | WorkerNum=" + (gameWorkerNum < 0 ? "未读到" : gameWorkerNum.ToString()));
                        }
                        else
                        {
                            Plugin.Logger?.LogInfo("[scan] 已排除非本村设施（Flag.Village=False）：" + name
                                + " | base=" + baseIdx
                                + " | 类别=" + (rulelessChurch ? "教堂" : "生活设施")
                                + " | 坐标=(" + posX + "," + posY + "," + posZ + ")");
                            continue;
                        }
                    }
                    else if (villageFilterEnabled && hasPos)
                    {
                        // Flag 读不到：距离兜底（坐标必须读得到才参与比较）
                        var villageDistance = Distance2D(posX, posZ, villageCx, villageCz);
                        if (villageDistance > villageRange)
                        {
                            Plugin.Logger?.LogInfo("[scan] 已排除非本村设施（距离兜底）：" + name + " | base=" + baseIdx
                                + " | 类别=" + (rulelessChurch ? "教堂" : "生活设施")
                                + " | 坐标=(" + posX + "," + posY + "," + posZ + ")"
                                + " | 距村中心=" + villageDistance.ToString("F1") + " > 范围=" + villageRange);
                            continue;
                        }
                    }
                    else
                    {
                        // Flag 与距离判据都不可用：宁可保留，避免因读数失败误删
                        Plugin.Logger?.LogInfo("[scan] 保留设施（Flag 未读到且坐标/范围不可用）：" + name
                            + " | base=" + baseIdx);
                    }
                }

                // 注意：ObjectData.IsInnAndVillage 不是“是否属于主角村庄”，
                // 本村商店/挖掘小屋/厕所实测都返回 False，不能用于归属过滤
                // 商店/挖掘小屋/厕所额外记录游戏侧归属信号，只用于定位，不参与过滤
                if (name.Contains("商店") || name.Contains("挖掘小屋") || name.Contains("厕所"))
                {
                    int villageCheck;
                    var checkReadable = TryCheckVillageObject(field, data, out villageCheck);
                    Plugin.Logger?.LogInfo("[scan] 归属候选：" + name + " | base=" + baseIdx
                        + " | 坐标=(" + posX + "," + posY + "," + posZ + ")"
                        + " | innAndVillageList=" + innBases.Contains(baseIdx)
                        + " | storeList=" + storeBases.Contains(baseIdx)
                        + " | CheckVillageObject=" + (checkReadable ? villageCheck.ToString() : "未读到"));
                }

                // 按“同名 + 同楼层 + 坐标接近”聚类：同一栋建筑的多部件只保留一条；
                // 只对生活设施/教堂这类无规则对象生效，有规则岗位（农事小屋等）是独立建筑，不能合并
                var canMerge = weakFacility || rulelessChurch;

                if (hasPos && canMerge && clusters.TryGetValue(groupKey, out var cluster))
                {
                    foreach (var existing in cluster)
                    {
                        if (!existing.HasPos || (!existing.WeakFacility && existing.RuleId != null))
                        {
                            continue;
                        }

                        var dx = existing.PosX - posX;
                        var dy = existing.PosY - posY;
                        var dz = existing.PosZ - posZ;
                        var distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);

                        if (distance > mergeDistance)
                        {
                            continue;
                        }

                        // 合并到已有实例：容量取大、说明取并集，代表对象保持不变
                        if (capacity > existing.Capacity)
                        {
                            existing.Capacity = capacity;
                            existing.CapacityAssumed = capacity <= 0;
                        }

                        existing.HasComment |= hasComment;

                        // 保留被合并部件的 key，村民挂在该部件上时仍能匹配到本岗位
                        if (!string.Equals(existing.Key, key, StringComparison.OrdinalIgnoreCase)
                            && !existing.MergedKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
                        {
                            existing.MergedKeys.Add(key);
                        }

                        Plugin.Logger?.LogInfo("[scan] 合并同名建筑：" + name
                            + " (" + existing.PosX + "," + existing.PosY + "," + existing.PosZ + ")"
                            + " ↔ (" + posX + "," + posY + "," + posZ + ")"
                            + " 距离=" + Math.Round(distance, 2) + " ≤ " + mergeDistance);
                        mergedInto = true;
                        break;
                    }
                }

                if (mergedInto)
                {
                    continue;
                }

                // 记录每个进入列表的岗位原始信息，便于核对真实建筑名（例如巡逻点到底叫什么）
                Plugin.Logger?.LogInfo("[scan] 岗位实例：" + name + " | layer=" + layer + " base=" + baseIdx
                    + " | 坐标=(" + posX + "," + posY + "," + posZ + ")"
                    + " | 规则=" + (string.IsNullOrEmpty(ruleId) ? "未匹配" : ruleId)
                    + " | 容量=" + capacity + " | 说明=" + (hasComment ? "有" : "无")
                    + " | WorkerNum=" + (gameWorkerNum < 0 ? "未读到" : gameWorkerNum.ToString())
                    + " Num=" + (gameNum < 0 ? "未读到" : gameNum.ToString()));

                if (string.IsNullOrEmpty(ruleId))
                {
                    unmatchedNames.Add(name);
                    LogWorkplaceReason(data, name, capacity, paramList);
                }

                var display = _workplaceNames != null && _workplaceNames.TryGetValue(key, out var numbered) ? numbered : name;
                var slot = new WorkplaceSlot
                {
                    Key = key,
                    Name = name,
                    Display = display,
                    RuleId = ruleId,
                    BaseIdx = baseIdx,
                    ObjectData = data,
                    Capacity = capacity > 0 ? capacity : 1,
                    CapacityAssumed = capacity <= 0,
                    GameWorkerNum = gameWorkerNum,
                    HasComment = hasComment,
                    WeakFacility = weakFacility,
                    HasPos = hasPos,
                    PosX = posX,
                    PosY = posY,
                    PosZ = posZ
                };

                result.Add(slot);

                if (hasPos)
                {
                    if (!clusters.TryGetValue(groupKey, out var created))
                    {
                        created = new List<WorkplaceSlot>();
                        clusters[groupKey] = created;
                    }

                    created.Add(slot);
                }
            }

            // 把未匹配的工作建筑写进日志，方便下一步补规则
            if (unmatchedNames.Count > 0)
            {
                var distinct = unmatchedNames.Distinct(StringComparer.OrdinalIgnoreCase).Take(40).ToList();
                Plugin.Logger?.LogInfo("[scan] 未匹配规则的工作建筑：" + string.Join("、", distinct)
                    + (unmatchedNames.Count > 40 ? " …共 " + unmatchedNames.Distinct().Count() + " 种" : ""));
            }

            // 同类岗位按实例地址排序，保证每次刷新顺序一致
            var ordered = result
                .OrderBy(slot => slot.RuleId ?? "")
                .ThenBy(slot => slot.BaseIdx)
                .ToList();

            // 记录读取结果，便于下次崩溃时定位到具体阶段
            Plugin.Logger?.LogInfo("[scan] 岗位实例读取完成：" + ordered.Count + " 个");
            return ordered;
        }

        // 读取对象存档里的世界坐标（Vector3Int），读不到返回 false
        static bool TryGetPosition(object save, out float x, out float y, out float z)
        {
            x = 0f;
            y = 0f;
            z = 0f;

            var pos = save == null ? null : GameReflect.Read(save, "Pos", "pos");
            if (pos == null)
            {
                return false;
            }

            try
            {
                x = Convert.ToSingle(GameReflect.Read(pos, "x", "X"));
                y = Convert.ToSingle(GameReflect.Read(pos, "y", "Y"));
                z = Convert.ToSingle(GameReflect.Read(pos, "z", "Z"));
                return true;
            }
            catch
            {
                return false;
            }
        }

        // 名字看起来像巡逻/警备类岗位的候选（用于确认真实建筑名）
        static bool LooksLikePatrolCandidate(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }

            return name.IndexOf("巡", StringComparison.Ordinal) >= 0
                || name.IndexOf("見", StringComparison.Ordinal) >= 0
                || name.IndexOf("警", StringComparison.Ordinal) >= 0
                || name.IndexOf("番", StringComparison.Ordinal) >= 0
                || name.IndexOf("塔", StringComparison.Ordinal) >= 0;
        }

        // 记录被去重掉的同名设施，便于核对 4 个商店到底是不是同一栋建筑
        static void LogFacilityDuplicate(string name, string layer, int baseIdx, object save)
        {
            var pos = save == null ? null : GameReflect.Read(save, "Pos", "pos");
            var posText = pos == null
                ? "?"
                : GameReflect.Describe(GameReflect.Read(pos, "x", "X")) + ","
                    + GameReflect.Describe(GameReflect.Read(pos, "y", "Y")) + ","
                    + GameReflect.Describe(GameReflect.Read(pos, "z", "Z"));

            Plugin.Logger?.LogInfo("[scan] 同名设施去重：" + name + " layer=" + layer + " base=" + baseIdx + " pos=" + posText);
        }

        // 判断参数行是否登记了工作点说明：没有 WorkerMax 的岗位靠这个兜底识别
        static bool HasWorkplaceComment(object data, List<object> paramList, Dictionary<int, bool> cache)
        {
            if (data == null || paramList == null || paramList.Count == 0)
            {
                return false;
            }

            var idx = ToInt(GameReflect.Read(data, "ObjectParamIdx", "objectParamIdx"), -1);
            if (idx < 0 || idx >= paramList.Count)
            {
                return false;
            }

            if (cache != null && cache.TryGetValue(idx, out var cached))
            {
                return cached;
            }

            var param = paramList[idx];
            var result = false;
            if (param != null)
            {
                var comments = GameReflect.Read(param, "WorkPlaceCommentArray", "workPlaceCommentArray");
                foreach (var comment in GameReflect.Enumerate(comments))
                {
                    if (comment is string text && !string.IsNullOrWhiteSpace(text) && text != "-")
                    {
                        result = true;
                        break;
                    }
                }
            }

            if (cache != null)
            {
                cache[idx] = result;
            }

            return result;
        }

        // 已记录过排除原因的名单，避免每次扫描刷屏
        static readonly HashSet<string> _excludedReasonLogged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 按排除名单跳过时记录一次原始字段，便于核对排除是否正确
        static void LogExcludedReason(object data, string name, int capacity, List<object> paramList)
        {
            if (string.IsNullOrEmpty(name) || !_excludedReasonLogged.Add(name) || _excludedReasonLogged.Count > 60)
            {
                return;
            }

            var comment = ReadWorkplaceComment(data, paramList);
            var save = GameReflect.Read(data, "Data", "data");
            var baseIdx = ToInt(GameReflect.Read(data, "BaseIdx", "baseIdx"), 0);
            var flagValue = -1;
            var flagRaw = save == null ? null : GameReflect.Read(save, "Flag", "flag");
            if (flagRaw != null)
            {
                try
                {
                    flagValue = Convert.ToInt32(flagRaw);
                }
                catch
                {
                    flagValue = -1;
                }
            }

            // 坐标读不到时明确写“未读到”，不要伪装成 (0,0,0)
            var position = "未读到";
            if (save != null && TryGetPosition(save, out var px, out var py, out var pz))
            {
                position = "(" + px + "," + py + "," + pz + ")";
            }

            // 工人数：-1 表示字段读不到
            var workerNum = ReadGameWorkerNum(data);

            Plugin.Logger?.LogInfo("[scan] 已按排除名单跳过：" + name
                + " | base=" + baseIdx
                + " | 坐标=" + position
                + " | Flag=" + (flagValue < 0 ? "未读到" : flagValue.ToString())
                + " | WorkerMax=" + capacity
                + " | WorkerNum=" + (workerNum >= 0 ? workerNum.ToString() : "未读到")
                + " | 工作点说明=\"" + (comment ?? "") + "\"");
        }

        // 记录一次“未匹配规则却被纳入岗位”的原因，方便确认营火这类对象命中的字段
        static void LogWorkplaceReason(object data, string name, int capacity, List<object> paramList)
        {
            // 每种名字只记录一次，避免反复扫描刷爆日志
            if (string.IsNullOrEmpty(name) || !_workplaceReasonLogged.Add(name) || _workplaceReasonLogged.Count > 60)
            {
                return;
            }

            var comment = ReadWorkplaceComment(data, paramList);
            var hasComment = !string.IsNullOrEmpty(comment);

            string condition;
            if (capacity > 0 && hasComment)
            {
                condition = "WorkerMax>0 且 工作点说明非空";
            }
            else if (capacity > 0)
            {
                condition = "仅 WorkerMax>0";
            }
            else
            {
                condition = "仅 工作点说明非空";
            }

            Plugin.Logger?.LogInfo("[scan] 纳入未匹配规则的建筑：" + name
                + " | 容量=" + capacity
                + " | 工作点说明=\"" + (comment ?? "") + "\""
                + " | 命中条件=" + condition);
        }

        // 读取参数行上的第一条工作点说明
        static string ReadWorkplaceComment(object data, List<object> paramList)
        {
            if (data == null || paramList == null || paramList.Count == 0)
            {
                return null;
            }

            var idx = ToInt(GameReflect.Read(data, "ObjectParamIdx", "objectParamIdx"), -1);
            if (idx < 0 || idx >= paramList.Count)
            {
                return null;
            }

            var param = paramList[idx];
            if (param == null)
            {
                return null;
            }

            var comments = GameReflect.Read(param, "WorkPlaceCommentArray", "workPlaceCommentArray");
            foreach (var comment in GameReflect.Enumerate(comments))
            {
                if (comment is string text && !string.IsNullOrWhiteSpace(text) && text != "-")
                {
                    return text;
                }
            }

            return null;
        }

        // 读取场景里实际放下去的建筑的名称（不是整张参数表）
        public static List<string> ReadExistingObjectNames()
        {
            var result = new List<string>();

            // 场景对象列表挂在 SceneManager.CurrentField 上
            var field = CurrentField();
            if (field == null)
            {
                return result;
            }

            var paramNames = ReadObjectParamNames(ReadObjectParam());
            var list = GameReflect.Read(field, "ObjectDataList", "objectDataList");

            foreach (var data in GameReflect.Enumerate(list))
            {
                var name = data == null ? null : ResolveObjectName(data, paramNames);
                if (!string.IsNullOrEmpty(name))
                {
                    result.Add(name);
                }
            }

            return result;
        }

        // 读取 GameManager.ObjectParam（建筑参数表）
        static object ReadObjectParam()
        {
            var managerType = GameReflect.FindType("Game.GameManager");
            return managerType == null ? null : GameReflect.ReadStatic(managerType, "ObjectParam", "objectParam");
        }

        // 把 ObjectParam.Param 里的 NameArray 取成按索引排列的名称表
        static string[] ReadObjectParamNames(object objectParam)
        {
            var names = new List<string>();
            var paramArray = objectParam == null ? null : GameReflect.Read(objectParam, "Param", "param");

            foreach (var data in GameReflect.Enumerate(paramArray))
            {
                // 优先用游戏自己的本地化名称接口
                var name = data == null ? null : InvokeNoArg(data, "GetObjectName") as string;

                // 取不到时回退到 NameArray 的第一个非空项
                if (string.IsNullOrEmpty(name))
                {
                    name = ResolveFirstString(data == null ? null : GameReflect.Read(data, "NameArray", "nameArray"));
                }

                names.Add(name ?? "");
            }

            return names.ToArray();
        }

        // 取数组里第一个非空字符串
        static string ResolveFirstString(object arrayRaw)
        {
            foreach (var item in GameReflect.Enumerate(arrayRaw))
            {
                if (item is string text && !string.IsNullOrEmpty(text))
                {
                    return text;
                }
            }

            return null;
        }

        // 用 ObjectParamIdx 反查建筑名
        static string ResolveObjectName(object data, string[] paramNames)
        {
            var idx = ToInt(GameReflect.Read(data, "ObjectParamIdx", "objectParamIdx"), -1);
            return idx >= 0 && idx < paramNames.Length ? paramNames[idx] : null;
        }

        // 根据楼层和地址取建筑名
        public static string ResolveWorkplaceName(string layerKey, int addressIdx)
        {
            if (addressIdx <= 0 || string.IsNullOrEmpty(layerKey))
            {
                return null;
            }

            EnsureWorkplaceMap();
            return _workplaceNames.TryGetValue(layerKey + ":" + addressIdx, out var name) ? name : null;
        }

        // 帽型 -> itemId 的只读快照，供唯一性探测使用
        public static List<KeyValuePair<string, int>> HatTypeItemIds()
        {
            EnsureHatMaps();
            return _hatItemIdByType == null
                ? new List<KeyValuePair<string, int>>()
                : new List<KeyValuePair<string, int>>(_hatItemIdByType);
        }

        // 读取帽子库存：背包里的帽子物品 + 当前戴在村民头上的帽子
        public static HatInventory GetInventory()
        {
            // 进程内缓存一次即可，写回后由 InvalidateCaches 主动失效
            if (_inventory != null)
            {
                return _inventory;
            }

            var result = new HatInventory();
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            var gameData = ReadGameData();
            if (gameData != null)
            {
                var inventory = GameReflect.Read(gameData, "itemInvntory", "ItemInvntory", "itemInventory");
                if (inventory != null)
                {
                    // 背包是固定长度数组，必须用 GetNum() 限定有效范围
                    var count = ToInt(InvokeNoArg(inventory, "GetNum"), -1);
                    if (count >= 0)
                    {
                        for (var i = 0; i < count; i++)
                        {
                            var entry = InvokeIntArg(inventory, "GetItemData", i);
                            var id = ToInt(GameReflect.Read(entry, "Id", "id"), 0);
                            if (id <= 0)
                            {
                                continue;
                            }

                            // 按数量累计，用于“帽子是否唯一”的判断
                            var num = Math.Max(1, ToInt(GameReflect.Read(entry, "Num", "num"), 1));
                            var key = id.ToString();
                            keys.Add(key);
                            counts.TryGetValue(key, out var old);
                            counts[key] = old + num;
                        }

                        // 背包里只要有某个帽型对应的帽子物品，就视为已拥有该帽型
                        EnsureHatMaps();
                        foreach (var pair in _hatItemIdByType)
                        {
                            var itemKey = pair.Value.ToString();
                            if (keys.Contains(itemKey))
                            {
                                keys.Add(pair.Key);
                                counts.TryGetValue(itemKey, out var num);
                                counts.TryGetValue(pair.Key, out var typeNum);
                                counts[pair.Key] = typeNum + num;
                            }
                        }

                        result.Known = true;
                    }
                }
            }

            // 当前戴着的帽子一定已经拥有，一并算作库存
            var charaType = GameReflect.FindType("Game.Chara");
            var charaList = charaType == null ? null : GameReflect.ReadStatic(charaType, "CharaList", "ActiveCharaList");
            if (charaList != null)
            {
                foreach (var chara in GameReflect.Enumerate(charaList))
                {
                    var status = ReadStatus(chara);
                    var hat = GameReflect.Describe(GameReflect.Read(status, "HatType", "hatType"));
                    if (!string.IsNullOrEmpty(hat) && hat != "None" && hat != "Clear")
                    {
                        keys.Add(hat);
                        counts.TryGetValue(hat, out var worn);
                        counts[hat] = worn + 1;
                    }
                }
            }

            result.Keys = keys;
            result.Counts = counts;
            _inventory = result;
            Plugin.Logger?.LogInfo("[scan] 帽子库存已读取：keys=" + keys.Count + " Known=" + result.Known);
            return result;
        }

        // 写回后清空缓存，保证下一次读到的是游戏最新状态
        public static void InvalidateCaches()
        {
            _inventory = null;
            _workplaceNames = null;
        }

        // 读取村民当前戴着的帽子状态（三项回读校验用）
        public static HatState ReadHatState(object villager)
        {
            var state = new HatState();
            var status = ReadStatus(villager);
            if (status == null)
            {
                return state;
            }

            state.Known = true;
            state.TypeName = DescribeKey(GameReflect.Read(status, "HatType", "hatType"));
            state.HasHat = !string.IsNullOrEmpty(state.TypeName)
                && !string.Equals(state.TypeName, "None", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(state.TypeName, "Clear", StringComparison.OrdinalIgnoreCase);

            // 装备数组：记录完整文本，任何一个槽位变化都能看出来
            var ids = GameReflect.Read(status, "equipHatItemIdArray", "EquipHatItemIdArray");
            var idTexts = new List<string>();
            foreach (var rawId in GameReflect.Enumerate(ids))
            {
                var id = ToInt(rawId, 0);
                if (id <= 0)
                {
                    continue;
                }

                idTexts.Add(id.ToString());
                if (state.ItemId <= 0)
                {
                    state.ItemId = id;
                }
            }

            state.ItemIds = string.Join(",", idTexts);
            return state;
        }

        // 在 CharaList 与 ActiveCharaList 中查找是否真有角色持有该岗位地址
        public static bool HasAnyCharaAt(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            var charaType = GameReflect.FindType("Game.Chara");
            if (charaType == null)
            {
                return false;
            }

            foreach (var listName in new[] { "CharaList", "ActiveCharaList" })
            {
                var list = GameReflect.ReadStatic(charaType, listName);
                foreach (var chara in GameReflect.Enumerate(list))
                {
                    if (string.Equals(ReadWorkplaceKey(chara), key, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public static void LogCharaOccupants(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return;
            }

            var charaType = GameReflect.FindType("Game.Chara");
            var list = charaType == null ? null : GameReflect.ReadStatic(charaType, "CharaList", "ActiveCharaList");
            var found = 0;
            var total = 0;
            foreach (var chara in GameReflect.Enumerate(list))
            {
                total++;
                var charaKey = ReadWorkplaceKey(chara);
                if (!string.Equals(charaKey, key, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                found++;
                var villager = TryCastVillager(chara);
                var name = villager == null ? null : ReadName(villager);
                Plugin.Logger?.LogWarning("[scan] 占用者命中 " + key + " ← " + (name ?? "?")
                    + " | 类型=" + chara.GetType().Name);
            }

            if (found == 0)
            {
                Plugin.Logger?.LogWarning("[scan] " + key + " 的占用者不在 " + total + " 个角色中（可能是岗位数据未回写或非角色占用）");
            }
        }

        // 读取村民当前岗位的 (楼层:地址)，没有岗位返回 null
        public static string ReadWorkplaceKey(object villager)
        {
            var status = ReadStatus(villager);
            if (status == null)
            {
                return null;
            }

            var layer = DescribeKey(GameReflect.Read(status, "WorkPlaceAddressLayer", "workPlaceAddressLayer"));
            var addr = ToInt(GameReflect.Read(status, "WorkPlaceAddressIdx", "workPlaceAddressIdx"), 0);
            return addr <= 0 || string.IsNullOrEmpty(layer) ? null : layer + ":" + addr;
        }

        // 帽型/帽子键 -> 游戏 itemId，读不到返回 0
        public static int ResolveHatItemId(string hatKey)
        {
            if (string.IsNullOrEmpty(hatKey))
            {
                return 0;
            }

            // 配置里手写的映射优先
            var fromConfig = Plugin.Settings == null ? null : Plugin.Settings.HatItemIdOf(hatKey);
            if (fromConfig.HasValue && fromConfig.Value > 0)
            {
                return fromConfig.Value;
            }

            var hatType = RuleConfig.HatTypeOf(hatKey);
            EnsureHatMaps();
            if (!string.IsNullOrEmpty(hatType) && _hatItemIdByType.TryGetValue(hatType, out var id))
            {
                return id;
            }

            // 也允许直接传数字
            return int.TryParse(hatKey, out var direct) ? direct : 0;
        }

        // 背包物品快照：itemId -> 数量，用于检测写回后的未知副作用
        public static Dictionary<int, int> SnapshotInventory()
        {
            var result = new Dictionary<int, int>();
            var gameData = ReadGameData();
            var inventory = gameData == null ? null : GameReflect.Read(gameData, "itemInvntory", "ItemInvntory", "itemInventory");
            if (inventory == null)
            {
                return result;
            }

            var count = ToInt(InvokeNoArg(inventory, "GetNum"), -1);
            for (var i = 0; i < count; i++)
            {
                var entry = InvokeIntArg(inventory, "GetItemData", i);
                var id = ToInt(GameReflect.Read(entry, "Id", "id"), 0);
                if (id <= 0)
                {
                    continue;
                }

                var num = Math.Max(1, ToInt(GameReflect.Read(entry, "Num", "num"), 1));
                result.TryGetValue(id, out var old);
                result[id] = old + num;
            }

            return result;
        }

        // 读取岗位实例容量：从 ObjectParam 参数表按 ObjectParamIdx 取，读不到按 1
        // 注意：ObjectData.Param 是 byref 返回的属性，直接反射取值会让 IL2CPP 调用崩溃，禁止使用
        static int _capacityNameLogged;
        static readonly string[] CapacityFieldNames = { "WorkerMax", "MaxWorker", "WorkerCapacity", "Capacity", "WorkerLimit", "WorkerNumMax" };

        static int ReadCapacityFromParams(object data, List<object> paramList, Dictionary<int, int> cache)
        {
            if (data == null || paramList == null || paramList.Count == 0)
            {
                return 0;
            }

            var idx = ToInt(GameReflect.Read(data, "ObjectParamIdx", "objectParamIdx"), -1);
            if (idx < 0 || idx >= paramList.Count)
            {
                return 0;
            }

            // 同类建筑共用同一个参数行，缓存后避免对 4000+ 对象反复反射
            if (cache != null && cache.TryGetValue(idx, out var cached))
            {
                return cached;
            }

            var param = paramList[idx];
            if (param == null)
            {
                return 0;
            }

            foreach (var name in CapacityFieldNames)
            {
                try
                {
                    var raw = GameReflect.Read(param, name);
                    if (raw == null)
                    {
                        continue;
                    }

                    var value = ToInt(raw, 0);
                    if (value > 0)
                    {
                        if (_capacityNameLogged == 0)
                        {
                            _capacityNameLogged = 1;
                            Plugin.Logger?.LogInfo("[scan] 岗位容量字段 = ObjectParamData." + name + " = " + value);
                        }

                        if (cache != null)
                        {
                            cache[idx] = value;
                        }

                        return value;
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Logger?.LogWarning("[scan] 读取岗位容量失败 " + name + ": " + ex.Message);
                }
            }

            if (cache != null)
            {
                cache[idx] = 0;
            }

            return 0;
        }

        // 用动态类别样本校验村庄范围：不再写死 base，避免拆除重建后验证集失效
        static bool TryBuildVillageFilter(object list, string[] paramNames, out float centerX, out float centerZ,
            out float range, out string report)
        {
            centerX = 0f;
            centerZ = 0f;
            range = 0f;
            if (!TryGetVillageBounds(out centerX, out centerZ, out range))
            {
                report = "未读到 VillageCenterPos/VillageRange，保留全部设施";
                return false;
            }

            // 不再使用硬编码 base 做验证：建筑被拆除重建后旧 base 必然消失。
            // 改为按“类别 + 距离”动态取样：统计商店/教堂这类会被过滤的设施里，
            // 有多少落在范围内；若一个都不在，说明范围可能过小，降级为只排除明显远离的对象。
            var totalSamples = 0;
            var insideSamples = 0;
            var nearest = double.MaxValue;
            foreach (var data in GameReflect.Enumerate(list))
            {
                if (data == null)
                {
                    continue;
                }

                var sampleName = ResolveObjectName(data, paramNames);
                if (string.IsNullOrEmpty(sampleName)
                    || (sampleName.IndexOf("商店", StringComparison.Ordinal) < 0 && !IsChurchName(sampleName)))
                {
                    continue;
                }

                var sampleSave = GameReflect.Read(data, "Data", "data");
                float px;
                float py;
                float pz;
                if (sampleSave == null || !TryGetPosition(sampleSave, out px, out py, out pz))
                {
                    continue;
                }

                totalSamples++;
                var sampleDistance = Distance2D(px, pz, centerX, centerZ);
                if (sampleDistance < nearest)
                {
                    nearest = sampleDistance;
                }

                if (sampleDistance <= range)
                {
                    insideSamples++;
                }
            }

            report = "中心=(" + centerX.ToString("F0") + "," + centerZ.ToString("F0") + ") 范围=" + range
                + " | 动态样本：商店/教堂 " + totalSamples + " 个，范围内 " + insideSamples + " 个"
                + (nearest == double.MaxValue ? "" : "，最近 " + nearest.ToString("F1"));

            // 范围内一个样本都没有：不整体放弃过滤，降级为只排除明显远离（> 2×范围）的对象
            if (totalSamples > 0 && insideSamples == 0)
            {
                range *= 2f;
                report += " | 无样本在范围内，降级为只排除明显远离（>" + range.ToString("F0") + "）";
            }

            report += " | 启用距离过滤（动态校验，无硬编码 base）";
            return true;
        }

        // 读取 SceneManager 成员：优先静态，读不到再用单例实例
        static object ReadSceneManagerMember(string name, out string source)
        {
            source = "静态";
            var type = GameReflect.FindType("Game.SceneManager");
            if (type == null)
            {
                source = "类型未找到";
                return null;
            }

            var value = GameReflect.ReadStatic(type, name, char.ToLowerInvariant(name[0]) + name.Substring(1));
            if (value != null)
            {
                return value;
            }

            var instance = FindSceneManagerInstance();
            if (instance == null)
            {
                source = "静态读不到，且未找到单例";
                return null;
            }

            source = "实例";
            return GameReflect.Read(instance, name, char.ToLowerInvariant(name[0]) + name.Substring(1));
        }

        // 沿继承链找 lib.Singleton<T> 上的 Instance 静态成员
        static object FindSceneManagerInstance()
        {
            var type = GameReflect.FindType("Game.SceneManager");
            if (type == null)
            {
                return null;
            }

            for (var current = type; current != null && current != typeof(object); current = current.BaseType)
            {
                foreach (var field in current.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                {
                    if (!IsInstanceMemberName(field.Name))
                    {
                        continue;
                    }

                    try
                    {
                        var value = field.GetValue(null);
                        if (value != null)
                        {
                            return value;
                        }
                    }
                    catch
                    {
                        // 单个成员读不到就继续找
                    }
                }

                foreach (var property in current.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                {
                    if (!IsInstanceMemberName(property.Name) || property.GetIndexParameters().Length != 0)
                    {
                        continue;
                    }

                    try
                    {
                        var getter = property.GetGetMethod(true);
                        var value = getter == null ? null : getter.Invoke(null, null);
                        if (value != null)
                        {
                            return value;
                        }
                    }
                    catch
                    {
                        // 单个成员读不到就继续找
                    }
                }
            }

            return null;
        }

        static bool IsInstanceMemberName(string name)
        {
            return name == "Instance" || name == "instance" || name == "_instance" || name == "m_Instance";
        }

        // 读取当前村庄中心与半径（SceneManager.VillageCenterPos + GameData.VillageRange）
        static bool TryGetVillageBounds(out float centerX, out float centerZ, out float range)
        {
            centerX = 0f;
            centerZ = 0f;
            range = 0f;

            string centerSource;
            var center = ReadSceneManagerMember("VillageCenterPos", out centerSource);
            if (center == null)
            {
                // 中心读不到时退回主角房子坐标；验证集仍会先校验，不会直接隐藏
                center = ReadSceneManagerMember("MyHousePos", out centerSource);
            }

            if (center != null)
            {
                centerX = ToFloat(GameReflect.Read(center, "x", "X", "m_X"), 0f);
                centerZ = ToFloat(GameReflect.Read(center, "z", "Z", "m_Z"), 0f);
            }

            // VillageRange 是存档对象 GameManager.GameData 上的实例属性，不是静态属性
            var gameData = ReadGameData();
            range = gameData == null
                ? 0f
                : ToFloat(GameReflect.Read(gameData, "VillageRange", "villageRange"), 0f);

            Plugin.Logger?.LogInfo("[scan] 村庄边界读取：center="
                + (center == null ? "未读到" : "(" + centerX + "," + centerZ + ") via " + centerSource)
                + " | VillageRange=" + (gameData == null ? "GameData 未读到" : range.ToString()));

            return center != null && range > 0f;
        }

        // 教堂类建筑：固定建筑，可按距离过滤；巡逻类不在此列
        static bool IsChurchName(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return false;
            }

            return name.Contains("教堂") || name.Contains("教会") || name.Contains("神殿");
        }

        // 读存档 Flag 的 Village 位：1=本村，0=非本村，-1=读不到
        // E9 实测该位在本村商店/教堂/厕所/农事小屋上全为 True，外村对象全为 False
        static int ReadVillageFlag(object save)
        {
            if (save == null)
            {
                return -1;
            }

            var raw = GameReflect.Read(save, "Flag", "flag");
            if (raw == null)
            {
                return -1;
            }

            try
            {
                var value = Convert.ToInt32(raw);
                return (value & 4) != 0 ? 1 : 0;
            }
            catch
            {
                return -1;
            }
        }

        // 平面距离：楼层不同但同属一村，只比较 X/Z
        static float Distance2D(float x1, float z1, float x2, float z2)
        {
            var dx = x1 - x2;
            var dz = z1 - z2;
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }

        // 把 ObjectData 列表转成 BaseIdx 集合，用于核对游戏侧归属列表
        static HashSet<int> CollectBaseIdx(object list)
        {
            var result = new HashSet<int>();
            foreach (var data in GameReflect.Enumerate(list))
            {
                var baseIdx = ToInt(GameReflect.Read(data, "BaseIdx", "baseIdx"), 0);
                if (baseIdx > 0)
                {
                    result.Add(baseIdx);
                }
            }

            return result;
        }

        // 调用 Field.CheckVillageObject(ObjectId)，结果只用于诊断
        static bool TryCheckVillageObject(object field, object data, out int villageCheck)
        {
            villageCheck = -1;
            var save = GameReflect.Read(data, "Data", "data");
            var objectId = save == null ? null : GameReflect.Read(save, "ObjectId", "objectId");
            if (field == null || objectId == null)
            {
                return false;
            }

            object result;
            string error;
            if (!GameReflect.TryInvoke(field, "[scan]",
                new[] { "CheckVillageObject", "checkVillageObject" },
                new[] { new[] { objectId } }, out result, out error))
            {
                return false;
            }

            if (result == null)
            {
                return false;
            }

            villageCheck = ToInt(result, -1);
            return villageCheck >= 0;
        }

        // 读取游戏存档里的当前工人数（ObjectData.Data.WorkerNum），读不到返回 -1
        static int ReadGameWorkerNum(object data)
        {
            return ReadGameDataInt(data, "WorkerNum");
        }

        // 对外暴露 WorkerNum 读取，供派工后复核
        public static int ReadGameWorkerNumOf(object objectData)
        {
            return ReadGameWorkerNum(objectData);
        }

        // 读取 ObjectData.Data 上的整数成员，读不到返回 -1
        static int ReadGameDataInt(object data, string name)
        {
            var save = GameReflect.Read(data, "Data", "data");
            if (save == null)
            {
                return -1;
            }

            var lower = char.ToLowerInvariant(name[0]) + name.Substring(1);
            return ToInt(GameReflect.Read(save, name, lower), -1);
        }

        // 读取 GameManager.GameData（静态属性）
        static object ReadGameData()
        {
            var managerType = GameReflect.FindType("Game.GameManager");
            return managerType == null ? null : GameReflect.ReadStatic(managerType, "GameData", "gameData");
        }

        // 读取 GameManager.ItemParam（静态属性）
        static object ReadItemParam()
        {
            var managerType = GameReflect.FindType("Game.GameManager");
            return managerType == null ? null : GameReflect.ReadStatic(managerType, "ItemParam", "itemParam");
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

        // 把任意数值转成 float，失败返回 fallback
        static float ToFloat(object value, float fallback)
        {
            if (value == null)
            {
                return fallback;
            }

            try
            {
                return Convert.ToSingle(value);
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

        // 取单例：沿基类链查找静态 instance/Instance/...（lib.Singleton<T> 把 Instance 声明在泛型基类上）
        static object GetSingleton(Type type)
        {
            var staticFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

            // 逐层向上，派生类本身不声明 Instance 时也能找到基类上的
            for (var current = type; current != null; current = current.BaseType)
            {
                foreach (var name in new[] { "instance", "Instance", "current", "Current", "singleton", "Singleton", "ms_Instance" })
                {
                    var prop = current.GetProperty(name, staticFlags);
                    if (prop != null)
                    {
                        try
                        {
                            var value = prop.GetValue(null);
                            if (value != null)
                            {
                                return value;
                            }
                        }
                        catch
                        {
                            // 忽略并继续
                        }
                    }

                    var field = current.GetField(name, staticFlags);
                    if (field != null)
                    {
                        try
                        {
                            var value = field.GetValue(null);
                            if (value != null)
                            {
                                return value;
                            }
                        }
                        catch
                        {
                            // 忽略并继续
                        }
                    }
                }

                foreach (var methodName in new[] { "GetInstance", "Get", "Instance" })
                {
                    var method = current.GetMethod(methodName, staticFlags, null, Type.EmptyTypes, null);
                    if (method != null)
                    {
                        try
                        {
                            var value = method.Invoke(null, null);
                            if (value != null)
                            {
                                return value;
                            }
                        }
                        catch
                        {
                            // 忽略并继续
                        }
                    }
                }
            }

            return null;
        }

        // 查找场景内指定类型的所有对象
        public static List<object> FindAllObjects(Type objectType)
        {
            var result = new List<object>();

            // Unity 6000 中 FindObjectsOfType 已被 FindObjectsByType 取代
            // 尝试所有可能的方法名和签名

            // 1. FindSceneObjectsOfType(Type) — 只查找场景对象，可能更可靠
            if (TryFindSceneObjectsOfType(objectType, result))
            {
                return result;
            }

            // 2. FindObjectsByType(Type, FindObjectsInactive.Include, FindObjectsSortMode) — Unity 6000，包含未激活
            if (TryFindObjectsByType(objectType, result, includeInactive: true))
            {
                return result;
            }

            // 3. FindObjectsByType(Type, FindObjectsInactive.Exclude, FindObjectsSortMode) — Unity 6000，排除未激活
            if (TryFindObjectsByType(objectType, result, includeInactive: false))
            {
                return result;
            }

            // 4. FindObjectsOfType(Type) — Unity 2022 及更早
            if (TryFindObjectsOfType(objectType, result))
            {
                return result;
            }

            // 5. FindObjectsOfTypeAll(Type) — Resources 类
            if (TryFindObjectsOfTypeAll(objectType, result))
            {
                return result;
            }

            // 6. 如果都失败了，列出所有可用的静态方法帮助诊断
            Plugin.Logger?.LogWarning("[scan] 所有查找方法都失败，列出 UnityEngine.Object 的静态方法：");
            foreach (var method in typeof(UnityEngine.Object).GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (method.Name.Contains("Find") || method.Name.Contains("Get"))
                {
                    var parameters = string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name));
                    Plugin.Logger?.LogWarning("[scan]   " + method.Name + "(" + parameters + ")");
                }
            }

            return result;
        }

        // FindSceneObjectsOfType(Type) — 只查找场景对象
        static bool TryFindSceneObjectsOfType(Type objectType, List<object> result)
        {
            try
            {
                // 将 .NET Type 转换为 IL2CPP Type
                var il2cppType = Il2CppType.From(objectType);
                if (il2cppType == null)
                {
                    return false;
                }

                var nonGeneric = typeof(UnityEngine.Object)
                    .GetMethod("FindSceneObjectsOfType",
                        BindingFlags.Public | BindingFlags.Static,
                        null,
                        new[] { typeof(Type) },
                        null);

                // 确保是非泛型方法
                if (nonGeneric != null && nonGeneric.IsGenericMethod)
                {
                    nonGeneric = null;
                }

                if (nonGeneric != null)
                {
                    var array = nonGeneric.Invoke(null, new object[] { il2cppType }) as Array;
                    if (array != null)
                    {
                        foreach (var item in array)
                        {
                            if (item != null)
                            {
                                result.Add(item);
                            }
                        }

                        Plugin.Logger?.LogInfo("[scan] FindSceneObjectsOfType(" + objectType.Name + ") 返回 " + result.Count + " 个");
                        return result.Count > 0;
                    }
                    else
                    {
                        Plugin.Logger?.LogWarning("[scan] FindSceneObjectsOfType(" + objectType.Name + ") 返回 null");
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[scan] FindSceneObjectsOfType(Type) 失败: " + (ex.InnerException ?? ex).Message);
            }

            return false;
        }

        // Unity 6000: FindObjectsByType(Type, FindObjectsInactive, FindObjectsSortMode)
        static bool TryFindObjectsByType(Type objectType, List<object> result, bool includeInactive)
        {
            try
            {
                // 将 .NET Type 转换为 IL2CPP Type
                var il2cppType = Il2CppType.From(objectType);
                if (il2cppType == null)
                {
                    Plugin.Logger?.LogWarning("[scan] Il2CppType.From(" + objectType.Name + ") 返回 null");
                    return false;
                }

                // 查找 FindObjectsInactive 枚举
                var inactiveEnum = typeof(UnityEngine.Object).Assembly.GetType("UnityEngine.FindObjectsInactive");
                if (inactiveEnum == null)
                {
                    inactiveEnum = typeof(UnityEngine.Object).Assembly.GetType("UnityEngine.FindObjectsInactive");
                }

                // 查找 FindObjectsSortMode 枚举
                var sortModeEnum = typeof(UnityEngine.Object).Assembly.GetType("UnityEngine.FindObjectsSortMode");

                // 查找方法（只找非泛型重载）
                var methods = typeof(UnityEngine.Object).GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .Where(m => m.Name == "FindObjectsByType" && !m.IsGenericMethod)
                    .ToArray();

                foreach (var method in methods)
                {
                    var parameters = method.GetParameters();
                    Plugin.Logger?.LogInfo("[scan] 找到 FindObjectsByType 重载，参数数=" + parameters.Length + ", includeInactive=" + includeInactive);

                    try
                    {
                        object[] args;
                        if (parameters.Length == 3 && inactiveEnum != null && sortModeEnum != null)
                        {
                            // FindObjectsByType(Type, FindObjectsInactive, FindObjectsSortMode)
                            args = new object[]
                            {
                                il2cppType,
                                Enum.ToObject(inactiveEnum, includeInactive ? 1 : 0), // Include=1, Exclude=0
                                Enum.ToObject(sortModeEnum, 0)  // None
                            };
                        }
                        else if (parameters.Length == 2 && inactiveEnum != null)
                        {
                            // FindObjectsByType(Type, FindObjectsInactive)
                            args = new object[] { il2cppType, Enum.ToObject(inactiveEnum, includeInactive ? 1 : 0) };
                        }
                        else if (parameters.Length == 1)
                        {
                            // FindObjectsByType(Type)
                            args = new object[] { il2cppType };
                        }
                        else
                        {
                            continue;
                        }

                        var array = method.Invoke(null, args) as Array;
                        if (array != null)
                        {
                            foreach (var item in array)
                            {
                                if (item != null)
                                {
                                    result.Add(item);
                                }
                            }

                            Plugin.Logger?.LogInfo("[scan] FindObjectsByType(" + objectType.Name + ", includeInactive=" + includeInactive + ") 返回 " + result.Count + " 个");
                            return result.Count > 0;
                        }
                        else
                        {
                            Plugin.Logger?.LogWarning("[scan] FindObjectsByType(" + objectType.Name + ", includeInactive=" + includeInactive + ") 返回 null");
                        }
                    }
                    catch (Exception ex)
                    {
                        Plugin.Logger?.LogWarning("[scan] FindObjectsByType 调用失败: " + (ex.InnerException ?? ex).Message);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[scan] FindObjectsByType 查找失败: " + (ex.InnerException ?? ex).Message);
            }

            return false;
        }

        // Unity 2022 及更早: FindObjectsOfType(Type)
        static bool TryFindObjectsOfType(Type objectType, List<object> result)
        {
            try
            {
                // 将 .NET Type 转换为 IL2CPP Type
                var il2cppType = Il2CppType.From(objectType);
                if (il2cppType == null)
                {
                    return false;
                }

                var nonGeneric = typeof(UnityEngine.Object)
                    .GetMethod("FindObjectsOfType",
                        BindingFlags.Public | BindingFlags.Static,
                        null,
                        new[] { typeof(Type) },
                        null);

                // 确保是非泛型方法
                if (nonGeneric != null && nonGeneric.IsGenericMethod)
                {
                    nonGeneric = null;
                }

                if (nonGeneric != null)
                {
                    var array = nonGeneric.Invoke(null, new object[] { il2cppType }) as Array;
                    if (array != null)
                    {
                        foreach (var item in array)
                        {
                            if (item != null)
                            {
                                result.Add(item);
                            }
                        }

                        Plugin.Logger?.LogInfo("[scan] FindObjectsOfType(" + objectType.Name + ") 返回 " + result.Count + " 个");
                        return result.Count > 0;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[scan] FindObjectsOfType(Type) 失败: " + (ex.InnerException ?? ex).Message);
            }

            return false;
        }

        // Resources.FindObjectsOfTypeAll(Type)
        static bool TryFindObjectsOfTypeAll(Type objectType, List<object> result)
        {
            try
            {
                // 将 .NET Type 转换为 IL2CPP Type
                var il2cppType = Il2CppType.From(objectType);
                if (il2cppType == null)
                {
                    return false;
                }

                var nonGeneric = typeof(Resources)
                    .GetMethod("FindObjectsOfTypeAll",
                        BindingFlags.Public | BindingFlags.Static,
                        null,
                        new[] { typeof(Type) },
                        null);

                // 确保是非泛型方法
                if (nonGeneric != null && nonGeneric.IsGenericMethod)
                {
                    nonGeneric = null;
                }

                if (nonGeneric != null)
                {
                    var array = nonGeneric.Invoke(null, new object[] { il2cppType }) as Array;
                    if (array != null)
                    {
                        foreach (var item in array)
                        {
                            if (item != null)
                            {
                                result.Add(item);
                            }
                        }

                        Plugin.Logger?.LogInfo("[scan] FindObjectsOfTypeAll(" + objectType.Name + ") 返回 " + result.Count + " 个");
                        return result.Count > 0;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[scan] FindObjectsOfTypeAll(Type) 失败: " + (ex.InnerException ?? ex).Message);
            }

            return false;
        }

        // 判断对象是否属于场景（排除资源预制体），供其它扫描器复用
        internal static bool IsSceneObject(object obj)
        {
            try
            {
                // 预制体资源的 gameObject.scene.IsValid() 为 false
                var component = obj.GetType().GetProperty("gameObject")?.GetValue(obj);
                if (component == null)
                {
                    return true;
                }

                var scene = component.GetType().GetProperty("scene")?.GetValue(component);
                if (scene == null)
                {
                    return true;
                }

                var isValid = scene.GetType().GetMethod("IsValid", Type.EmptyTypes);
                if (isValid == null)
                {
                    return true;
                }

                return (bool)isValid.Invoke(scene, null);
            }
            catch
            {
                return true;
            }
        }

        // 诊断：Field 实例、ObjectDataList、地址匹配、特性来源
        public static void DumpWorkplaceDiagnostics()
        {
            try
            {
                var sceneManagerType = GameReflect.FindType("Game.SceneManager");
                var field = sceneManagerType == null ? null : GameReflect.ReadStatic(sceneManagerType, "CurrentField", "currentField");
                Plugin.Logger?.LogInfo("[diag] SceneManager.CurrentField = " + (field == null ? "null" : "有值"));

                var list = field == null ? null : GameReflect.Read(field, "ObjectDataList", "objectDataList");
                var objectCount = 0;
                foreach (var _ in GameReflect.Enumerate(list))
                {
                    objectCount++;
                }

                Plugin.Logger?.LogInfo("[diag] ObjectDataList 数量 = " + objectCount);

                // 打印前 15 个建筑对象，确认索引字段的取值范围
                var paramNames = ReadObjectParamNames(ReadObjectParam());
                var shown = 0;
                foreach (var data in GameReflect.Enumerate(list))
                {
                    if (shown >= 15)
                    {
                        break;
                    }

                    var save = GameReflect.Read(data, "Data", "data");
                    var layer = save == null ? "?" : DescribeKey(GameReflect.Read(save, "ObjectLayer", "objectLayer"));
                    var baseIdx = ToInt(GameReflect.Read(data, "BaseIdx", "baseIdx"), 0);
                    var model = GameReflect.Read(data, "ModelData", "modelData");
                    var modelIdx = model == null ? 0 : ToInt(GameReflect.Read(model, "Idx", "idx"), 0);
                    var paramIdx = ToInt(GameReflect.Read(data, "ObjectParamIdx", "objectParamIdx"), -1);

                    Plugin.Logger?.LogInfo("[diag] 建筑" + shown + ": layer=" + layer + " base=" + baseIdx + " model=" + modelIdx + " param=" + paramIdx + " name=" + ResolveObjectName(data, paramNames));
                    shown++;
                }

                // 打印前 3 个建筑参数的多语言名称，确认中文对应的数组下标
                var objectParam = ReadObjectParam();
                var paramArray = objectParam == null ? null : GameReflect.Read(objectParam, "Param", "param");
                var paramShown = 0;
                foreach (var paramData in GameReflect.Enumerate(paramArray))
                {
                    if (paramShown >= 3)
                    {
                        break;
                    }

                    var nameArray = GameReflect.Read(paramData, "NameArray", "nameArray");
                    var names = string.Join("|", GameReflect.Enumerate(nameArray).Select(item => item?.ToString()));
                    Plugin.Logger?.LogInfo("[diag] 建筑名称多语言" + paramShown + ": " + names);
                    paramShown++;
                }

                // 对照已分配工作地点的村民，反查地址到底等于哪个字段
                var villagers = FindVillagers();
                var compared = 0;
                foreach (var villager in villagers)
                {
                    if (compared >= 5)
                    {
                        break;
                    }

                    var status = GameReflect.Read(GameReflect.Read(villager, "data", "Data"), "Status", "status");
                    var address = status == null ? 0 : ToInt(GameReflect.Read(status, "WorkPlaceAddressIdx", "workPlaceAddressIdx"), 0);
                    if (address <= 0)
                    {
                        continue;
                    }

                    var layer = DescribeKey(GameReflect.Read(status, "WorkPlaceAddressLayer", "workPlaceAddressLayer"));
                    var match = "未匹配";

                    foreach (var data in GameReflect.Enumerate(list))
                    {
                        var baseIdx = ToInt(GameReflect.Read(data, "BaseIdx", "baseIdx"), 0);
                        var model = GameReflect.Read(data, "ModelData", "modelData");
                        var modelIdx = model == null ? 0 : ToInt(GameReflect.Read(model, "Idx", "idx"), 0);

                        if (baseIdx == address || modelIdx == address)
                        {
                            match = ResolveObjectName(data, paramNames) ?? "(无名)";
                            break;
                        }
                    }

                    Plugin.Logger?.LogInfo("[diag] 村民 " + ReadName(villager) + " layer=" + layer + " addr=" + address + " 匹配=" + match);
                    compared++;
                }

                // 特性来源对照：Attributes 原始值 + 可能承载“性格”的字段
                var attrShown = 0;
                foreach (var villager in villagers)
                {
                    if (attrShown >= 5)
                    {
                        break;
                    }

                    var status = GameReflect.Read(GameReflect.Read(villager, "data", "Data"), "Status", "status");
                    if (status == null)
                    {
                        continue;
                    }

                    var attributes = string.Join(",", GameReflect.Enumerate(GameReflect.Read(status, "Attributes", "attributes")).Select(item => item?.ToString()));
                    var fixedAi = string.Join(",", GameReflect.Enumerate(GameReflect.Read(status, "FixedAIActions", "fixedAIActions")).Select(item => item?.ToString()));
                    var npcTalk = DescribeKey(GameReflect.Read(status, "NpcTalkFlag", "npcTalkFlag"));

                    Plugin.Logger?.LogInfo("[diag] 特性对照 " + ReadName(villager) + ": Attributes=[" + attributes + "] FixedAI=[" + fixedAi + "] NpcTalk=" + npcTalk);
                    attrShown++;
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[diag] 工作地点诊断异常: " + (ex.InnerException ?? ex).Message);
            }
        }

        // 统计全部村民的特性出现次数，确认哪些枚举真的会被分配给村民
        static void DumpAttributeFrequency()
        {
            // 特性 key -> 出现该特性的村民人数
            var counter = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var villagers = FindVillagers();

            foreach (var villager in villagers)
            {
                // 特性挂在 data.Status 上
                var data = GameReflect.Read(villager, "data");
                var status = data == null ? null : GameReflect.Read(data, "Status", "status");

                foreach (var key in ReadAttributes(villager, status))
                {
                    // 累计每个特性的出现次数
                    counter[key] = counter.TryGetValue(key, out var count) ? count + 1 : 1;
                }
            }

            // 按出现次数降序拼接，便于一眼看出高频特性
            var parts = counter
                .OrderByDescending(pair => pair.Value)
                .Select(pair => pair.Key.Replace("Attribute_", "") + "=" + pair.Value);

            Plugin.Logger?.LogInfo("[diag] 特性出现次数(" + villagers.Count + "人): " + string.Join(", ", parts));

            // 单独列出未在截图里出现过的天赋类，确认是否真实存在
            Plugin.Logger?.LogInfo("[diag] 天赋核对: SwordTalent=" + Count(counter, "Attribute_SwordTalent")
                + " BowTalent=" + Count(counter, "Attribute_BowTalent")
                + " MagicTalent=" + Count(counter, "Attribute_MagicTalent")
                + " | Weak=" + Count(counter, "Attribute_Weak")
                + " Hungry=" + Count(counter, "Attribute_Hungry")
                + " Faithful=" + Count(counter, "Attribute_Faithful")
                + " LikeClean=" + Count(counter, "Attribute_LikeClean"));
        }

        // 取某个特性的出现次数，没有则为 0
        static int Count(Dictionary<string, int> counter, string key)
        {
            return counter.TryGetValue(key, out var value) ? value : 0;
        }

        // 诊断：把村民相关类型的成员签名写进日志
        public static void RunDiagnostics()
        {
            // 统计全部村民的特性，确认天赋类枚举是否真实出现
            DumpAttributeFrequency();

            // 工作地点映射 + 特性来源对照
            DumpWorkplaceDiagnostics();

            GameReflect.DumpType(VillagerType, "CharaVillager");
            GameReflect.DumpType(VillagerWorkType, "CharaVillagerWork");
            GameReflect.DumpType(GameReflect.FindType("Game.CharaAttribute", "CharaAttribute"), "CharaAttribute");
            GameReflect.DumpType(GameReflect.FindType("Game.CharaHat", "CharaHat"), "CharaHat");
            GameReflect.DumpType(GameReflect.FindType("Game.WorkParam", "WorkParam"), "WorkParam");
            GameReflect.DumpType(GameReflect.FindType("Game.VillagerWorkParam", "VillagerWorkParam"), "VillagerWorkParam");

            // 容器相关类型诊断
            GameReflect.DumpType(GameReflect.FindType("Game.field.StorageBoxLink"), "StorageBoxLink");
            GameReflect.DumpType(GameReflect.FindType("Game.ItemInvntory"), "ItemInvntory");
            GameReflect.DumpType(GameReflect.FindType("Game.ItemManager"), "ItemManager");
            GameReflect.DumpType(GameReflect.FindType("Game.GameData"), "GameData");

            // 只读探测参数表条目，便于核对工作键命名
            ProbeParamTable("Game.WorkParam", "WorkParam");
            ProbeParamTable("Game.VillagerWorkParam", "VillagerWorkParam");

            // 诊断 FindObjectsOfType 是否正常工作
            if (VillagerType != null)
            {
                Plugin.Logger?.LogInfo("[diag] 开始诊断 FindObjectsOfType...");

                // 列出 UnityEngine.Object 的所有 Find/Get 静态方法
                Plugin.Logger?.LogInfo("[diag] UnityEngine.Object 的 Find/Get 静态方法：");
                foreach (var method in typeof(UnityEngine.Object).GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (method.Name.Contains("Find") || method.Name.Contains("Get"))
                    {
                        var parameters = string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name));
                        Plugin.Logger?.LogInfo("[diag]   " + method.Name + "(" + parameters + ")");
                    }
                }

                // 测试 FindObjectsByType (Unity 6000)
                var findByTypeMethods = typeof(UnityEngine.Object).GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .Where(m => m.Name == "FindObjectsByType")
                    .ToArray();

                if (findByTypeMethods.Length > 0)
                {
                    Plugin.Logger?.LogInfo("[diag] 找到 FindObjectsByType，重载数=" + findByTypeMethods.Length);
                    foreach (var method in findByTypeMethods)
                    {
                        var parameters = string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name));
                        Plugin.Logger?.LogInfo("[diag]   " + method.Name + "(" + parameters + ")");
                    }
                }
                else
                {
                    Plugin.Logger?.LogWarning("[diag] FindObjectsByType 方法未找到");
                }

                // 测试非泛型版本 FindObjectsOfType
                try
                {
                    var nonGeneric = typeof(UnityEngine.Object)
                        .GetMethod("FindObjectsOfType",
                            BindingFlags.Public | BindingFlags.Static,
                            null,
                            new[] { typeof(Type) },
                            null);

                    if (nonGeneric != null)
                    {
                        var array = nonGeneric.Invoke(null, new object[] { VillagerType }) as Array;
                        Plugin.Logger?.LogInfo("[diag] FindObjectsOfType(Type) 返回 " + (array == null ? "null" : array.Length + " 个"));
                    }
                    else
                    {
                        Plugin.Logger?.LogWarning("[diag] FindObjectsOfType(Type) 方法未找到");
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Logger?.LogWarning("[diag] FindObjectsOfType(Type) 异常: " + (ex.InnerException ?? ex).Message);
                }

                // 测试 FindObjectsOfTypeAll
                try
                {
                    var nonGeneric = typeof(Resources)
                        .GetMethod("FindObjectsOfTypeAll",
                            BindingFlags.Public | BindingFlags.Static,
                            null,
                            new[] { typeof(Type) },
                            null);

                    if (nonGeneric != null)
                    {
                        var array = nonGeneric.Invoke(null, new object[] { VillagerType }) as Array;
                        Plugin.Logger?.LogInfo("[diag] FindObjectsOfTypeAll(Type) 返回 " + (array == null ? "null" : array.Length + " 个"));
                    }
                    else
                    {
                        Plugin.Logger?.LogWarning("[diag] FindObjectsOfTypeAll(Type) 方法未找到");
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Logger?.LogWarning("[diag] FindObjectsOfTypeAll(Type) 异常: " + (ex.InnerException ?? ex).Message);
                }
            }

            // 诊断 ECS 世界（Unity DOTS）
            Plugin.Logger?.LogInfo("[diag] 开始诊断 ECS 世界...");
            try
            {
                // 查找 Unity.Entities.World 类型
                var worldType = GameReflect.FindType("Unity.Entities.World", "Unity.Entities.World");
                if (worldType != null)
                {
                    Plugin.Logger?.LogInfo("[diag] 找到 Unity.Entities.World 类型");

                    // 获取 DefaultGameObjectInjectionWorld 属性
                    var defaultWorldProp = worldType.GetProperty("DefaultGameObjectInjectionWorld", BindingFlags.Public | BindingFlags.Static);
                    if (defaultWorldProp != null)
                    {
                        var world = defaultWorldProp.GetValue(null);
                        if (world != null)
                        {
                            Plugin.Logger?.LogInfo("[diag] 获取到默认 ECS 世界");

                            // 获取 EntityManager
                            var entityManagerProp = worldType.GetProperty("EntityManager");
                            if (entityManagerProp != null)
                            {
                                var entityManager = entityManagerProp.GetValue(world);
                                if (entityManager != null)
                                {
                                    Plugin.Logger?.LogInfo("[diag] 获取到 EntityManager，类型=" + entityManager.GetType().FullName);

                                    // 列出 EntityManager 的所有公共属性
                                    Plugin.Logger?.LogInfo("[diag] EntityManager 属性列表：");
                                    foreach (var prop in entityManager.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                                    {
                                        try
                                        {
                                            var value = prop.GetValue(entityManager);
                                            Plugin.Logger?.LogInfo("[diag]   " + prop.Name + " = " + (value?.ToString() ?? "null"));
                                        }
                                        catch (Exception ex)
                                        {
                                            Plugin.Logger?.LogWarning("[diag]   " + prop.Name + " 读取失败: " + ex.Message);
                                        }
                                    }

                                    // 列出 EntityManager 的所有公共方法（包括泛型和非泛型）
                                    Plugin.Logger?.LogInfo("[diag] EntityManager 方法列表（全部）：");
                                    foreach (var method in entityManager.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance))
                                    {
                                        var parameters = string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name));
                                        var genericInfo = method.IsGenericMethod ? "<" + string.Join(",", method.GetGenericArguments().Select(a => a.Name)) + ">" : "";
                                        Plugin.Logger?.LogInfo("[diag]   " + method.Name + genericInfo + "(" + parameters + ")");
                                    }
                                }
                                else
                                {
                                    Plugin.Logger?.LogWarning("[diag] EntityManager 为 null");
                                }
                            }
                            else
                            {
                                Plugin.Logger?.LogWarning("[diag] EntityManager 属性未找到");
                            }
                        }
                        else
                        {
                            Plugin.Logger?.LogWarning("[diag] 默认 ECS 世界为 null");
                        }
                    }
                    else
                    {
                        Plugin.Logger?.LogWarning("[diag] DefaultGameObjectInjectionWorld 属性未找到");
                    }
                }
                else
                {
                    Plugin.Logger?.LogWarning("[diag] Unity.Entities.World 类型未找到（可能不是 DOTS 游戏）");
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[diag] ECS 诊断异常: " + (ex.InnerException ?? ex).Message);
            }

            // 诊断 Unity.Entities 命名空间下的所有类型
            Plugin.Logger?.LogInfo("[diag] 开始诊断 Unity.Entities 类型...");
            try
            {
                var assemblies = AppDomain.CurrentDomain.GetAssemblies();
                foreach (var assembly in assemblies)
                {
                    if (assembly.FullName.Contains("Unity.Entities") || assembly.FullName.Contains("Unity.Entities."))
                    {
                        Plugin.Logger?.LogInfo("[diag] 找到程序集: " + assembly.FullName);

                        try
                        {
                            var types = assembly.GetTypes();
                            var entityTypes = types.Where(t => t.Namespace != null && t.Namespace.StartsWith("Unity.Entities")).ToArray();

                            Plugin.Logger?.LogInfo("[diag] Unity.Entities 类型数量 = " + entityTypes.Length);

                            // 列出关键类型
                            var keyTypes = entityTypes.Where(t =>
                                t.Name.Contains("Query") ||
                                t.Name.Contains("Entity") ||
                                t.Name.Contains("World") ||
                                t.Name.Contains("Manager") ||
                                t.Name.Contains("Builder")
                            ).Take(50).ToArray();

                            foreach (var type in keyTypes)
                            {
                                Plugin.Logger?.LogInfo("[diag]   " + type.FullName);
                            }
                        }
                        catch (Exception ex)
                        {
                            Plugin.Logger?.LogWarning("[diag] 读取程序集类型失败: " + ex.Message);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[diag] Unity.Entities 类型诊断异常: " + ex.Message);
            }

            // 诊断 GameData 单例（游戏可能有自己的村民管理系统）
            Plugin.Logger?.LogInfo("[diag] 开始诊断 GameData...");
            try
            {
                var gameDataType = GameReflect.FindType("Game.GameData", "Game.GameData");
                if (gameDataType != null)
                {
                    // 列出 GameData 的所有静态成员（找单例）
                    Plugin.Logger?.LogInfo("[diag] GameData 静态成员列表：");
                    var staticFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                    foreach (var prop in gameDataType.GetProperties(staticFlags))
                    {
                        try
                        {
                            var value = prop.GetValue(null);
                            Plugin.Logger?.LogInfo("[diag]   prop " + prop.Name + " = " + (value?.ToString() ?? "null"));
                        }
                        catch (Exception ex)
                        {
                            Plugin.Logger?.LogWarning("[diag]   prop " + prop.Name + " 读取失败: " + ex.Message);
                        }
                    }
                    foreach (var field in gameDataType.GetFields(staticFlags))
                    {
                        try
                        {
                            var value = field.GetValue(null);
                            Plugin.Logger?.LogInfo("[diag]   field " + field.Name + " = " + (value?.ToString() ?? "null"));
                        }
                        catch (Exception ex)
                        {
                            Plugin.Logger?.LogWarning("[diag]   field " + field.Name + " 读取失败: " + ex.Message);
                        }
                    }

                    var gameData = GetSingleton(gameDataType);
                    if (gameData != null)
                    {
                        Plugin.Logger?.LogInfo("[diag] 获取到 GameData 单例");

                        // 列出 GameData 的所有公共属性（找村民列表）
                        Plugin.Logger?.LogInfo("[diag] GameData 属性列表（包含 villager/chara/list）：");
                        foreach (var prop in gameDataType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                        {
                            if (prop.Name.ToLower().Contains("villager") || prop.Name.ToLower().Contains("chara") || prop.Name.ToLower().Contains("list"))
                            {
                                try
                                {
                                    var value = prop.GetValue(gameData);
                                    Plugin.Logger?.LogInfo("[diag]   " + prop.Name + " = " + (value?.ToString() ?? "null"));
                                }
                                catch (Exception ex)
                                {
                                    Plugin.Logger?.LogWarning("[diag]   " + prop.Name + " 读取失败: " + ex.Message);
                                }
                            }
                        }
                    }
                    else
                    {
                        Plugin.Logger?.LogWarning("[diag] GameData 单例未找到");
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[diag] GameData 诊断异常: " + (ex.InnerException ?? ex).Message);
            }

            // 诊断游戏现有的村民管理系统
            Plugin.Logger?.LogInfo("[diag] 开始诊断村民管理系统...");
            try
            {
                // 可能的村民管理器类型名
                var managerTypeNames = new[]
                {
                    "Game.VillagerManager", "Game.VillagerManager",
                    "Game.CharaManager", "Game.CharaManager",
                    "Game.CharaManagerLate", "Game.CharaManagerLate",
                    "Game.VillagerSystem", "Game.VillagerSystem",
                    "Game.CharaSystem", "Game.CharaSystem",
                    "Game.VillagerService", "Game.VillagerService",
                    "Game.CharaService", "Game.CharaService",
                    "Game.VillagerController", "Game.VillagerController",
                    "Game.CharaController", "Game.CharaController",
                    "Game.VillagerData", "Game.VillagerData",
                    "Game.CharaData", "Game.CharaData",
                    "Game.VillagerList", "Game.VillagerList",
                    "Game.CharaList", "Game.CharaList",
                    "Game.VillagerCollection", "Game.VillagerCollection",
                    "Game.CharaCollection", "Game.CharaCollection"
                };

                foreach (var typeName in managerTypeNames)
                {
                    var managerType = GameReflect.FindType(typeName, typeName.Replace("Game.", ""));
                    if (managerType != null)
                    {
                        Plugin.Logger?.LogInfo("[diag] 找到类型: " + managerType.FullName);

                        // 列出所有静态成员（找单例）
                        var staticFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                        Plugin.Logger?.LogInfo("[diag]   静态成员列表：");
                        foreach (var prop in managerType.GetProperties(staticFlags))
                        {
                            try
                            {
                                var value = prop.GetValue(null);
                                Plugin.Logger?.LogInfo("[diag]     prop " + prop.Name + " = " + (value?.ToString() ?? "null"));
                            }
                            catch (Exception ex)
                            {
                                Plugin.Logger?.LogWarning("[diag]     prop " + prop.Name + " 读取失败: " + ex.Message);
                            }
                        }
                        foreach (var field in managerType.GetFields(staticFlags))
                        {
                            try
                            {
                                var value = field.GetValue(null);
                                Plugin.Logger?.LogInfo("[diag]     field " + field.Name + " = " + (value?.ToString() ?? "null"));
                            }
                            catch (Exception ex)
                            {
                                Plugin.Logger?.LogWarning("[diag]     field " + field.Name + " 读取失败: " + ex.Message);
                            }
                        }

                        // 尝试获取单例
                        var instance = GetSingleton(managerType);
                        if (instance != null)
                        {
                            Plugin.Logger?.LogInfo("[diag]   获取到单例");

                            // 列出所有公共属性（找村民列表）
                            foreach (var prop in managerType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                            {
                                if (prop.Name.ToLower().Contains("villager") || prop.Name.ToLower().Contains("chara") || prop.Name.ToLower().Contains("list"))
                                {
                                    try
                                    {
                                        var value = prop.GetValue(instance);
                                        Plugin.Logger?.LogInfo("[diag]   prop " + prop.Name + " = " + (value?.ToString() ?? "null"));
                                    }
                                    catch (Exception ex)
                                    {
                                        Plugin.Logger?.LogWarning("[diag]   prop " + prop.Name + " 读取失败: " + ex.Message);
                                    }
                                }
                            }
                        }
                        else
                        {
                            Plugin.Logger?.LogWarning("[diag]   单例未找到");
                        }
                    }
                }

                // 列出所有 Game 命名空间下的类型（找可能的管理器）
                Plugin.Logger?.LogInfo("[diag] 列出所有 Game 命名空间下的类型（包含 Manager/System/Service）：");
                var assemblies = AppDomain.CurrentDomain.GetAssemblies();
                foreach (var assembly in assemblies)
                {
                    if (assembly.FullName.Contains("Assembly-CSharp"))
                    {
                        try
                        {
                            var types = assembly.GetTypes();
                            var gameTypes = types.Where(t =>
                                t.Namespace != null && t.Namespace.StartsWith("Game") &&
                                (t.Name.Contains("Manager") || t.Name.Contains("System") || t.Name.Contains("Service") || t.Name.Contains("Villager") || t.Name.Contains("Chara"))
                            ).Take(100).ToArray();

                            foreach (var type in gameTypes)
                            {
                                Plugin.Logger?.LogInfo("[diag]   " + type.FullName);
                            }
                        }
                        catch (Exception ex)
                        {
                            Plugin.Logger?.LogWarning("[diag] 读取程序集类型失败: " + ex.Message);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[diag] 村民管理系统诊断异常: " + (ex.InnerException ?? ex).Message);
            }

            // 把当前扫描结果也写出来，方便核对
            var list = Scan(Plugin.Settings);
            Plugin.Logger?.LogInfo("[diag] 扫描到村民数量 = " + list.Count);
            // 输出全部村民，避免只看到前 10 人导致数据缺口
            foreach (var snap in list)
            {
                Plugin.Logger?.LogInfo("[diag] " + snap.Name
                    + " | 工作=" + (snap.CurrentWorkKey ?? "-")
                    + " | 帽子=" + (snap.CurrentHatKey ?? "-")
                    // 特性按 key(中文) 输出，便于与游戏内文案对照
                    + " | 特性=" + string.Join(",", snap.Attributes.Select(AttributeNames.Label))
                    + " | 建议=" + (snap.Suggested == null ? "-" : snap.Suggested.Id));
            }
        }

        // 只读探测参数表：枚举容器成员并打印前若干条键名
        static void ProbeParamTable(string typeName, string label)
        {
            var type = GameReflect.FindType(typeName);
            if (type == null)
            {
                Plugin.Logger?.LogWarning("[diag] " + label + " 类型未找到");
                return;
            }

            // 参数表通常挂在单例上
            var instance = GetSingleton(type);
            if (instance == null)
            {
                Plugin.Logger?.LogWarning("[diag] " + label + " 单例未找到，可能是静态表或挂在管理器中");
                return;
            }

            // 依次尝试常见的表成员名
            var table = GameReflect.Read(instance,
                "paramList", "ParamList", "paramArray", "ParamArray", "dataList", "DataList",
                "items", "Items", "list", "List", "array", "Array", "table", "Table");

            if (table == null)
            {
                Plugin.Logger?.LogWarning("[diag] " + label + " 未找到可枚举的表成员");
                return;
            }

            var count = 0;
            var samples = new List<string>();
            foreach (var item in GameReflect.Enumerate(table))
            {
                count++;
                if (samples.Count < 8)
                {
                    // 逐条尝试常见主键字段
                    var key = GameReflect.Read(item, "id", "Id", "ID", "no", "No", "objectId", "ObjectId", "workType", "WorkType");
                    samples.Add(GameReflect.Describe(key) ?? "?");
                }
            }

            Plugin.Logger?.LogInfo("[diag] " + label + " 条目数=" + count + " 样例=" + string.Join(",", samples));
        }
    }
}

