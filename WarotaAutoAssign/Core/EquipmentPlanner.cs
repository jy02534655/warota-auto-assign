using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace WarotaAutoAssign.Core
{
    // 装备需求的来源
    internal enum GearSource
    {
        // 岗位绑定帽
        Job,
        // 村民帽子偏好
        Preference,
        // 手动锁定帽（只报告，不自动改）
        Locked
    }

    // 目标装备的可靠性
    internal enum GearReliability
    {
        // 帽型映射可靠，可自动执行
        Reliable,
        // 多个岗位共用同一帽型（如采矿/瞭望/弩炮共用 Hunter），默认不自动执行
        Reused,
        // 帽型没有枚举映射（如渔业帽），无法解析成可穿戴帽型
        NoMapping,
        // 未读到 itemId，无法安全换帽
        NoItemId,
        // 锁定帽，换帽跳过
        Locked
    }

    // 一条装备需求：谁、要什么、为什么
    internal sealed class GearDemand
    {
        // 需求村民
        public VillagerSnapshot Villager;

        // 规则里的原始帽子键
        public string HatKey;

        // 归一化帽型（HatTypes 枚举名）
        public string HatType;

        // 帽子 itemId，0 表示没读到
        public int ItemId;

        // 需求来源
        public GearSource Source;

        // 目标可靠性
        public GearReliability Reliability;

        // 岗位档位：1 高档、2 中档、3 低档、0 不参与
        public int Tier;

        // 岗位适配分（RuleEngine 现状分数，P0 不参与装备决策）
        public int JobScore;

        // 装备适配分（P0 恒为 0，仅预留）
        public int GearScore;

        // 岗位展示名，便于核对争用
        public string JobDisplay;

        // 当前是否已经戴着目标帽型（满足需求，不需要动作）
        public bool Satisfied;

        // 需求说明
        public string Reason;
    }

    // 一件可用的装备供给
    internal sealed class GearSupply
    {
        // 物品 id，0 表示未知
        public int ItemId;

        // 归一化帽型
        public string HatType;

        // 可用数量
        public int Count;

        // 位置：背包 / 佩戴
        public string Location;

        // 佩戴者（背包供给为 null）
        public VillagerSnapshot Owner;

        // 是否可回收（计划换帽后可释放）
        public bool Reclaimable;

        // 展示文本
        public string Label;
    }

    // 一条执行建议：把哪件给谁、从哪来
    internal sealed class GearAssignment
    {
        // 接收者
        public VillagerSnapshot Villager;

        // 目标帽子的原始键
        public string HatKey;

        // 归一化帽型
        public string HatType;

        // 帽子 itemId，0 表示未知
        public int ItemId;

        // 来源说明：背包 / 回收：村民名
        public string From;

        // 需求来源
        public GearSource Source;

        // 可靠性
        public GearReliability Reliability;

        // 回收来源的捐赠者；背包来源为 null
        public VillagerSnapshot Donor;
    }

    // 一个帽型的缺口与制作建议（原 HatNeedEntry 扩展）
    internal sealed class GearShortage
    {
        // 归一化后的帽型（HatTypes 枚举名）
        public string HatType;

        // 规则里的原始帽子键
        public string HatKey;

        // 显示名（优先本地化物品名）
        public string HatLabel;

        // 帽子对应的游戏 itemId，0 表示没读取到
        public int ItemId;

        // 需要这顶帽子的村民人数（只统计“当前帽型不等于目标”的人）
        public int Need;

        // 计划已分配数量（背包 + 回收）
        public int Assigned;

        // 背包可用数量
        public int OwnedBackpack;

        // 计划回收数量（从别人头上释放并给到本帽型）
        public int Reclaimable;

        // 全图拥有数量（背包 + 所有佩戴）
        public int OwnedAll;

        // 兼容导出：等同于 OwnedAll
        public int Owned;

        // 缺口 = Need - 背包 - 回收
        public int Missing;

        // 该帽型涉及的最高岗位档位（数字越小越优先，0 表示无岗位）
        public int Tier;

        // 需要该帽型的村民名，便于核对
        public readonly List<string> Villagers = new List<string>();

        // 受影响村民（含岗位说明）
        public readonly List<string> AffectedVillagers = new List<string>();

        // 需求来源汇总：岗位绑定 / 村民偏好 / 手动锁定
        public string Sources;

        // 可靠性汇总：可靠 / 复用 / 无映射 / 无 itemId / 锁定
        public string Reliability;

        // 计划状态：可满足 / 需回收 / 缺货 / 锁定缺货 / 不可靠
        public string PlanState;

        // 该物品是否已在制作解锁列表里
        public bool CraftUnlocked;

        // 是否读到了制作配方
        public bool RecipeKnown;

        // 材料是否足够（仅 RecipeKnown 时有意义）
        public bool MaterialEnough;

        // 材料校验明细（缺什么）
        public readonly List<string> MaterialNotes = new List<string>();

        // 面板上展示的建议文本
        public string Advice;

        // 类别：攻 / 防 / 魔 / 工作（来自帽子偏好配置）
        public string Category;

        // 物品说明文本，读不到时为 null
        public string Description;
    }

    // 一次装备规划的结果：缺口页与一键换装都消费这一份计划
    internal sealed class EquipmentPlan
    {
        // 全部需求
        public readonly List<GearDemand> Demands = new List<GearDemand>();

        // 全部供给（背包 + 佩戴）
        public readonly List<GearSupply> Supplies = new List<GearSupply>();

        // 执行建议
        public readonly List<GearAssignment> Assignments = new List<GearAssignment>();

        // 按帽型聚合的缺口（也是面板条目）
        public readonly List<GearShortage> Entries = new List<GearShortage>();

        // 冲突说明（同帽争用等）
        public readonly List<string> Conflicts = new List<string>();

        // 缺口条目别名，语义更清楚的对外名字
        public List<GearShortage> Shortages { get { return Entries; } }

        // 总缺口数量
        public int TotalMissing;

        // 面板摘要（一行文本）
        public string Summary = "装备缺口：统计中…";

        // 库存是否读取成功
        public bool InventoryKnown;

        // 制作解锁表是否读取成功
        public bool CraftKnown;

        // 计划换帽人数（等于 Assignments.Count）
        public int EquipCount;

        // 计划摘帽人数（回收来源的捐赠者数量）
        public int ReleaseCount;

        // 预览文本：一次规划的结果，供二次确认展示
        public string PreviewText()
        {
            if (EquipCount == 0)
            {
                return "预览：没有可执行的换帽项（缺口 " + TotalMissing + " 顶，详见装备清单）";
            }

            var fromBag = Assignments.Count(a => a.Donor == null);
            var fromRelease = Assignments.Count(a => a.Donor != null);
            return "预览：换帽 " + EquipCount + " 人（背包 " + fromBag + " / 回收 " + fromRelease + "）"
                + "，先摘 " + ReleaseCount + " 顶；缺口 " + TotalMissing + " 顶";
        }
    }

    // 装备规划：一次规划 → 预检提示 → 批量执行 → 回读/回滚
    // P0 只做帽子；衣物/鞋/饰品/武器后续用同一 Slot 模型扩展
    internal static class EquipmentPlanner
    {
        // 帽型枚举里代表“没有帽子”的值
        static readonly string[] EmptyHats = { "None", "Clear", "", null };

        // 计算装备缺口与执行计划
        // 缺口页与一键换装都调用这里，避免“提示的缺口”和“实际会换什么”对不上
        public static EquipmentPlan Compute(JobBoard board, RuleConfig config = null)
        {
            var plan = new EquipmentPlan();
            if (board == null)
            {
                plan.Summary = "装备缺口：无数据";
                return plan;
            }

            // 岗位键 -> 岗位，便于按村民当前岗位取绑定帽
            var slotByKey = new Dictionary<string, JobSlot>(StringComparer.OrdinalIgnoreCase);
            foreach (var slot in board.Slots)
            {
                if (!string.IsNullOrEmpty(slot.Key))
                {
                    slotByKey[slot.Key] = slot;
                }
            }

            // 帽型 -> itemId，用于把枚举名换算成可穿戴的物品
            var hatItemByType = BuildHatItemMap(config);

            // 帽型 -> 使用它的规则 id 集合：多于一个即视为“复用帽”
            var ruleIdsByType = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var slot in board.Slots)
            {
                var hatKeyOfRule = slot.Rule == null ? null : slot.Rule.Hat;
                if (string.IsNullOrEmpty(hatKeyOfRule))
                {
                    continue;
                }

                var type = TypeOf(hatKeyOfRule);
                if (string.IsNullOrEmpty(type))
                {
                    continue;
                }

                if (!ruleIdsByType.TryGetValue(type, out var ids))
                {
                    ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    ruleIdsByType[type] = ids;
                }

                ids.Add(string.IsNullOrEmpty(slot.RuleId) ? (slot.Rule.Id ?? slot.Display) : slot.RuleId);
            }

            // 背包快照（只含背包，不含佩戴）
            var backpackById = VillagerScanner.SnapshotInventory();

            // 容器快照（只用于“全图拥有”提示，P0 不自动开箱）
            var containerById = SnapshotContainerItems();

            // 库存（背包 + 佩戴），失败时只影响“全图拥有”和 Known 标记
            var inventory = VillagerScanner.GetInventory();
            plan.InventoryKnown = inventory != null && inventory.Known;

            // 佩戴统计
            var wornByType = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var villager in board.Villagers)
            {
                var type = CurrentHatType(villager);
                if (IsEmptyHat(type))
                {
                    continue;
                }

                wornByType.TryGetValue(type, out var old);
                wornByType[type] = old + 1;
            }

            // 1) 需求解析：锁定 > 岗位 > 偏好（偏好覆盖岗位由配置开关控制，P0 默认不覆盖）
            foreach (var villager in board.Villagers)
            {
                var demand = ResolveDemand(villager, slotByKey, config, ruleIdsByType);
                if (demand == null)
                {
                    continue;
                }

                // 当前帽型已经等于目标，需求视为满足，不参与分配
                demand.Satisfied = string.Equals(CurrentHatType(villager), demand.HatType, StringComparison.OrdinalIgnoreCase);
                plan.Demands.Add(demand);
            }

            // 2) 供给池：背包按 itemId 计数；佩戴按帽型记录，便于回收
            foreach (var pair in backpackById)
            {
                if (pair.Value <= 0)
                {
                    continue;
                }

                var type = TypeOfItemId(hatItemByType, pair.Key);
                plan.Supplies.Add(new GearSupply
                {
                    ItemId = pair.Key,
                    HatType = type,
                    Count = pair.Value,
                    Location = "背包",
                    Label = ContainerScanner.ResolveItemName(pair.Key)
                });
            }

            foreach (var villager in board.Villagers)
            {
                var type = CurrentHatType(villager);
                if (IsEmptyHat(type))
                {
                    continue;
                }

                plan.Supplies.Add(new GearSupply
                {
                    ItemId = VillagerScanner.ResolveHatItemId(villager.CurrentHatKey),
                    HatType = type,
                    Count = 1,
                    Location = "佩戴",
                    Owner = villager,
                    Label = villager.Name + " 佩戴"
                });
            }

            // 3) 两阶段分配：先背包，再回收池
            Allocate(plan, backpackById);

            // 4) 缺口聚合与制作建议
            var unlocked = TryReadCraftUnlocked(out var craftError);
            plan.CraftKnown = unlocked != null;
            BuildShortages(plan, config, unlocked, backpackById, containerById, wornByType);
            plan.TotalMissing = plan.Entries.Sum(e => e.Missing);

            plan.EquipCount = plan.Assignments.Count;
            plan.ReleaseCount = plan.Assignments.Where(a => a.Donor != null).Select(a => a.Donor).Distinct().Count();
            plan.Summary = BuildSummary(plan, craftError);
            return plan;
        }

        // 解析单个村民的目标装备；岗位与偏好都不存在时返回 null
        static GearDemand ResolveDemand(
            VillagerSnapshot villager,
            Dictionary<string, JobSlot> slotByKey,
            RuleConfig config,
            Dictionary<string, HashSet<string>> ruleIdsByType)
        {
            if (villager == null)
            {
                return null;
            }

            // 手动锁定帽优先级最高；锁定后不自动换帽
            var lockedKey = config == null ? null : config.LockedHatOf(villager.Name);
            if (!string.IsNullOrEmpty(lockedKey))
            {
                return BuildDemand(villager, lockedKey, GearSource.Locked, GearReliability.Locked, null, "锁定帽（换帽跳过）");
            }

            JobSlot slot = null;
            if (!string.IsNullOrEmpty(villager.CurrentWorkLayer) && villager.CurrentWorkAddr > 0)
            {
                slotByKey.TryGetValue(villager.CurrentWorkLayer + ":" + villager.CurrentWorkAddr, out slot);
            }

            var jobHat = slot == null || slot.Rule == null ? null : slot.Rule.Hat;

            // 偏好覆盖岗位：P0 默认关闭，保持现规则（岗位帽优先）
            if (!string.IsNullOrEmpty(villager.HatPreference))
            {
                if (string.IsNullOrEmpty(jobHat))
                {
                    return BuildDemand(villager, villager.HatPreference, GearSource.Preference, ResolveReliability(null, villager.HatPreference, ruleIdsByType), slot, "村民偏好");
                }
            }

            if (!string.IsNullOrEmpty(jobHat))
            {
                var reliability = ResolveReliability(slot.Rule, jobHat, ruleIdsByType);
                var reason = slot == null ? "岗位绑定帽" : "岗位绑定帽（" + slot.Display + "）";
                if (reliability == GearReliability.Reused)
                {
                    reason += "；复用帽";
                }
                else if (reliability == GearReliability.NoMapping)
                {
                    reason += "；无帽型映射";
                }
                else if (reliability == GearReliability.NoItemId)
                {
                    reason += "；未读到 itemId";
                }

                return BuildDemand(villager, jobHat, GearSource.Job, reliability, slot, reason);
            }

            if (!string.IsNullOrEmpty(villager.HatPreference))
            {
                return BuildDemand(villager, villager.HatPreference, GearSource.Preference, ResolveReliability(null, villager.HatPreference, ruleIdsByType), slot, "村民偏好");
            }

            return null;
        }

        // 组装一条需求
        static GearDemand BuildDemand(
            VillagerSnapshot villager,
            string hatKey,
            GearSource source,
            GearReliability reliability,
            JobSlot slot,
            string reason)
        {
            var type = TypeOf(hatKey);
            if (IsEmptyHat(type))
            {
                return null;
            }

            return new GearDemand
            {
                Villager = villager,
                HatKey = hatKey,
                HatType = type,
                ItemId = VillagerScanner.ResolveHatItemId(hatKey),
                Source = source,
                Reliability = reliability,
                Tier = slot == null ? 0 : JobBoard.TierOf(slot),
                JobScore = slot == null || slot.Rule == null ? 0 : RuleEngine.Score(villager, slot.Rule),
                GearScore = 0,
                JobDisplay = slot == null ? null : slot.Display,
                Reason = reason
            };
        }

        // 计算可靠性：无映射 > 无 itemId > 复用帽 > 可靠
        static GearReliability ResolveReliability(AssignRule rule, string hatKey, Dictionary<string, HashSet<string>> ruleIdsByType)
        {
            var type = TypeOf(hatKey);
            if (string.IsNullOrEmpty(type) || RuleConfig.HatTypeOf(hatKey) == null)
            {
                return GearReliability.NoMapping;
            }

            if (rule != null)
            {
                // 巡逻复用伐木/战斗帽，按规则显式标记
                if (string.Equals(rule.Id, "patrol", StringComparison.OrdinalIgnoreCase))
                {
                    return GearReliability.Reused;
                }
            }

            if (ruleIdsByType != null && ruleIdsByType.TryGetValue(type, out var ids) && ids.Count > 1)
            {
                // 帽型被多个岗位共用时按“复用”处理；
                // 唯一例外是与帽型同名的岗位（如 lumberjack 用 Lumberjack 帽），它才是这顶帽子的正主
                var isOwner = rule != null && string.Equals(rule.Id, type, StringComparison.OrdinalIgnoreCase);
                if (!isOwner)
                {
                    return GearReliability.Reused;
                }
            }

            if (VillagerScanner.ResolveHatItemId(hatKey) <= 0)
            {
                return GearReliability.NoItemId;
            }

            return GearReliability.Reliable;
        }

        // 两阶段分配：先背包，不足再从“计划换掉的当前帽”回收；仍不足记缺口
        static void Allocate(EquipmentPlan plan, Dictionary<int, int> backpackById)
        {
            var backpackLeft = new Dictionary<int, int>(backpackById);
            var assigned = new HashSet<VillagerSnapshot>();

            // 可执行需求：可靠、有 itemId、当前不等于目标
            var pending = new List<GearDemand>();
            foreach (var demand in plan.Demands)
            {
                if (demand.Satisfied || demand.Reliability != GearReliability.Reliable || demand.ItemId <= 0)
                {
                    continue;
                }

                pending.Add(demand);
            }

            // 全局分配顺序：档位 → 来源 → 岗位分 → 稳定 ID
            pending.Sort((a, b) =>
            {
                var cmp = TierRank(a.Tier).CompareTo(TierRank(b.Tier));
                if (cmp != 0)
                {
                    return cmp;
                }

                cmp = SourceRank(a.Source).CompareTo(SourceRank(b.Source));
                if (cmp != 0)
                {
                    return cmp;
                }

                cmp = b.JobScore.CompareTo(a.JobScore);
                if (cmp != 0)
                {
                    return cmp;
                }

                cmp = b.GearScore.CompareTo(a.GearScore);
                if (cmp != 0)
                {
                    return cmp;
                }

                return string.Compare(a.Villager == null ? "" : a.Villager.StableId, b.Villager == null ? "" : b.Villager.StableId, StringComparison.Ordinal);
            });

            // 阶段一：背包
            var still = new List<GearDemand>();
            foreach (var demand in pending)
            {
                backpackLeft.TryGetValue(demand.ItemId, out var left);
                if (left > 0)
                {
                    backpackLeft[demand.ItemId] = left - 1;
                    plan.Assignments.Add(new GearAssignment
                    {
                        Villager = demand.Villager,
                        HatKey = demand.HatKey,
                        HatType = demand.HatType,
                        ItemId = demand.ItemId,
                        From = "背包",
                        Source = demand.Source,
                        Reliability = demand.Reliability
                    });
                    assigned.Add(demand.Villager);
                    continue;
                }

                still.Add(demand);
            }

            // 阶段二：回收池。捐赠者必须是“自己已有新帽”的人，避免摘了帽无处补
            var donorUsed = new HashSet<VillagerSnapshot>();
            var progress = true;
            while (still.Count > 0 && progress)
            {
                progress = false;

                for (var i = still.Count - 1; i >= 0; i--)
                {
                    var demand = still[i];
                    var donor = FindDonor(demand, plan.Demands, assigned, donorUsed);
                    if (donor == null)
                    {
                        continue;
                    }

                    plan.Assignments.Add(new GearAssignment
                    {
                        Villager = demand.Villager,
                        HatKey = demand.HatKey,
                        HatType = demand.HatType,
                        ItemId = demand.ItemId,
                        From = "回收：" + donor.Name,
                        Source = demand.Source,
                        Reliability = demand.Reliability,
                        Donor = donor
                    });
                    assigned.Add(demand.Villager);
                    donorUsed.Add(donor);
                    MarkDonorSupply(plan, donor);
                    still.RemoveAt(i);
                    progress = true;
                }

                // 没有进展时尝试两两互换：A 的帽给 B，B 的帽给 A
                if (!progress && TrySwap(still, plan, assigned, donorUsed))
                {
                    progress = true;
                }
            }

            // 记录争用：同一帽型需求超过供给时给出提示
            var over = still
                .GroupBy(d => d.HatType, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 0)
                .Select(g => g.Key + "（" + g.Count() + " 人未分配）");
            foreach (var text in over)
            {
                plan.Conflicts.Add("供给不足：" + text);
            }
        }

        // 在已分配新帽的村民里找一个佩戴目标帽型的人当捐赠者
        static VillagerSnapshot FindDonor(GearDemand need, List<GearDemand> demands, HashSet<VillagerSnapshot> assigned, HashSet<VillagerSnapshot> donorUsed)
        {
            VillagerSnapshot best = null;
            foreach (var other in demands)
            {
                if (other.Villager == null || other.Villager == need.Villager)
                {
                    continue;
                }

                if (!assigned.Contains(other.Villager) || donorUsed.Contains(other.Villager))
                {
                    continue;
                }

                if (!WearsTarget(other.Villager, need))
                {
                    continue;
                }

                if (best == null || string.Compare(other.Villager.StableId ?? "", best.StableId ?? "", StringComparison.Ordinal) < 0)
                {
                    best = other.Villager;
                }
            }

            return best;
        }

        // 两两互换：尚未分配的两个村民互相满足对方
        static bool TrySwap(List<GearDemand> still, EquipmentPlan plan, HashSet<VillagerSnapshot> assigned, HashSet<VillagerSnapshot> donorUsed)
        {
            for (var i = 0; i < still.Count; i++)
            {
                for (var j = i + 1; j < still.Count; j++)
                {
                    var a = still[i];
                    var b = still[j];
                    if (!WearsTarget(a.Villager, b) || !WearsTarget(b.Villager, a))
                    {
                        continue;
                    }

                    plan.Assignments.Add(new GearAssignment
                    {
                        Villager = a.Villager,
                        HatKey = a.HatKey,
                        HatType = a.HatType,
                        ItemId = a.ItemId,
                        From = "回收：" + b.Villager.Name,
                        Source = a.Source,
                        Reliability = a.Reliability,
                        Donor = b.Villager
                    });
                    plan.Assignments.Add(new GearAssignment
                    {
                        Villager = b.Villager,
                        HatKey = b.HatKey,
                        HatType = b.HatType,
                        ItemId = b.ItemId,
                        From = "回收：" + a.Villager.Name,
                        Source = b.Source,
                        Reliability = b.Reliability,
                        Donor = a.Villager
                    });
                    assigned.Add(a.Villager);
                    assigned.Add(b.Villager);
                    donorUsed.Add(a.Villager);
                    donorUsed.Add(b.Villager);
                    MarkDonorSupply(plan, a.Villager);
                    MarkDonorSupply(plan, b.Villager);
                    still.RemoveAt(j);
                    still.RemoveAt(i);
                    return true;
                }
            }

            return false;
        }

        // 标记某位捐赠者的佩戴供给已被计划回收
        static void MarkDonorSupply(EquipmentPlan plan, VillagerSnapshot donor)
        {
            if (donor == null)
            {
                return;
            }

            foreach (var supply in plan.Supplies)
            {
                if (supply.Owner == donor)
                {
                    supply.Reclaimable = true;
                    return;
                }
            }
        }

        // 村民当前佩戴的是否满足需求（itemId 都已知时要求一致，未知时退回帽型比较）
        static bool WearsTarget(VillagerSnapshot villager, GearDemand demand)
        {
            if (villager == null || demand == null)
            {
                return false;
            }

            var type = CurrentHatType(villager);
            if (!string.Equals(type, demand.HatType, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var wornId = VillagerScanner.ResolveHatItemId(villager.CurrentHatKey);
            if (demand.ItemId > 0 && wornId > 0 && wornId != demand.ItemId)
            {
                return false;
            }

            return true;
        }

        // 按帽型聚合缺口，并把制作建议挂在条目上
        static void BuildShortages(
            EquipmentPlan plan,
            RuleConfig config,
            HashSet<int> unlocked,
            Dictionary<int, int> backpackById,
            Dictionary<int, int> containerById,
            Dictionary<string, int> wornByType)
        {
            var byType = new Dictionary<string, GearShortage>(StringComparer.OrdinalIgnoreCase);

            foreach (var demand in plan.Demands)
            {
                if (demand.Satisfied)
                {
                    continue;
                }

                if (!byType.TryGetValue(demand.HatType, out var entry))
                {
                    entry = new GearShortage
                    {
                        HatType = demand.HatType,
                        HatKey = demand.HatKey,
                        ItemId = demand.ItemId,
                        HatLabel = ResolveHatLabel(demand, config),
                        Category = ResolveCategory(config, demand.HatType),
                        Description = ResolveItemDescription(demand.ItemId),
                        Tier = demand.Tier
                    };
                    byType[demand.HatType] = entry;
                }

                entry.Need++;
                if (demand.Tier > 0 && (entry.Tier <= 0 || demand.Tier < entry.Tier))
                {
                    entry.Tier = demand.Tier;
                }

                if (demand.ItemId > 0 && entry.ItemId <= 0)
                {
                    entry.ItemId = demand.ItemId;
                }

                if (!string.IsNullOrEmpty(demand.Villager?.Name))
                {
                    entry.Villagers.Add(demand.Villager.Name);
                    entry.AffectedVillagers.Add(demand.Villager.Name
                        + (string.IsNullOrEmpty(demand.JobDisplay) ? "" : "（" + demand.JobDisplay + "）"));
                }
            }

            foreach (var entry in byType.Values)
            {
                // 背包可用
                if (entry.ItemId > 0)
                {
                    backpackById.TryGetValue(entry.ItemId, out var bag);
                    entry.OwnedBackpack = bag;
                }

                // 计划回收：从本帽型的捐赠者头上释放的数量
                entry.Reclaimable = plan.Assignments.Count(a => a.Donor != null
                    && string.Equals(a.HatType, entry.HatType, StringComparison.OrdinalIgnoreCase));

                // 已分配
                entry.Assigned = plan.Assignments.Count(a => string.Equals(a.HatType, entry.HatType, StringComparison.OrdinalIgnoreCase));

                // 全图拥有 = 背包 + 容器 + 佩戴（只用于提示，不参与自动执行）
                var inContainer = 0;
                if (entry.ItemId > 0)
                {
                    containerById.TryGetValue(entry.ItemId, out inContainer);
                }

                wornByType.TryGetValue(entry.HatType, out var wornCount);
                entry.OwnedAll = entry.OwnedBackpack + inContainer + wornCount;
                entry.Owned = entry.OwnedAll;
                entry.Missing = Math.Max(0, entry.Need - entry.OwnedBackpack - entry.Reclaimable);

                entry.Sources = DescribeSources(plan.Demands, entry.HatType);
                entry.Reliability = DescribeReliability(plan.Demands, entry.HatType);
                entry.PlanState = ResolvePlanState(plan, entry);
                FillCraft(entry, unlocked, backpackById);

                entry.Villagers.Sort(StringComparer.Ordinal);
                entry.AffectedVillagers.Sort(StringComparer.Ordinal);
                plan.Entries.Add(entry);
            }

            // 排序：档位 → 影响人数 → 缺口 → 已解锁 → 材料足够 → 帽型名
            plan.Entries.Sort((a, b) =>
            {
                var cmp = TierRank(a.Tier).CompareTo(TierRank(b.Tier));
                if (cmp != 0)
                {
                    return cmp;
                }

                cmp = b.Villagers.Count.CompareTo(a.Villagers.Count);
                if (cmp != 0)
                {
                    return cmp;
                }

                cmp = b.Missing.CompareTo(a.Missing);
                if (cmp != 0)
                {
                    return cmp;
                }

                cmp = (b.CraftUnlocked ? 1 : 0).CompareTo(a.CraftUnlocked ? 1 : 0);
                if (cmp != 0)
                {
                    return cmp;
                }

                cmp = (b.MaterialEnough ? 1 : 0).CompareTo(a.MaterialEnough ? 1 : 0);
                if (cmp != 0)
                {
                    return cmp;
                }

                return string.Compare(a.HatType, b.HatType, StringComparison.OrdinalIgnoreCase);
            });
        }

        // 计划状态
        static string ResolvePlanState(EquipmentPlan plan, GearShortage entry)
        {
            var demands = plan.Demands.Where(d => string.Equals(d.HatType, entry.HatType, StringComparison.OrdinalIgnoreCase)).ToList();

            if (demands.Count == 0)
            {
                return "可满足";
            }

            if (demands.All(d => d.Reliability == GearReliability.Locked))
            {
                return entry.Missing > 0 ? "锁定缺货" : "锁定帽（不自动）";
            }

            if (demands.Any(d => d.Reliability == GearReliability.NoMapping || d.Reliability == GearReliability.NoItemId))
            {
                return "不可靠（不自动）";
            }

            if (demands.Any(d => d.Reliability == GearReliability.Reused)
                && demands.All(d => d.Reliability != GearReliability.Reliable))
            {
                return "复用帽（不自动）";
            }

            if (entry.Missing > 0)
            {
                return "缺货";
            }

            var fromRelease = plan.Assignments.Any(a => a.Donor != null
                && string.Equals(a.HatType, entry.HatType, StringComparison.OrdinalIgnoreCase));
            return fromRelease ? "需回收" : "可满足";
        }

        // 需求来源汇总
        static string DescribeSources(List<GearDemand> demands, string hatType)
        {
            var parts = new List<string>();
            foreach (var demand in demands)
            {
                if (!string.Equals(demand.HatType, hatType, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var text = SourceLabel(demand.Source);
                if (!parts.Contains(text))
                {
                    parts.Add(text);
                }
            }

            return parts.Count == 0 ? "—" : string.Join(" / ", parts);
        }

        // 可靠性汇总
        static string DescribeReliability(List<GearDemand> demands, string hatType)
        {
            var parts = new List<string>();
            foreach (var demand in demands)
            {
                if (!string.Equals(demand.HatType, hatType, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var text = ReliabilityLabel(demand.Reliability);
                if (!parts.Contains(text))
                {
                    parts.Add(text);
                }
            }

            return parts.Count == 0 ? "—" : string.Join(" / ", parts);
        }

        // 来源中文名
        static string SourceLabel(GearSource source)
        {
            switch (source)
            {
                case GearSource.Job: return "岗位绑定";
                case GearSource.Preference: return "村民偏好";
                case GearSource.Locked: return "手动锁定";
                default: return "未知";
            }
        }

        // 可靠性中文名
        static string ReliabilityLabel(GearReliability reliability)
        {
            switch (reliability)
            {
                case GearReliability.Reliable: return "可靠";
                case GearReliability.Reused: return "复用";
                case GearReliability.NoMapping: return "无映射";
                case GearReliability.NoItemId: return "无 itemId";
                case GearReliability.Locked: return "锁定";
                default: return "未知";
            }
        }

        // 制作建议：解锁 → 配方 → 材料三态
        static void FillCraft(GearShortage entry, HashSet<int> unlocked, Dictionary<int, int> stock)
        {
            if (entry.Missing <= 0)
            {
                entry.Advice = entry.PlanState == "需回收" ? "可从他人头上回收" : "";
                return;
            }

            if (entry.ItemId <= 0)
            {
                entry.Advice = "缺 " + entry.Missing + " 顶（未读到 itemId，需手动指定）";
                return;
            }

            if (unlocked == null)
            {
                entry.Advice = "缺 " + entry.Missing + " 顶（制作表未读取）";
                return;
            }

            entry.CraftUnlocked = unlocked.Contains(entry.ItemId);
            if (!entry.CraftUnlocked)
            {
                entry.Advice = "缺 " + entry.Missing + " 顶（尚未解锁制作）";
                return;
            }

            entry.RecipeKnown = TryReadRecipe(entry.ItemId, out var materials, out _);
            if (!entry.RecipeKnown)
            {
                entry.Advice = "缺 " + entry.Missing + " 顶（配方未读取，暂不建议）";
                return;
            }

            entry.MaterialEnough = CheckMaterials(materials, stock, entry.Missing, entry.MaterialNotes);
            entry.Advice = entry.MaterialEnough
                ? "建议做 " + entry.Missing + " 顶（材料足够）"
                : "缺 " + entry.Missing + " 顶（材料不足：" + string.Join("、", entry.MaterialNotes.Take(3)) + "）";
        }

        // 显示名：优先物品名，其次配置里的中文名，最后帽型
        static string ResolveHatLabel(GearDemand demand, RuleConfig config)
        {
            if (demand.ItemId > 0)
            {
                var name = ContainerScanner.ResolveItemName(demand.ItemId);
                if (!string.IsNullOrEmpty(name))
                {
                    return name;
                }
            }

            var label = config == null ? null : config.HatLabel(demand.HatKey);
            return string.IsNullOrEmpty(label) ? demand.HatType : label;
        }

        // 拼一行摘要，供面板底部显示
        static string BuildSummary(EquipmentPlan plan, string craftError)
        {
            if (!plan.InventoryKnown)
            {
                return "装备缺口：库存未读取到，无法统计";
            }

            if (plan.Entries.Count == 0)
            {
                return "装备缺口：无（没有需要换帽的在岗村民）";
            }

            var missingParts = plan.Entries
                .Where(e => e.Missing > 0)
                .Select(e => e.HatLabel + "×" + e.Missing)
                .ToList();

            var text = missingParts.Count == 0
                ? "装备缺口：0 顶，全部满足"
                : "装备缺口：" + string.Join("、", missingParts) + "（共 " + plan.TotalMissing + " 顶）";

            text += " | 计划换帽 " + plan.EquipCount + " 人（回收 " + plan.ReleaseCount + " 顶）";

            var craftParts = plan.Entries
                .Where(e => e.Missing > 0 && e.CraftUnlocked && e.RecipeKnown && e.MaterialEnough)
                .Select(e => e.HatLabel + "×" + e.Missing)
                .ToList();

            if (!plan.CraftKnown)
            {
                text += " | 制作建议：制作表未读取（" + (craftError ?? "未知原因") + "）";
            }
            else if (craftParts.Count > 0)
            {
                text += " | 建议制作：" + string.Join("、", craftParts);
            }

            return text;
        }

        // 一键穿装备：内部先规划再执行（保留旧入口，便于别处调用）
        public static string AutoEquip(JobBoard board, out int okCount, out int skipCount, out int failCount)
        {
            var plan = Compute(board, Plugin.Settings);
            return Execute(board, plan, out okCount, out skipCount, out failCount);
        }

        // 执行计划：清帽 → 背包 → 回收；任一条失败立即停止并逆序回滚
        public static string Execute(JobBoard board, EquipmentPlan plan, out int okCount, out int skipCount, out int failCount)
        {
            okCount = 0;
            skipCount = 0;
            failCount = 0;

            if (board == null || plan == null)
            {
                return "一键穿装备：无计划";
            }

            if (plan.Assignments.Count == 0)
            {
                skipCount = plan.Demands.Count;
                return "一键穿装备：没有可执行项（缺口 " + plan.TotalMissing + " 顶，不可靠帽型需手动处理）";
            }

            // 执行记录，用于逆序回滚
            var applied = new List<AppliedHat>();

            // 阶段一：先摘帽，把要回收的帽子释放出来
            var releasedDonors = new HashSet<VillagerSnapshot>();
            foreach (var assignment in plan.Assignments)
            {
                if (assignment.Donor == null || releasedDonors.Contains(assignment.Donor))
                {
                    continue;
                }

                var message = ClearHat(board, assignment.Donor, applied);
                if (message != null)
                {
                    failCount++;
                    var rolledText = Rollback(board, applied, "摘帽失败（" + assignment.Donor.Name + "）：" + message);
                    okCount = 0;
                    return rolledText;
                }

                releasedDonors.Add(assignment.Donor);
            }

            // 阶段二：从背包穿
            foreach (var assignment in plan.Assignments)
            {
                if (assignment.Donor != null)
                {
                    continue;
                }

                if (!EquipHat(board, assignment, applied, out var error))
                {
                    failCount++;
                    var rolledText = Rollback(board, applied, "穿帽失败（" + assignment.Villager.Name + "）：" + error);
                    okCount = 0;
                    return rolledText;
                }

                okCount++;
            }

            // 阶段三：从回收池穿
            foreach (var assignment in plan.Assignments)
            {
                if (assignment.Donor == null)
                {
                    continue;
                }

                if (!EquipHat(board, assignment, applied, out var error))
                {
                    failCount++;
                    var rolledText = Rollback(board, applied, "回收穿帽失败（" + assignment.Villager.Name + "）：" + error);
                    okCount = 0;
                    return rolledText;
                }

                okCount++;
            }

            // 写回完成，清空库存缓存，保证下次读到最新数量
            VillagerScanner.InvalidateCaches();

            skipCount = Math.Max(0, plan.Demands.Count - okCount);
            return "一键穿装备：成功 " + okCount + " / 跳过 " + skipCount + " / 失败 " + failCount
                + "（摘帽 " + releasedDonors.Count + " 顶）";
        }

        // 摘帽并记录回滚信息；成功返回 null，失败返回原因
        static string ClearHat(JobBoard board, VillagerSnapshot villager, List<AppliedHat> applied)
        {
            if (villager == null || villager.Instance == null)
            {
                return "村民实例无效";
            }

            var before = VillagerScanner.ReadHatState(villager.Instance);
            var previousKey = before.HasHat ? before.TypeName : "Clear";
            var result = AssignService.ApplyJobHat(villager.Instance, "Clear", Plugin.Settings, villager);
            if (!result.Ok)
            {
                return result.Message;
            }

            applied.Add(new AppliedHat { Villager = villager, PreviousHatKey = previousKey });

            // 同步本地快照，避免同一次批量里又按旧帽子判断
            board.ApplyLocalHat(villager, "Clear");
            Plugin.Logger?.LogInfo("[equip] 摘帽 " + villager.Name + "（原 " + previousKey + "）");
            return null;
        }

        // 穿帽并记录回滚信息；回读不一致返回 false
        static bool EquipHat(JobBoard board, GearAssignment assignment, List<AppliedHat> applied, out string error)
        {
            error = null;
            var villager = assignment.Villager;
            if (villager == null || villager.Instance == null)
            {
                error = "村民实例无效";
                return false;
            }

            var before = VillagerScanner.ReadHatState(villager.Instance);
            var previousKey = before.HasHat ? before.TypeName : "Clear";
            var result = AssignService.ApplyJobHat(villager.Instance, assignment.HatKey, Plugin.Settings, villager);
            if (!result.Ok)
            {
                error = result.Message;
                return false;
            }

            applied.Add(new AppliedHat { Villager = villager, PreviousHatKey = previousKey });

            // 同步本地快照，执行后缺口页立即反映新帽型
            board.ApplyLocalHat(villager, assignment.HatKey);
            return true;
        }

        // 逆序回滚：回滚也走 ApplyJobHat，不直接写字段
        static string Rollback(JobBoard board, List<AppliedHat> applied, string reason)
        {
            var rolled = 0;
            for (var i = applied.Count - 1; i >= 0; i--)
            {
                var action = applied[i];
                var result = AssignService.ApplyJobHat(action.Villager.Instance, action.PreviousHatKey, Plugin.Settings, action.Villager);
                if (!result.Ok)
                {
                    Plugin.Logger?.LogError("[equip] 回滚失败 " + action.Villager.Name + " → " + action.PreviousHatKey + "：" + result.Message);
                    break;
                }

                // 本地快照同步回滚结果
                board.ApplyLocalHat(action.Villager, action.PreviousHatKey);
                rolled++;
            }

            VillagerScanner.InvalidateCaches();
            Plugin.Logger?.LogWarning("[equip] 执行中断：" + reason + "；已回滚 " + rolled + "/" + applied.Count);
            return "一键穿装备：失败，" + reason + "；已回滚 " + rolled + "/" + applied.Count + " 项";
        }

        // 单条已执行动作，供回滚使用
        sealed class AppliedHat
        {
            public VillagerSnapshot Villager;
            public string PreviousHatKey;
        }

        // 帽型/帽子键 -> HatTypes 枚举名；无法判断时原样返回
        static string TypeOf(string hatKey)
        {
            if (string.IsNullOrEmpty(hatKey))
            {
                return null;
            }

            var type = RuleConfig.HatTypeOf(hatKey);
            return string.IsNullOrEmpty(type) ? hatKey : type;
        }

        // 村民当前帽型
        static string CurrentHatType(VillagerSnapshot villager)
        {
            return villager == null ? null : TypeOf(villager.CurrentHatKey);
        }

        // 是否是“没有帽子”
        static bool IsEmptyHat(string hatType)
        {
            return EmptyHats.Contains(hatType, StringComparer.OrdinalIgnoreCase);
        }

        // 帽型 -> itemId 映射（游戏表 + 配置覆盖）
        static Dictionary<string, int> BuildHatItemMap(RuleConfig config)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in VillagerScanner.HatTypeItemIds())
            {
                if (pair.Value > 0)
                {
                    map[pair.Key] = pair.Value;
                }
            }

            if (config != null && config.HatItemIds != null)
            {
                foreach (var pair in config.HatItemIds)
                {
                    if (!int.TryParse(pair.Value, out var id) || id <= 0)
                    {
                        continue;
                    }

                    map[pair.Key] = id;
                    var type = RuleConfig.HatTypeOf(pair.Key);
                    if (!string.IsNullOrEmpty(type))
                    {
                        map[type] = id;
                    }
                }
            }

            return map;
        }

        // 反查 itemId 对应的帽型
        static string TypeOfItemId(Dictionary<string, int> hatItemByType, int itemId)
        {
            foreach (var pair in hatItemByType)
            {
                if (pair.Value == itemId)
                {
                    return pair.Key;
                }
            }

            return null;
        }

        // 档位排序权重：高档先，未定档最后
        static int TierRank(int tier)
        {
            return tier <= 0 ? 9 : tier;
        }

        // 来源排序权重：岗位优先于偏好
        static int SourceRank(GearSource source)
        {
            return source == GearSource.Job ? 0 : 1;
        }

        // 从村民帽规则取类别：攻 / 防 / 魔，未匹配按工作帽处理
        static string ResolveCategory(RuleConfig config, string hatType)
        {
            if (config?.VillagerHatRules != null)
            {
                foreach (var rule in config.VillagerHatRules)
                {
                    if (rule == null || !string.Equals(rule.Hat, hatType, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (string.Equals(rule.Category, "Attack", StringComparison.OrdinalIgnoreCase))
                    {
                        return "攻";
                    }

                    if (string.Equals(rule.Category, "Defense", StringComparison.OrdinalIgnoreCase))
                    {
                        return "防";
                    }

                    if (string.Equals(rule.Category, "Magic", StringComparison.OrdinalIgnoreCase))
                    {
                        return "魔";
                    }

                    return string.IsNullOrEmpty(rule.Category) ? "工作" : rule.Category;
                }
            }

            return "工作";
        }

        // 读取物品说明文本，读不到返回 null
        static string ResolveItemDescription(int itemId)
        {
            if (itemId <= 0)
            {
                return null;
            }

            var itemParam = ReadItemParam();
            if (itemParam == null)
            {
                return null;
            }

            var element = ReadParamElement(itemParam, itemId);
            if (element == null)
            {
                return null;
            }

            var text = GameReflect.Read(element,
                "Explanation", "explanation", "Description", "description",
                "Text", "text", "Detail", "detail", "Info", "info");

            return text as string;
        }

        // 读取制作解锁列表（GameData.craftItemFlagList），读不到返回 null
        static HashSet<int> TryReadCraftUnlocked(out string error)
        {
            error = null;
            var gameData = ReadGameData();
            if (gameData == null)
            {
                error = "GameData 未读取到";
                return null;
            }

            var raw = GameReflect.Read(gameData, "craftItemFlagList", "CraftItemFlagList");
            if (raw == null)
            {
                error = "craftItemFlagList 未读取到";
                return null;
            }

            var set = new HashSet<int>();
            foreach (var item in GameReflect.Enumerate(raw))
            {
                var id = ToInt(item);
                if (id > 0)
                {
                    set.Add(id);
                }
            }

            return set;
        }

        // 读取某物品的制作配方：itemId -> 所需材料数量
        // 结构不确定，按多组候选字段名尝试；失败时写诊断日志便于后续修正
        static bool TryReadRecipe(int itemId, out Dictionary<int, int> materials, out string error)
        {
            materials = null;
            error = null;

            var itemParam = ReadItemParam();
            if (itemParam == null)
            {
                error = "ItemParam 未读取到";
                return false;
            }

            var element = ReadParamElement(itemParam, itemId);
            if (element == null)
            {
                error = "参数表里没有 itemId=" + itemId;
                return false;
            }

            // 收集元素上所有可读的 int 集合字段，按字段名分类
            var idFields = new List<KeyValuePair<string, List<int>>>();
            var numFields = new List<KeyValuePair<string, List<int>>>();
            var fieldNames = new List<string>();

            foreach (var field in element.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                fieldNames.Add(field.Name);
                List<int> values;
                try
                {
                    values = ToIntList(field.GetValue(element));
                }
                catch
                {
                    continue;
                }

                if (values == null || values.Count == 0)
                {
                    continue;
                }

                var lower = field.Name.ToLowerInvariant();

                // 材料物品 id：名字里同时出现 material/need/craft/recipe 和 item/id
                var looksLikeMaterial = lower.Contains("material") || lower.Contains("need") || lower.Contains("craft") || lower.Contains("recipe");
                var looksLikeId = lower.Contains("id") || lower.Contains("item");
                var looksLikeNum = lower.Contains("num") || lower.Contains("count") || lower.Contains("amount");

                if (looksLikeMaterial && looksLikeId && !looksLikeNum)
                {
                    idFields.Add(new KeyValuePair<string, List<int>>(field.Name, values));
                }
                else if (looksLikeMaterial && looksLikeNum)
                {
                    numFields.Add(new KeyValuePair<string, List<int>>(field.Name, values));
                }
            }

            // 至少要有材料 id 列表
            if (idFields.Count == 0)
            {
                error = "未找到材料字段，候选字段：" + string.Join(",", fieldNames.Take(24));
                Plugin.Logger?.LogWarning("[craft] itemId=" + itemId + " 配方读取失败：" + error);
                return false;
            }

            var idList = idFields[0].Value;

            // 数量列表：优先取与 id 字段同前缀的，否则取第一个
            var numList = numFields.Count == 0
                ? null
                : (numFields.FirstOrDefault(p => SharesPrefix(p.Key, idFields[0].Key)).Value ?? numFields[0].Value);

            // 数量缺失时按 1 计，宁可少判“材料不足”也不误判充足
            materials = new Dictionary<int, int>();
            for (var i = 0; i < idList.Count; i++)
            {
                var id = idList[i];
                if (id <= 0)
                {
                    continue;
                }

                var need = numList != null && i < numList.Count ? numList[i] : 1;
                if (need <= 0)
                {
                    need = 1;
                }

                materials.TryGetValue(id, out var old);
                materials[id] = old + need;
            }

            return materials.Count > 0;
        }

        // 两个字段名是否共享前缀（去掉 Id/Num 等后缀后比较）
        static bool SharesPrefix(string a, string b)
        {
            static string Trim(string name)
            {
                foreach (var suffix in new[] { "array", "list", "id", "ids", "num", "nums", "count", "amount" })
                {
                    if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        return name.Substring(0, name.Length - suffix.Length);
                    }
                }

                return name;
            }

            return string.Equals(Trim(a ?? ""), Trim(b ?? ""), StringComparison.OrdinalIgnoreCase);
        }

        // 材料是否足够：按需要的帽子数量放大后与背包比对
        static bool CheckMaterials(Dictionary<int, int> materials, Dictionary<int, int> stock, int craftCount, List<string> notes)
        {
            notes.Clear();
            if (materials == null || materials.Count == 0)
            {
                return false;
            }

            var enough = true;
            foreach (var pair in materials)
            {
                var need = pair.Value * Math.Max(1, craftCount);
                stock.TryGetValue(pair.Key, out var have);
                if (have >= need)
                {
                    continue;
                }

                enough = false;
                notes.Add(ContainerScanner.ResolveItemName(pair.Key) + " 缺 " + (need - have) + "/" + need);
            }

            return enough;
        }

        // 容器物品快照：itemId -> 数量。只用于“全图拥有”提示，P0 不自动开箱
        static Dictionary<int, int> SnapshotContainerItems()
        {
            var result = new Dictionary<int, int>();
            var gameData = ReadGameData();
            if (gameData == null)
            {
                return result;
            }

            var boxes = GameReflect.Read(gameData, "storageBoxDataArray", "StorageBoxDataArray");
            if (boxes == null)
            {
                return result;
            }

            foreach (var box in GameReflect.Enumerate(boxes))
            {
                if (box == null)
                {
                    continue;
                }

                // IsUsed 明确为 false 才跳过，读不到时保持一致纳入
                var used = GameReflect.Read(box, "IsUsed", "isUsed");
                if (used is bool isUsed && !isUsed)
                {
                    continue;
                }

                var items = GameReflect.Read(box, "StorageBoxItemDataArray", "storageBoxItemDataArray");
                foreach (var entry in GameReflect.Enumerate(items))
                {
                    var id = ToInt(GameReflect.Read(entry, "Id", "id"));
                    if (id <= 0)
                    {
                        continue;
                    }

                    var num = ToInt(GameReflect.Read(entry, "Num", "num"));
                    if (num <= 0)
                    {
                        num = 1;
                    }

                    result.TryGetValue(id, out var old);
                    result[id] = old + num;
                }
            }

            return result;
        }

        // 读取 GameData 实例
        static object ReadGameData()
        {
            var manager = GameReflect.FindType("Game.GameManager");
            return manager == null ? null : GameReflect.ReadStatic(manager, "GameData", "gameData");
        }

        // 读取 ItemParam 单例
        static object ReadItemParam()
        {
            var manager = GameReflect.FindType("Game.GameManager");
            return manager == null ? null : GameReflect.ReadStatic(manager, "ItemParam", "itemParam");
        }

        // 从参数表里按 itemId 取元素：先按索引，再线性找 Id 字段
        static object ReadParamElement(object itemParam, int itemId)
        {
            // 先试参数对象自带的方法，兼容 Param 字段名不同的版本
            if (GameReflect.TryInvoke(itemParam, "GetParam", new[] { "GetParam", "Get", "GetData" },
                new[] { new object[] { itemId } }, out var direct, out _) && direct != null)
            {
                return direct;
            }

            var table = GameReflect.Read(itemParam, "Param", "param", "Params", "paramArray", "ItemParamArray", "Data", "data");
            if (table == null)
            {
                return null;
            }

            var list = new List<object>();
            foreach (var item in GameReflect.Enumerate(table))
            {
                list.Add(item);
                if (list.Count > 4000)
                {
                    break;
                }
            }

            // 绝大多数参数表都按 id 直接索引
            if (itemId >= 0 && itemId < list.Count && list[itemId] != null)
            {
                return list[itemId];
            }

            // 索引对不上时，线性找 Id 字段
            foreach (var item in list)
            {
                if (item == null)
                {
                    continue;
                }

                var id = ToInt(GameReflect.Read(item, "Id", "id", "ItemId", "itemId"));
                if (id == itemId)
                {
                    return item;
                }
            }

            return null;
        }

        // 任意对象转 int 列表：支持 int[]、Il2Cpp 数组、List<int>
        static List<int> ToIntList(object value)
        {
            if (value == null)
            {
                return null;
            }

            if (value is int single)
            {
                return new List<int> { single };
            }

            var result = new List<int>();
            foreach (var item in GameReflect.Enumerate(value))
            {
                result.Add(ToInt(item));
            }

            return result;
        }

        // 任意值转 int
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
