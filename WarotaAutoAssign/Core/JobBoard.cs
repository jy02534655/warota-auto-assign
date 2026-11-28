using System;
using System.Collections.Generic;
using System.Linq;

namespace WarotaAutoAssign.Core
{
    // 岗位视角的一行：一个具体岗位实例 + 当前占用者 + 推荐人选
    internal sealed class JobSlot
    {
        // 楼层:地址，与村民 WorkPlaceAddress 对应
        public string Key;

        // 展示名（同名建筑带 #序号）
        public string Display;

        // 匹配到的规则 id
        public string RuleId;

        // 建筑实例地址
        public int BaseIdx;

        // 游戏对象本身，派工时直接回传给游戏
        public object ObjectData;

        // 岗位容量（来自 ObjectParamData.WorkerMax，读不到按 1）
        public int Capacity = 1;

        // 容量字段没读到，按 1 假设（界面需要明确标注）
        public bool CapacityAssumed;

        // 仅靠 WorkerMax 命中的生活设施（无规则、无工作点说明）
        public bool WeakFacility;

        // 参数表里是否登记了工作点说明
        public bool HasComment;

        // 建筑坐标，派工失败时用于判断距离门槛
        public bool HasPos;
        public float PosX;
        public float PosY;
        public float PosZ;

        // 游戏存档里的当前工人数（-1 表示未读到），与本地占用对照可发现隐藏占用
        public int GameWorkerNum = -1;

        // 配置里的对应规则（含工作与帽子）
        public AssignRule Rule;

        // 仲裁器给出的最终帽子结论
        public HatDecision Hat;

        // 行内结果：派工 / 换帽分开显示
        public string WorkMark;
        public string HatMark;

        // 当前真实占用该岗位的村民
        public List<VillagerSnapshot> Current = new List<VillagerSnapshot>();

        // 游戏登记但本地扫描不到的在岗人数（WorkerNum - 本地占用）
        // 用于容量判断与界面提示，避免把“隐藏占用”当成空位继续派人
        public int HiddenOccupants;

        // 被合并进本条的其他部件 key（楼层:地址），占用匹配时一并计入
        public List<string> MergedKeys = new List<string>();

        // 推荐村民及其匹配度
        public VillagerSnapshot Recommended;
        public int RecommendedScore;

        // 推荐的人当前是否已在别的岗位（是的话只能作为次选，不默认选中）
        public bool RecommendedOccupied;

        // 推荐结论是否为“保持本岗位当前的人”（在岗者分数最高）
        public bool RecommendedInPlace;

        // 推荐者相对当前在岗者的分差（换人时为正）
        public int RecommendedDelta;

        // 该岗位绑定的帽型不可靠（无枚举映射，或复用了别的岗位的帽子）
        public bool HatUnreliable;

        // 推荐的人当前所在岗位显示名
        public string RecommendedCurrentDisplay;

        // 推荐的是 0 分占位者（仅提示，不自动执行）
        public bool RecommendedPlaceholder;

        // 游戏内部占用：WorkerNum>0，但本地与全部角色列表都找不到占用者，插件无法派工/解雇
        public bool InternalOccupied;

        // 玩家在下拉里手动指定的人选（为空时用推荐）
        public VillagerSnapshot Picked;

        // 上一次分配的完整说明（悬停展示）
        public string LastMessage;

        // 岗位是否被锁定：锁定后不参与推荐、批量跳过；单人手动调整仍可用
        public bool Locked;

        // 最终要派给这个岗位的人：手动选择优先。
        // 锁定只屏蔽推荐，不影响玩家手动选择；跨岗推荐同样必须手动确认
        public VillagerSnapshot Target
        {
            get
            {
                if (Picked != null)
                {
                    return Picked;
                }

                return Locked ? null : (RecommendedOccupied ? null : Recommended);
            }
        }
    }

    // 岗位视角的数据板：岗位 + 村民 + 贪心推荐
    internal sealed class JobBoard
    {
        // 岗位列表（已有规则的排在前面）
        public List<JobSlot> Slots = new List<JobSlot>();

        // 来源补位：某岗位的人被抽走后，需要同时派去该岗位的占位者
        public Dictionary<JobSlot, VillagerSnapshot> SlotPlaceholders = new Dictionary<JobSlot, VillagerSnapshot>();

        // 村民快照
        public List<VillagerSnapshot> Villagers = new List<VillagerSnapshot>();

        // P0 六维推导上下文（F6 诊断使用）
        public KContext KContext;

        // 是否读到了岗位 / 村民数据
        public bool WorkplacesOk;
        public bool VillagersOk;

        // 当前配置与库存快照（仲裁器输入）
        public RuleConfig Config;

        // 当前场景 id，用于手选持久化
        public int FieldId;

        // 本次扫描清理掉的失效手选条数
        public int PickCleanupCount;
        public HatInventory Inventory;

        // 写回后快照被局部修改过，提示玩家可以 F5 全量刷新
        public bool Dirty;

        // 数据缺失时的明确提示
        public string MissingHint;

        // 有规则可分配的岗位数量
        public int AssignableCount
        {
            get { return Slots.Count(slot => slot.Rule != null); }
        }

        // 未匹配到规则的岗位数量（只能派工，不换帽）
        public int UnmatchedCount
        {
            get { return Slots.Count(slot => slot.Rule == null); }
        }

        // 扫描一次，生成完整数据板
        public static JobBoard Scan(RuleConfig config)
        {
            var board = new JobBoard();
            board.Config = config;

            // 村民快照复用现有扫描器（特性、当前岗位、当前帽子都在里面）
            var scanWatch = System.Diagnostics.Stopwatch.StartNew();
            board.Villagers = VillagerScanner.Scan(config);
            var villagersMs = scanWatch.ElapsedMilliseconds;
            board.VillagersOk = board.Villagers.Count > 0;

            // P0：六维只计算并缓存到村民内存字段，不参与推荐
            var dimStart = scanWatch.ElapsedMilliseconds;
            board.KContext = DimensionScorer.BuildK(config);
            foreach (var villager in board.Villagers)
            {
                villager.Dimensions = DimensionScorer.Compute(villager, config, board.KContext);
            }

            Plugin.Logger?.LogInfo("[dim] 维度计算完成：" + board.Villagers.Count + " 人，耗时 "
                + (scanWatch.ElapsedMilliseconds - dimStart) + "ms，ScoringMode=" + config.ScoringMode);

            // 岗位实例来自当前场景的建筑列表
            // 先收集村民当前岗位 key，传给扫描器用于“被占用的岗位必定保留”
            var occupiedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var villager in board.Villagers)
            {
                if (!string.IsNullOrEmpty(villager.CurrentWorkLayer) && villager.CurrentWorkAddr > 0)
                {
                    occupiedKeys.Add(villager.CurrentWorkLayer + ":" + villager.CurrentWorkAddr);
                }
            }

            var slots = VillagerScanner.ReadWorkplaceSlots(occupiedKeys);
            board.FieldId = VillagerScanner.LastFieldId;
            board.WorkplacesOk = slots.Count > 0;
            var workplacesMs = scanWatch.ElapsedMilliseconds - villagersMs;

            foreach (var slot in slots)
            {
                var rule = FindRule(config, slot.RuleId);
                board.Slots.Add(new JobSlot
                {
                    Key = slot.Key,
                    Display = slot.Display,
                    RuleId = slot.RuleId,
                    BaseIdx = slot.BaseIdx,
                    ObjectData = slot.ObjectData,
                    Capacity = slot.Capacity,
                    CapacityAssumed = slot.CapacityAssumed,
                    WeakFacility = slot.WeakFacility,
                    HasComment = slot.HasComment,
                    HasPos = slot.HasPos,
                    PosX = slot.PosX,
                    PosY = slot.PosY,
                    PosZ = slot.PosZ,
                    GameWorkerNum = slot.GameWorkerNum,
                    MergedKeys = slot.MergedKeys,
                    Rule = rule,
                    HatUnreliable = RuleConfig.IsUnreliableHat(rule)
                });
            }

            board.AttachCurrent();

            // 本地占用少于游戏侧 WorkerNum：记录缺口，并列出全部角色里挂在该岗位的人，便于定位漏读原因
            foreach (var slot in board.Slots)
            {
                if (slot.GameWorkerNum > slot.Current.Count)
                {
                    slot.HiddenOccupants = slot.GameWorkerNum - slot.Current.Count;
                    Plugin.Logger?.LogWarning("[scan] 占用差异：" + slot.Display + " | key=" + slot.Key
                        + " | 游戏侧 WorkerNum=" + slot.GameWorkerNum
                        + " | 本地占用=" + slot.Current.Count
                        + " | 缺口=" + slot.HiddenOccupants);
                    // 把 CharaList 里挂在该岗位上的角色全部列出来（含非村民），用于核对漏读原因
                    VillagerScanner.LogCharaOccupants(slot.Key);
                    foreach (var mergedKey in slot.MergedKeys)
                    {
                        VillagerScanner.LogCharaOccupants(mergedKey);
                    }
                }
            }

            // 游戏侧 WorkerNum 大于本地占用时，查全部角色列表；都找不到则标记为“游戏内部占用”
            foreach (var slot in board.Slots)
            {
                if (slot.GameWorkerNum <= 0 || slot.Current.Count > 0)
                {
                    continue;
                }

                if (VillagerScanner.HasAnyCharaAt(slot.Key) || slot.MergedKeys.Any(k => VillagerScanner.HasAnyCharaAt(k)))
                {
                    Plugin.Logger?.LogWarning("[scan] 占用不一致：" + slot.Display + " | key=" + slot.Key
                        + " | 游戏侧 WorkerNum=" + slot.GameWorkerNum + " | 本地占用=" + slot.Current.Count);
                    continue;
                }

                slot.InternalOccupied = true;
                Plugin.Logger?.LogWarning("[scan] 游戏内部残留登记占用：" + slot.Display + " | key=" + slot.Key
                    + " | WorkerNum=" + slot.GameWorkerNum
                    + "，本地与 CharaList/ActiveCharaList 均无占用者；插件无法清除，建议在游戏内拆除该建筑后重建");
            }

            board.ApplyManualPicks(config);
            // 岗位锁定要在推荐前生效：锁定岗位不参与推荐与批量
            board.ApplyLockedSlots(config);
            var beforeRecommend = scanWatch.ElapsedMilliseconds;
            board.BuildRecommendations();
            Plugin.Logger?.LogInfo("[perf] 岗位板扫描：村民 " + villagersMs + "ms，岗位 " + workplacesMs
                + "ms，推荐 " + (scanWatch.ElapsedMilliseconds - beforeRecommend) + "ms，合计 "
                + scanWatch.ElapsedMilliseconds + "ms（岗位 " + board.Slots.Count + "）");
            board.Inventory = VillagerScanner.GetInventory();
            board.RefreshDecisions();
            board.BuildMissingHint();
            return board;
        }

        // 重新计算每个岗位最终要戴的帽子（仲裁结果）
        public void RefreshDecisions()
        {
            foreach (var slot in Slots)
            {
                slot.Hat = AllocationArbiter.Decide(slot.Target, slot, Config, Inventory);
            }
        }

        // 清零村民快照的岗位地址（被顶替/腾位/离岗后调用，维护地址与占用一致）
        static void ClearVillagerWorkAddress(VillagerSnapshot v)
        {
            v.CurrentWorkKey = null;
            v.CurrentWorkLayer = null;
            v.CurrentWorkAddr = 0;
        }

        // 写回成功后局部更新快照，避免整页重扫；打脏标记提示可 F5 刷新
        public void ApplyLocal(JobSlot slot, VillagerSnapshot villager, ApplyResult result, string hatKey)
        {
            if (slot == null || villager == null)
            {
                return;
            }

            // 派工失败时不动本地占用，避免把没上岗的人算成已占岗
            if (result == null || result.WorkOk)
            {
                // 先处理被腾位/顶替的旧占用者：从所有岗位移除并清零地址，维护“一人一岗且地址一致”不变量
                var displaced = result?.Displaced;
                if (displaced != null)
                {
                    foreach (var old in displaced)
                    {
                        if (old == null || old == villager)
                        {
                            continue;
                        }

                        foreach (var other in Slots)
                        {
                            other.Current.Remove(old);
                        }

                        ClearVillagerWorkAddress(old);
                    }
                }

                // 再把该村民从所有岗位的当前占用里移除（跨岗调动的本地同步）
                foreach (var other in Slots)
                {
                    other.Current.Remove(villager);
                }

                // 容量为 1 的岗位是替换语义：记录旧占用者，清空后清零他们的地址（Displaced 已处理的跳过）
                if (slot.Capacity <= 1)
                {
                    var evicted = slot.Current.Where(v => v != villager).ToList();
                    slot.Current.Clear();
                    foreach (var v in evicted)
                    {
                        if (displaced != null && displaced.Contains(v))
                        {
                            continue;
                        }

                        ClearVillagerWorkAddress(v);
                    }
                }
                else if (displaced != null)
                {
                    // 容量 > 1：游戏侧已腾位清掉的工人，本地 Current 也要同步移除
                    foreach (var old in displaced)
                    {
                        slot.Current.Remove(old);
                    }
                }

                if (!slot.Current.Contains(villager))
                {
                    slot.Current.Add(villager);
                }

                slot.Current.Sort((a, b) => string.Compare(a.StableId ?? string.Empty, b.StableId ?? string.Empty, StringComparison.Ordinal));

                // 更新村民快照里的岗位地址
                var parts = slot.Key.Split(':');
                if (parts.Length == 2 && int.TryParse(parts[1], out var addr))
                {
                    villager.CurrentWorkLayer = parts[0];
                    villager.CurrentWorkAddr = addr;
                }

                // 这个人已经落到本岗位，次选/保持标记失效
                slot.RecommendedOccupied = false;
                slot.RecommendedCurrentDisplay = null;
                slot.RecommendedInPlace = false;
                slot.RecommendedDelta = 0;
            }

            // 换帽成功时同步当前帽子字段
            if (result != null && result.HatOk && !string.IsNullOrEmpty(hatKey))
            {
                var hatType = RuleConfig.HatTypeOf(hatKey);
                villager.CurrentHatKey = string.IsNullOrEmpty(hatType) ? hatKey : hatType;
                villager.CurrentHatName = VillagerScanner.ResolveHatTypeItemName(hatKey);
            }

            // 行内结果分开显示，失败时带上简短原因
            slot.WorkMark = result == null ? null : (result.WorkOk ? "派工 ✓" : "派工 ✗ " + Shorten(result.WorkMessage));
            slot.HatMark = result == null
                ? null
                : (result.HatSkipped
                    ? "换帽 - " + Shorten(result.HatMessage)
                    : (result.HatOk ? "换帽 ✓" : "换帽 ✗ " + Shorten(result.HatMessage)));
            slot.LastMessage = result == null ? null : result.Message;

            Dirty = true;
            RefreshDecisions();

            // 占用已变，推荐必须重算：否则该行会继续推荐“刚调过去的人”，
            // 界面上出现“当前村民”和“推荐”同一个人，下一轮批量还会重复执行
            BuildRecommendations();
        }

        // displaced 为游戏侧腾位清掉的旧占用者（可选），传入时同步清零其地址
        public void ApplyLocalMove(VillagerSnapshot villager, JobSlot slot, List<VillagerSnapshot> displaced = null)
        {
            if (villager == null || slot == null)
            {
                return;
            }

            // 先处理被腾位的旧占用者：从所有岗位移除并清零地址
            if (displaced != null)
            {
                foreach (var old in displaced)
                {
                    if (old == null || old == villager)
                    {
                        continue;
                    }

                    foreach (var other in Slots)
                    {
                        other.Current.Remove(old);
                    }

                    ClearVillagerWorkAddress(old);
                }
            }

            // 再把该村民从所有岗位的当前占用里移除，再落到目标岗位
            foreach (var other in Slots)
            {
                other.Current.Remove(villager);
            }

            // 容量为 1 的岗位是替换语义：记录旧占用者，清空后清零地址（displaced 已处理的跳过）
            if (slot.Capacity <= 1)
            {
                var evicted = slot.Current.Where(v => v != villager).ToList();
                slot.Current.Clear();
                foreach (var v in evicted)
                {
                    if (displaced != null && displaced.Contains(v))
                    {
                        continue;
                    }

                    ClearVillagerWorkAddress(v);
                }
            }
            else if (displaced != null)
            {
                // 容量 > 1：游戏侧已腾位清掉的工人，本地 Current 同步移除
                foreach (var old in displaced)
                {
                    slot.Current.Remove(old);
                }
            }

            if (!slot.Current.Contains(villager))
            {
                slot.Current.Add(villager);
            }

            slot.Current.Sort((a, b) => string.Compare(a.StableId ?? string.Empty, b.StableId ?? string.Empty, StringComparison.Ordinal));

            // 同步村民快照里的岗位地址
            var parts = slot.Key.Split(':');
            if (parts.Length == 2 && int.TryParse(parts[1], out var addr))
            {
                villager.CurrentWorkLayer = parts[0];
                villager.CurrentWorkAddr = addr;
            }

            BuildRecommendations();
            RefreshDecisions();
            Dirty = true;
        }

        // 换帽后的局部刷新：只更新该村民的帽子与帽子仲裁，建筑、特性与得分全部复用
        public void ApplyLocalHat(VillagerSnapshot villager, string hatKey)
        {
            if (villager == null)
            {
                return;
            }

            // 帽物品 key 先换算成帽型枚举名，与扫描侧保持一致
            var hatType = RuleConfig.HatTypeOf(hatKey);
            villager.CurrentHatKey = string.IsNullOrEmpty(hatType) ? hatKey : hatType;
            villager.CurrentHatName = VillagerScanner.ResolveHatTypeItemName(hatKey);

            // 只重算这个村民的帽推荐，再刷新本页所有岗位的帽子仲裁
            villager.HatRecommendations = HatPreferenceEngine.Recommend(villager, Config);
            RefreshDecisions();
            Dirty = true;
        }

        // 某个村民对某个岗位的匹配度
        public int ScoreOf(VillagerSnapshot villager, JobSlot slot)
        {
            return slot == null || slot.Rule == null ? 0 : RuleEngine.Score(villager, slot.Rule);
        }

        // 巡逻不是单一帽型：战士帽、弓箭手帽、法师帽任意一种都算匹配
        static readonly string[] PatrolHatTypes = { "Warrior", "Hunter", "Mage" };

        // 当前帽子是否与岗位推荐帽型一致；信息缺失时按不匹配处理，不抛异常
        bool HatMatchesSlot(VillagerSnapshot villager, JobSlot slot)
        {
            if (villager == null || slot == null || slot.Rule == null)
            {
                return false;
            }

            var current = villager.CurrentHatKey;
            if (string.IsNullOrEmpty(current))
            {
                return false;
            }

            // 当前帽子可能是物品 key，统一换成帽型枚举名再比较
            var currentType = RuleConfig.HatTypeOf(current);
            if (string.IsNullOrEmpty(currentType))
            {
                currentType = current;
            }

            // 巡逻按战斗三帽任意一种判定，避免带弓术/魔术天赋的村民被误判为不匹配
            if (string.Equals(slot.Rule.Id, "patrol", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var type in PatrolHatTypes)
                {
                    if (string.Equals(type, currentType, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                return false;
            }

            var target = RuleConfig.HatTypeOf(slot.Rule.Hat);
            if (string.IsNullOrEmpty(target))
            {
                target = slot.Rule.Hat;
            }

            if (string.IsNullOrEmpty(target))
            {
                return false;
            }

            return string.Equals(target, currentType, StringComparison.OrdinalIgnoreCase);
        }

        // 岗位下拉候选：空闲村民优先，其次按匹配度，同分按四级口径决胜
        public List<VillagerSnapshot> RankCandidates(JobSlot slot)
        {
            // 当前占用关系：村民 -> 岗位
            var occupiedBy = BuildOccupiedMap();

            var list = new List<VillagerSnapshot>(Villagers);
            var scores = new Dictionary<VillagerSnapshot, int>();
            var hatMatches = new Dictionary<VillagerSnapshot, int>();
            var matchCounts = new Dictionary<VillagerSnapshot, int>();
            foreach (var villager in list)
            {
                scores[villager] = ScoreOf(villager, slot);
                // 预计算同分决胜项，避免排序过程中反复反射
                hatMatches[villager] = HatMatchesSlot(villager, slot) ? 0 : 1;
                matchCounts[villager] = slot == null || slot.Rule == null
                    ? 0
                    : RuleEngine.MatchedAttributes(villager, slot.Rule).Count;
            }

            list.Sort((a, b) =>
            {
                // 空闲的人排在已占岗的人前面
                var aBusy = occupiedBy.ContainsKey(a) ? 1 : 0;
                var bBusy = occupiedBy.ContainsKey(b) ? 1 : 0;
                if (aBusy != bBusy)
                {
                    return aBusy - bBusy;
                }

                var cmp = scores[b].CompareTo(scores[a]);
                if (cmp != 0)
                {
                    return cmp;
                }

                // 同分：帽子匹配优先
                cmp = hatMatches[a].CompareTo(hatMatches[b]);
                if (cmp != 0)
                {
                    return cmp;
                }

                // 同分：已经在该岗位的村民优先
                var aHold = occupiedBy.TryGetValue(a, out var aSlot) && ReferenceEquals(aSlot, slot) ? 0 : 1;
                var bHold = occupiedBy.TryGetValue(b, out var bSlot) && ReferenceEquals(bSlot, slot) ? 0 : 1;
                if (aHold != bHold)
                {
                    return aHold - bHold;
                }

                // 同分：命中正面特性数量多者优先
                cmp = matchCounts[b].CompareTo(matchCounts[a]);
                if (cmp != 0)
                {
                    return cmp;
                }

                // 最后按稳定 ID 决胜，绝不使用显示名
                return string.Compare(a.StableId ?? string.Empty, b.StableId ?? string.Empty, StringComparison.Ordinal);
            });

            // 推荐项始终置顶，便于一眼看到推荐是谁（即使已占岗也会标注不可选）
            if (slot.Recommended != null)
            {
                var idx = list.IndexOf(slot.Recommended);
                if (idx > 0)
                {
                    list.RemoveAt(idx);
                    list.Insert(0, slot.Recommended);
                }
            }

            return list;
        }

        // 建立村民 -> 当前岗位的映射
        Dictionary<VillagerSnapshot, JobSlot> BuildOccupiedMap()
        {
            var map = new Dictionary<VillagerSnapshot, JobSlot>();
            foreach (var slot in Slots)
            {
                foreach (var villager in slot.Current)
                {
                    if (!map.ContainsKey(villager))
                    {
                        map[villager] = slot;
                    }
                }
            }

            return map;
        }

        // 把村民按当前岗位地址挂到对应岗位上
        void AttachCurrent()
        {
            var byKey = new Dictionary<string, JobSlot>();
            foreach (var slot in Slots)
            {
                if (!byKey.ContainsKey(slot.Key))
                {
                    byKey[slot.Key] = slot;
                }

                // 被合并的部件 key 也指向同一个岗位，避免村民挂在小部件上时显示为空岗
                foreach (var mergedKey in slot.MergedKeys)
                {
                    if (!byKey.ContainsKey(mergedKey))
                    {
                        byKey[mergedKey] = slot;
                    }
                }
            }

            foreach (var villager in Villagers)
            {
                if (string.IsNullOrEmpty(villager.CurrentWorkLayer) || villager.CurrentWorkAddr <= 0)
                {
                    continue;
                }

                if (byKey.TryGetValue(villager.CurrentWorkLayer + ":" + villager.CurrentWorkAddr, out var slot))
                {
                    slot.Current.Add(villager);
                }
            }

            foreach (var slot in Slots)
            {
                slot.Current.Sort((a, b) => string.Compare(a.StableId ?? string.Empty, b.StableId ?? string.Empty, StringComparison.Ordinal));

                // 容量交叉校验：实际在岗人数大于 WorkerMax 时，以实际为准
                if (slot.Current.Count > slot.Capacity)
                {
                    Plugin.Logger?.LogInfo("[scan] 容量交叉校验：" + slot.Display
                        + " WorkerMax=" + slot.Capacity + " 实际在岗=" + slot.Current.Count + "，以实际为准");
                    slot.Capacity = slot.Current.Count;
                }
            }
        }

        // 应用玩家手选（只持久化手选，不存自动推荐）；失效项自动清理
        // 标记锁定岗位，并清掉它们的推荐与手选，保证不参与计算
        void ApplyLockedSlots(RuleConfig config)
        {
            if (config == null)
            {
                return;
            }

            foreach (var slot in Slots)
            {
                slot.Locked = config.IsWorkplaceLocked(slot.Key);
                if (!slot.Locked)
                {
                    continue;
                }

                // 锁定岗位不显示推荐、不保留手选，避免被批量或按钮误派
                slot.Recommended = null;
                slot.Picked = null;
                slot.RecommendedOccupied = false;
                slot.RecommendedCurrentDisplay = null;
            }
        }

        void ApplyManualPicks(RuleConfig config)
        {
            PickCleanupCount = 0;
            if (config == null || config.ManualPicks == null || config.ManualPicks.Count == 0)
            {
                return;
            }

            var prefix = FieldId + "|";
            var stale = new List<string>();

            foreach (var pair in config.ManualPicks)
            {
                if (!pair.Key.StartsWith(prefix, StringComparison.Ordinal))
                {
                    continue;
                }

                var key = pair.Key.Substring(prefix.Length);
                JobSlot slot = null;
                foreach (var candidate in Slots)
                {
                    if (string.Equals(candidate.Key, key, StringComparison.OrdinalIgnoreCase))
                    {
                        slot = candidate;
                        break;
                    }
                }

                VillagerSnapshot villager = null;
                foreach (var candidate in Villagers)
                {
                    if (string.Equals(candidate.Name, pair.Value, StringComparison.Ordinal))
                    {
                        villager = candidate;
                        break;
                    }
                }

                if (slot == null || villager == null)
                {
                    stale.Add(pair.Key);
                    continue;
                }

                slot.Picked = villager;
            }

            foreach (var key in stale)
            {
                config.ManualPicks.Remove(key);
            }

            PickCleanupCount = stale.Count;
            if (stale.Count > 0)
            {
                RuleConfig.Save(config);
                Plugin.Logger?.LogInfo("[pick] 已清理失效手选 " + stale.Count + " 条（岗位不存在或村民已不在）");
            }
        }

        // 全局贪心：先只从空闲村民里占位，仍有空岗时才考虑已占岗的次选
        // 已占岗的人只作为明确标注的次选，且不会被默认选中
        public void BuildRecommendations()
        {
            SlotPlaceholders.Clear();
            var occupiedBy = BuildOccupiedMap();

            var pairs = new List<CandidatePair>();
            foreach (var slot in Slots)
            {
                // 锁定岗位不参与推荐配对
                if (slot.Rule == null || slot.Locked)
                {
                    continue;
                }

                var currentMax = MaxCurrent(slot);
                foreach (var villager in Villagers)
                {
                    var score = RuleEngine.Score(villager, slot.Rule);
                    if (score > 0)
                    {
                        occupiedBy.TryGetValue(villager, out var current);
                        pairs.Add(new CandidatePair
                        {
                            Slot = slot,
                            Villager = villager,
                            Score = score,
                            // 全局分配顺序预计算：档位、相对当前最高分差、是否已占岗
                            Tier = TierOf(slot),
                            Delta = score - currentMax,
                            Busy = current != null ? 1 : 0,
                            // 来源是厕所时先执行，确保负面岗拿到轻量分最高的占位者
                            SourceNeg = current != null && TierOf(current) == 3 ? 0 : 1,
                            // 同分决胜项：0=匹配/保持，1=否
                            HatMatch = HatMatchesSlot(villager, slot) ? 0 : 1,
                            Hold = slot.Current.Contains(villager) ? 0 : 1,
                            MatchCount = RuleEngine.MatchedAttributes(villager, slot.Rule).Count
                        });
                    }
                }
            }

            // 全局分配顺序：档位 → 分差 → 空闲优先 → 保持现任 → 分数 → 岗位名 → 稳定 ID
            pairs.Sort((a, b) =>
            {
                // 档位高的先处理，未定档最后
                var cmp = TierRank(a.Tier).CompareTo(TierRank(b.Tier));
                if (cmp != 0)
                {
                    return cmp;
                }

                // 来源是负面岗的先处理，保证厕所拿到轻量分最高的占位者
                cmp = a.SourceNeg.CompareTo(b.SourceNeg);
                if (cmp != 0)
                {
                    return cmp;
                }

                // 分差大的先处理
                cmp = b.Delta.CompareTo(a.Delta);
                if (cmp != 0)
                {
                    return cmp;
                }

                // 空闲优先于已占岗
                cmp = a.Busy.CompareTo(b.Busy);
                if (cmp != 0)
                {
                    return cmp;
                }

                // 同分保持现任
                cmp = a.Hold.CompareTo(b.Hold);
                if (cmp != 0)
                {
                    return cmp;
                }

                cmp = b.Score.CompareTo(a.Score);
                if (cmp != 0)
                {
                    return cmp;
                }

                // 岗位名字典序，保证同分结果可复现
                cmp = string.Compare(a.Slot.Display ?? a.Slot.Key, b.Slot.Display ?? b.Slot.Key, StringComparison.Ordinal);
                if (cmp != 0)
                {
                    return cmp;
                }

                // 最后按稳定 ID 决胜，绝不使用显示名
                return string.Compare(a.Villager.StableId ?? string.Empty, b.Villager.StableId ?? string.Empty, StringComparison.Ordinal);
            });

            var usedVillagers = new HashSet<VillagerSnapshot>();
            var filledSlots = new HashSet<JobSlot>();

            // 第零轮：逐岗判断在岗者是否正分（方案 B）
            // 容量 > 1 的岗位逐人评估：正分者保持并锁定，0 分者与空位留给后续补位/替换
            foreach (var slot in Slots)
            {
                // 锁定岗位保持现状
                if (slot.Rule == null || slot.Locked || slot.Current.Count == 0)
                {
                    continue;
                }

                if (slot.Capacity > 1)
                {
                    var keepCount = 0;
                    var zeroCount = 0;
                    foreach (var member in slot.Current)
                    {
                        if (RuleEngine.Score(member, slot.Rule) > 0)
                        {
                            keepCount++;
                            usedVillagers.Add(member);
                        }
                        else
                        {
                            zeroCount++;
                        }
                    }

                    // 全员正分且已满 → 整岗完成
                    if (zeroCount == 0 && keepCount >= slot.Capacity)
                    {
                        slot.Recommended = null;
                        slot.RecommendedScore = 0;
                        slot.RecommendedOccupied = false;
                        slot.RecommendedCurrentDisplay = null;
                        slot.RecommendedInPlace = true;
                        slot.RecommendedDelta = 0;
                        slot.RecommendedPlaceholder = false;
                        filledSlots.Add(slot);
                    }

                    continue;
                }

                // 容量 1：正分在岗者直接保持，不与别处比较
                var bestCurrent = BestCurrent(slot, out var currentScore);
                if (bestCurrent == null || currentScore <= 0)
                {
                    continue;
                }

                slot.Recommended = bestCurrent;
                slot.RecommendedScore = currentScore;
                slot.RecommendedOccupied = false;
                slot.RecommendedCurrentDisplay = null;
                slot.RecommendedInPlace = true;
                slot.RecommendedDelta = 0;
                slot.RecommendedPlaceholder = false;
                filledSlots.Add(slot);
                usedVillagers.Add(bestCurrent);
            }

            // 第一轮：只推荐当前空闲的村民
            RecommendPass(pairs, occupiedBy, usedVillagers, filledSlots, false);

            // 第二轮：还有空岗时，已占岗村民作为次选补位
            RecommendPass(pairs, occupiedBy, usedVillagers, filledSlots, true);

            // 兜底：在岗者已有正分、但两轮都没有更优候选的岗位标记为“保持”
            // 典型是容量 > 1 的聚落：现有最高分已无人能超过，不应显示成“选择村民”
            foreach (var slot in Slots)
            {
                if (slot.Rule == null || slot.Locked || filledSlots.Contains(slot)
                    || slot.Recommended != null || slot.Current.Count == 0)
                {
                    continue;
                }

                // 仍有 0 分在岗者时说明需要替换，不能宣布“已是最优”
                if (HasZeroMember(slot))
                {
                    continue;
                }

                var bestCurrent = BestCurrent(slot, out var currentScore);
                if (bestCurrent == null)
                {
                    continue;
                }

                // 在岗者 0 分且全场也没有更优候选：仍然算“保持现状”，
                // 否则界面会停在“选择村民”这种半空状态，看起来像推荐丢了
                slot.Recommended = null;
                slot.RecommendedScore = currentScore;
                slot.RecommendedOccupied = false;
                slot.RecommendedCurrentDisplay = null;
                slot.RecommendedInPlace = true;
                slot.RecommendedDelta = 0;
                slot.RecommendedPlaceholder = false;
                filledSlots.Add(slot);
            }

            // 换人时计算相对当前在岗者的分差，供界面标注
            foreach (var slot in Slots)
            {
                if (!filledSlots.Contains(slot) || slot.RecommendedInPlace || slot.Recommended == null || slot.Current.Count == 0)
                {
                    continue;
                }

                BestCurrent(slot, out var currentScore);
                slot.RecommendedDelta = slot.RecommendedScore - currentScore;
            }

            // 兜底纠偏：推荐人已经在该岗位在岗，就改成“当前已是最优”，不再显示重复推荐
            foreach (var slot in Slots)
            {
                if (slot.Recommended == null || !slot.Current.Contains(slot.Recommended))
                {
                    continue;
                }

                BestCurrent(slot, out var inPlaceScore);
                slot.Recommended = null;
                slot.RecommendedScore = Math.Max(slot.RecommendedScore, inPlaceScore);
                slot.RecommendedOccupied = false;
                slot.RecommendedCurrentDisplay = null;
                slot.RecommendedInPlace = true;
                slot.RecommendedDelta = 0;
            }
        }

        // 取本岗位在岗者里的最高分（同分按稳定 ID 决胜，保证确定性）
        VillagerSnapshot BestCurrent(JobSlot slot, out int score)
        {
            VillagerSnapshot best = null;
            score = 0;

            foreach (var villager in slot.Current)
            {
                var value = RuleEngine.Score(villager, slot.Rule);
                if (best == null
                    || value > score
                    || (value == score && string.Compare(villager.StableId ?? string.Empty, best.StableId ?? string.Empty, StringComparison.Ordinal) < 0))
                {
                    best = villager;
                    score = value;
                }
            }

            return best;
        }

        // 单轮贪心：secondPass=false 只处理空闲村民，true 只处理已占岗村民
        void RecommendPass(
            List<CandidatePair> pairs,
            Dictionary<VillagerSnapshot, JobSlot> occupiedBy,
            HashSet<VillagerSnapshot> usedVillagers,
            HashSet<JobSlot> filledSlots,
            bool secondPass)
        {
            foreach (var pair in pairs)
            {
                var slot = pair.Slot;
                var villager = pair.Villager;

                if (filledSlots.Contains(slot) || usedVillagers.Contains(villager))
                {
                    continue;
                }

                occupiedBy.TryGetValue(villager, out var current);

                // 已经在这个岗位上的人不需要再推荐
                if (current == slot)
                {
                    continue;
                }

                var isOccupied = current != null;
                if (isOccupied != secondPass)
                {
                    continue;
                }

                var hasRoom = slot.Current.Count < slot.Capacity;
                var currentMax = MaxCurrent(slot);

                // 满员：容量 1 走替换；容量 > 1 只有存在 0 分在岗者时才替换
                if (!hasRoom)
                {
                    if (slot.Capacity > 1 && !HasZeroMember(slot))
                    {
                        continue;
                    }

                    // 不降级换人
                    if (currentMax >= pair.Score)
                    {
                        continue;
                    }
                }
                else if (slot.Capacity > 1)
                {
                    // 增员必须严格高于该聚落现有最高分：
                    // 同分（含推荐人带负面词条的情况）一律不推荐，保持原岗位不动
                    if (pair.Score <= currentMax)
                    {
                        continue;
                    }
                }

                if (secondPass && current != null)
                {
                    // 锁定岗位的人保持原地
                    if (current.Locked)
                    {
                        continue;
                    }

                    // 同岗位族不互相拆人（替代原来的同帽型判断）
                    var targetFamily = FamilyOf(slot);
                    var sourceFamily = FamilyOf(current);
                    if (!string.IsNullOrEmpty(targetFamily)
                        && string.Equals(targetFamily, sourceFamily, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var targetTier = TierOf(slot);
                    var sourceTier = TierOf(current);

                    // 高档不下降：来源档位更高（数字更小）时禁止
                    if (targetTier > 0 && sourceTier > 0 && sourceTier < targetTier)
                    {
                        continue;
                    }

                    // 同档替换需 ≥ 10 分差；增员不套该阈值
                    if (targetTier > 0 && sourceTier == targetTier && !hasRoom && pair.Score - currentMax < 10)
                    {
                        continue;
                    }
                }

                // 来源补位：抽走最后一人且来源没有接替者时，必须能找到空闲占位者
                VillagerSnapshot placeholder = null;
                if (current != null
                    && current.Current.Count <= 1
                    && current.Recommended == null
                    && !filledSlots.Contains(current))
                {
                    placeholder = FindPlaceholder(current, usedVillagers, occupiedBy);
                    if (placeholder == null)
                    {
                        continue;
                    }
                }

                slot.Recommended = villager;
                slot.RecommendedScore = pair.Score;
                slot.RecommendedOccupied = isOccupied;
                slot.RecommendedCurrentDisplay = isOccupied ? current.Display : null;
                slot.RecommendedInPlace = false;
                slot.RecommendedPlaceholder = false;

                filledSlots.Add(slot);
                usedVillagers.Add(villager);

                if (placeholder != null)
                {
                    SlotPlaceholders[current] = placeholder;
                    usedVillagers.Add(placeholder);
                }
            }
        }

        // 岗位档位：1 高档、2 中档、3 低档、0 不参与
        // 装备规划复用同一套档位，避免两处口径不一致
        internal static int TierOf(JobSlot slot)
        {
            var name = slot.Display ?? string.Empty;
            if (name.IndexOf("厕所", StringComparison.Ordinal) >= 0)
            {
                return 3;
            }

            if (name.IndexOf("木桌", StringComparison.Ordinal) >= 0
                || name.IndexOf("商店", StringComparison.Ordinal) >= 0)
            {
                return 2;
            }

            switch (slot.Rule?.Id)
            {
                case "lumberjack":
                case "mining":
                case "agriculture":
                case "livestock":
                case "fishing":
                case "craft":
                case "patrol":
                case "watchtower":
                case "ballista":
                    return 1;
                default:
                    return 0;
            }
        }

        // 档位排序权重：高档先，未定档最后
        static int TierRank(int tier)
        {
            return tier <= 0 ? 9 : tier;
        }

        // 岗位族：优先用规则 id；无规则建筑按名称归类
        static string FamilyOf(JobSlot slot)
        {
            if (slot.Rule != null)
            {
                return slot.Rule.Id;
            }

            var name = slot.Display ?? string.Empty;
            if (name.IndexOf("木桌", StringComparison.Ordinal) >= 0)
            {
                return "desk";
            }

            if (name.IndexOf("商店", StringComparison.Ordinal) >= 0)
            {
                return "shop";
            }

            if (name.IndexOf("厕所", StringComparison.Ordinal) >= 0)
            {
                return "toilet";
            }

            return null;
        }

        // 本岗位在岗者里的最高分
        static int MaxCurrent(JobSlot slot)
        {
            var max = 0;
            if (slot.Rule == null)
            {
                return 0;
            }

            foreach (var member in slot.Current)
            {
                var value = RuleEngine.Score(member, slot.Rule);
                if (value > max)
                {
                    max = value;
                }
            }

            return max;
        }

        // 是否存在 0 分（或负分）在岗者，容量 > 1 时用于判断是否值得替换
        static bool HasZeroMember(JobSlot slot)
        {
            if (slot.Rule == null)
            {
                return false;
            }

            foreach (var member in slot.Current)
            {
                if (RuleEngine.Score(member, slot.Rule) <= 0)
                {
                    return true;
                }
            }

            return false;
        }

        // 占位者：只用空闲村民（组合最多两步），排序为 负面多 → 价值低 → 稳定 ID
        VillagerSnapshot FindPlaceholder(
            JobSlot source,
            HashSet<VillagerSnapshot> usedVillagers,
            Dictionary<VillagerSnapshot, JobSlot> occupiedBy)
        {
            var negatives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var positives = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Config != null && Config.Rules != null)
            {
                foreach (var rule in Config.Rules)
                {
                    if (rule.NegativeAttributes != null)
                    {
                        foreach (var key in rule.NegativeAttributes.Keys)
                        {
                            negatives.Add(GameReflect.NormalizeAttributeKey(key));
                        }
                    }

                    if (rule.Attributes != null)
                    {
                        foreach (var key in rule.Attributes)
                        {
                            positives.Add(GameReflect.NormalizeAttributeKey(key));
                        }
                    }
                }
            }

            VillagerSnapshot best = null;
            var bestNeg = int.MinValue;
            var bestValue = int.MaxValue;

            foreach (var villager in Villagers)
            {
                if (usedVillagers.Contains(villager)
                    || occupiedBy.ContainsKey(villager)
                    || source.Current.Contains(villager))
                {
                    continue;
                }

                var neg = 0;
                if (villager.Attributes != null)
                {
                    foreach (var key in villager.Attributes)
                    {
                        var normalized = GameReflect.NormalizeAttributeKey(key);
                        if (negatives.Contains(normalized))
                        {
                            neg++;
                        }
                        else if (positives.Contains(normalized))
                        {
                            neg--;
                        }
                    }
                }

                var value = 0;
                if (Config != null && Config.Rules != null)
                {
                    foreach (var rule in Config.Rules)
                    {
                        var score = RuleEngine.Score(villager, rule);
                        if (score > value)
                        {
                            value = score;
                        }
                    }
                }

                if (best == null
                    || neg > bestNeg
                    || (neg == bestNeg && value < bestValue)
                    || (neg == bestNeg && value == bestValue
                        && string.Compare(villager.StableId ?? string.Empty, best.StableId ?? string.Empty, StringComparison.Ordinal) < 0))
                {
                    best = villager;
                    bestNeg = neg;
                    bestValue = value;
                }
            }

            return best;
        }

        // 数据缺失提示：明确指出缺哪一类
        void BuildMissingHint()
        {
            if (!WorkplacesOk && !VillagersOk)
            {
                MissingHint = "未读到岗位与村民数据：请先进入存档；已进入存档请按 F6 诊断并查看 BepInEx 日志。";
                return;
            }

            if (!WorkplacesOk)
            {
                MissingHint = "未读到岗位数据（Game.SceneManager.CurrentField.ObjectDataList 为空或没有工作点）；已读到村民 "
                    + Villagers.Count + " 人。";
                return;
            }

            if (!VillagersOk)
            {
                MissingHint = "未读到村民数据（Game.Chara.CharaList 为空）；已读到岗位 " + Slots.Count + " 个。";
                return;
            }

            if (Slots.All(slot => slot.Rule == null))
            {
                MissingHint = "已读到岗位 " + Slots.Count + " 个，但没有任何岗位匹配到分配规则（建筑名不在规则关键词表里）。";
            }
        }

        // 行内结果只保留短原因，完整说明放在 LastMessage
        static string Shorten(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return "";
            }

            return text.Length <= 18 ? text : text.Substring(0, 18) + "…";
        }

        // 规则 id -> 配置规则
        static AssignRule FindRule(RuleConfig config, string ruleId)
        {
            if (config == null || config.Rules == null || string.IsNullOrEmpty(ruleId))
            {
                return null;
            }

            foreach (var rule in config.Rules)
            {
                if (string.Equals(rule.Id, ruleId, StringComparison.OrdinalIgnoreCase))
                {
                    return rule;
                }
            }

            return null;
        }

        // 贪心排序用的候选项
        sealed class CandidatePair
        {
            public JobSlot Slot;
            public VillagerSnapshot Villager;
            public int Score;

            // 同分决胜预计算结果：0=匹配/保持，1=否
            public int HatMatch;
            public int Hold;
            public int MatchCount;

            // 全局分配顺序预计算：档位、相对当前最高分差、是否已占岗
            public int Tier;
            public int Delta;
            public int Busy;

            // 来源是否为负面岗（厕所）：0 表示是，优先分配占位者
            public int SourceNeg;
        }
    }
}
