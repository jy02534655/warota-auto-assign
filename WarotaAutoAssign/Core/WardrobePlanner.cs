using System;
using System.Collections.Generic;
using System.Linq;

namespace WarotaAutoAssign.Core
{
    // 岗位族：决定装备评分偏重生产还是战斗
    internal enum WardrobeJobKind
    {
        // 战斗岗：巡逻 / 瞭望 / 弩炮 / 守卫
        Combat = 0,
        // 制作岗：裁缝 / 铁匠 / 木工 / 料理
        Craft = 1,
        // 采集岗：伐木 / 采矿 / 农业 / 畜牧 / 渔业
        Gather = 2,
        // 其他在岗
        Other = 3,
        // 空闲村民
        Idle = 4
    }

    // 单个槽位的换装建议（穿前 → 穿后）
    internal sealed class WardrobeSlotChange
    {
        // PartsSlotTypes 目标槽：上衣 0 / 裤子 6 / 鞋 7 / 护符 12
        public int Slot;

        // 槽位中文名
        public string SlotName;

        // 穿前物品 id，0 表示空槽
        public int BeforeItemId;

        // 穿前物品名
        public string BeforeName;

        // 穿前强化等级
        public int BeforeRank;

        // 穿后物品 id，0 表示清空
        public int AfterItemId;

        // 穿后物品名
        public string AfterName;

        // 穿后强化等级
        public int AfterRank;

        // 是否从背包取（否则是保留当前）
        public bool FromBackpack;
    }

    // 单个村民的推荐结果
    internal sealed class WardrobePlanEntry
    {
        // 对应村民
        public VillagerSnapshot Villager;

        // 穿前快照
        public VillagerWardrobe Wardrobe;

        // 需要执行的槽位变化（空表示保持现状）
        public readonly List<WardrobeSlotChange> Changes = new List<WardrobeSlotChange>();

        // 属性变化合计（穿后 − 穿前）
        public int DeltaAtk;
        public int DeltaMag;
        public int DeltaDef;
        public int DeltaLife;

        // 岗位族，仅用于排序与评分展示
        public WardrobeJobKind Kind;

        // 推荐列展示文本
        public string RecommendText;

        // 变化列展示文本
        public string DeltaText;

        // 条件/连体等提示
        public string Note;

        // 分配优先级（数字越小越先拿装备）
        public int Priority;

        // 是否有变化
        public bool Changed
        {
            get { return Changes.Count > 0; }
        }
    }

    // 一次服装推荐计划：推荐、预览、执行共用这一份
    internal sealed class WardrobePlan
    {
        // 与扫描顺序一致的村民条目
        public readonly List<WardrobePlanEntry> Entries = new List<WardrobePlanEntry>();

        // 需要换装的村民数
        public int ChangeCount;

        // 需要执行的槽位变化总数
        public int SlotChangeCount;

        // 全村民属性变化合计
        public int DeltaAtk;
        public int DeltaMag;
        public int DeltaDef;
        public int DeltaLife;

        // 顶部摘要
        public string Summary;

        // 预览文本（第一次点击按钮时显示）
        public string PreviewText()
        {
            return "推荐服装：" + ChangeCount + " 人可提升，需换 " + SlotChangeCount + " 件；属性变化 "
                + FormatDelta(DeltaAtk, DeltaMag, DeltaDef, DeltaLife);
        }

        // 属性变化格式化：只在非 0 时输出
        public static string FormatDelta(int atk, int mag, int def, int life)
        {
            var parts = new List<string>();
            if (atk != 0) { parts.Add("攻" + Signed(atk)); }
            if (mag != 0) { parts.Add("魔" + Signed(mag)); }
            if (def != 0) { parts.Add("防" + Signed(def)); }
            if (life != 0) { parts.Add("体" + Signed(life)); }
            return parts.Count == 0 ? "无变化" : string.Join(" ", parts);
        }

        // 正数补 +，负数自带 -
        static string Signed(int value)
        {
            return value > 0 ? "+" + value : value.ToString();
        }
    }

    // 村民服装推荐：只读计算，不写游戏
    internal static class WardrobePlanner
    {
        // 有属性装备槽（护符实际落点已实测为槽 12）
        public const int SlotBody = WardrobeScanner.SlotBody;
        public const int SlotLeg = WardrobeScanner.SlotLeg;
        public const int SlotShoes = WardrobeScanner.SlotShoes;
        public const int SlotCharm = WardrobeScanner.SlotAcces1;

        // 换装收益阈值：非空槽要被替换，新分必须高出的分数
        const int ReplaceThreshold = 3;

        // 帽型枚举名 → 数值（用于判断 innerRequestHatType 条件是否满足）
        static readonly Dictionary<string, int> HatTypeValues = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            { "Clear", -1 }, { "None", 0 }, { "Lumberjack", 1 }, { "Farmer", 2 }, { "DairyFarmer", 3 },
            { "Ingenuity", 4 }, { "Chef", 5 }, { "Blacksmith", 6 }, { "Mastersmith", 7 }, { "Tailor", 8 },
            { "Carpenter", 9 }, { "Merchant", 10 }, { "Brawler", 11 }, { "Warrior", 12 }, { "Knight", 13 },
            { "HeavyKnight", 14 }, { "Hero", 15 }, { "Thief", 16 }, { "Assassin", 17 }, { "Ninja", 18 },
            { "Mage", 19 }, { "Magician", 20 }, { "Wizard", 21 }, { "Sage", 22 }, { "Saint", 23 },
            { "Hunter", 24 }, { "Ranger", 25 }, { "Sniper", 26 }
        };

        // 计算推荐计划：board 提供岗位，wardrobes 提供穿前状态
        public static WardrobePlan Compute(JobBoard board, List<VillagerWardrobe> wardrobes)
        {
            var plan = new WardrobePlan();
            if (wardrobes == null || wardrobes.Count == 0)
            {
                plan.Summary = "推荐服装：未读取装备数据（按 F5 重新扫描）";
                return plan;
            }

            // 岗位键 → 岗位，用于判断村民当前干什么
            var slotByKey = new Dictionary<string, JobSlot>(StringComparer.OrdinalIgnoreCase);
            if (board != null)
            {
                foreach (var slot in board.Slots)
                {
                    if (!string.IsNullOrEmpty(slot.Key))
                    {
                        slotByKey[slot.Key] = slot;
                    }
                }
            }

            // 背包快照：itemId → 数量
            var backpack = VillagerScanner.SnapshotInventory();

            // 剩余可用数量：同一件唯一装备不能同时给两个人
            var remaining = new Dictionary<int, int>(backpack);

            // 按槽位整理背包候选
            var candidates = BuildCandidates(backpack);

            // 先建立条目（保持界面顺序），再按优先级分配
            foreach (var wardrobe in wardrobes)
            {
                var entry = new WardrobePlanEntry
                {
                    Villager = wardrobe.Villager,
                    Wardrobe = wardrobe,
                    Kind = KindOf(wardrobe.Villager, slotByKey),
                    RecommendText = "保持",
                    DeltaText = "—"
                };
                entry.Priority = (int)entry.Kind;
                plan.Entries.Add(entry);
            }

            // 优先级：战斗 > 制作 > 采集 > 其他 > 空闲，同级按 StableId 稳定排序
            var ordered = plan.Entries
                .OrderBy(e => e.Priority)
                .ThenBy(e => e.Villager == null ? "" : (e.Villager.StableId ?? e.Villager.Name ?? ""), StringComparer.Ordinal)
                .ToList();

            foreach (var entry in ordered)
            {
                ProcessEntry(entry, candidates, remaining);
                plan.ChangeCount += entry.Changed ? 1 : 0;
                plan.SlotChangeCount += entry.Changes.Count;
                plan.DeltaAtk += entry.DeltaAtk;
                plan.DeltaMag += entry.DeltaMag;
                plan.DeltaDef += entry.DeltaDef;
                plan.DeltaLife += entry.DeltaLife;
            }

            plan.Summary = "推荐服装：" + plan.ChangeCount + " 人可提升 / 需换 " + plan.SlotChangeCount
                + " 件 | 属性变化 " + WardrobePlan.FormatDelta(plan.DeltaAtk, plan.DeltaMag, plan.DeltaDef, plan.DeltaLife);
            return plan;
        }

        // 背包候选分槽
        sealed class CandidatePool
        {
            // 只占上衣的普通上衣
            public readonly List<WardrobeSlotInfo> Body = new List<WardrobeSlotInfo>();

            // 占上衣+裤子的连体/套装
            public readonly List<WardrobeSlotInfo> Combined = new List<WardrobeSlotInfo>();

            // 裤子
            public readonly List<WardrobeSlotInfo> Leg = new List<WardrobeSlotInfo>();

            // 鞋
            public readonly List<WardrobeSlotInfo> Shoes = new List<WardrobeSlotInfo>();

            // 护符
            public readonly List<WardrobeSlotInfo> Charm = new List<WardrobeSlotInfo>();

            // 外观饰品件数（只读展示，不参与推荐）
            public int CosmeticCount;
        }

        // 把背包物品按槽位分类；无属性、890 饰品、测试戒指全部排除
        static CandidatePool BuildCandidates(Dictionary<int, int> backpack)
        {
            var pool = new CandidatePool();
            foreach (var pair in backpack)
            {
                if (pair.Value <= 0)
                {
                    continue;
                }

                var itemId = pair.Key;
                var prefix = itemId / 1000;

                // 外观饰品只统计不参与评分
                if (prefix == 890)
                {
                    pool.CosmeticCount += pair.Value;
                    continue;
                }

                // 测试/作弊戒指与异常条目直接排除
                if (itemId >= 899997 || itemId == 600500)
                {
                    continue;
                }

                var info = WardrobeScanner.ReadItemInfo(itemId);
                if (!info.HasStats)
                {
                    continue;
                }

                // Acces 段按前缀区分护符与饰品，其余按 ItemParamData.Type
                if (prefix == 893 || prefix == 895 || prefix == 896 || prefix == 897 || prefix == 898)
                {
                    pool.Charm.Add(info);
                    continue;
                }

                switch (info.ItemType)
                {
                    case 45:
                        // 上衣：连体/套装单独成池，避免和裤子重复占格
                        if (info.IsCombined)
                        {
                            pool.Combined.Add(info);
                        }
                        else
                        {
                            pool.Body.Add(info);
                        }
                        break;
                    case 46:
                        pool.Leg.Add(info);
                        break;
                    case 47:
                        pool.Shoes.Add(info);
                        break;
                    case 48:
                        // 非护符段的 Acces 视为外观，不参与推荐
                        break;
                }
            }

            return pool;
        }

        // 处理单个村民：上衣/裤子成组比较，鞋与护符各自比较
        static void ProcessEntry(WardrobePlanEntry entry, CandidatePool pool, Dictionary<int, int> remaining)
        {
            var wardrobe = entry.Wardrobe;
            var hatType = CurrentHatType(wardrobe.Villager);

            // 当前四槽
            var curBody = wardrobe.Body;
            var curLeg = wardrobe.Leg;
            var curShoes = wardrobe.Shoes;
            var curCharm = wardrobe.Charm;

            // 穿前分数：连体上衣已包含裤子收益，不再重复计裤子
            var baselineBody = Score(entry, curBody, hatType);
            var baselineLeg = curBody != null && curBody.IsCombined ? 0 : Score(entry, curLeg, hatType);
            var baselinePair = baselineBody + baselineLeg;

            // 普通上衣（含当前非连体上衣）+ 裤子（当前上衣连体时不可用）
            var bestBody = Best(entry, hatType, curBody != null && !curBody.IsCombined ? curBody : null, pool.Body, remaining);
            var bestLeg = Best(entry, hatType, curBody == null || !curBody.IsCombined ? curLeg : null, pool.Leg, remaining);
            var normalScore = Score(entry, bestBody, hatType) + Score(entry, bestLeg, hatType);

            // 连体/套装（含当前连体上衣）
            var bestCombined = Best(entry, hatType, curBody != null && curBody.IsCombined ? curBody : null, pool.Combined, remaining);
            var combinedScore = Score(entry, bestCombined, hatType);

            WardrobeSlotInfo chosenBody;
            WardrobeSlotInfo chosenLeg;
            int newPairScore;
            if (bestCombined != null && combinedScore >= normalScore)
            {
                chosenBody = bestCombined;
                chosenLeg = null;
                newPairScore = combinedScore;
            }
            else
            {
                chosenBody = bestBody;
                chosenLeg = bestLeg;
                newPairScore = normalScore;
            }

            // 空槽直接填；非空槽要高过阈值才换，避免反复换装
            var pairEmpty = (curBody == null || curBody.ItemId <= 0) && (curLeg == null || curLeg.ItemId <= 0);
            var pairImprove = pairEmpty ? newPairScore > baselinePair : newPairScore > baselinePair + ReplaceThreshold;
            if (!pairImprove)
            {
                chosenBody = curBody;
                chosenLeg = curLeg;
            }

            // 记录上衣/裤子变化；切换连体上衣时允许清空裤子槽
            var combinedInvolved = (chosenBody != null && chosenBody.IsCombined) || (curBody != null && curBody.IsCombined);
            ApplyChange(entry, SlotBody, "上衣", curBody, chosenBody, false, remaining);
            ApplyChange(entry, SlotLeg, "裤子", curLeg, chosenLeg, combinedInvolved, remaining);

            // 鞋：单独比较，未过阈值就保持当前
            var bestShoes = Best(entry, hatType, curShoes, pool.Shoes, remaining);
            var chosenShoes = curShoes;
            var shoesEmpty = curShoes == null || curShoes.ItemId <= 0;
            if ((shoesEmpty && Score(entry, bestShoes, hatType) > 0)
                || Score(entry, bestShoes, hatType) > Score(entry, curShoes, hatType) + ReplaceThreshold)
            {
                chosenShoes = bestShoes;
                ApplyChange(entry, SlotShoes, "鞋", curShoes, bestShoes, false, remaining);
            }

            // 护符：单独比较，落点固定槽 12
            var bestCharm = Best(entry, hatType, curCharm, pool.Charm, remaining);
            var chosenCharm = curCharm;
            var charmEmpty = curCharm == null || curCharm.ItemId <= 0;
            if ((charmEmpty && Score(entry, bestCharm, hatType) > 0)
                || Score(entry, bestCharm, hatType) > Score(entry, curCharm, hatType) + ReplaceThreshold)
            {
                chosenCharm = bestCharm;
                ApplyChange(entry, SlotCharm, "护符", curCharm, bestCharm, false, remaining);
            }

            // 汇总属性变化：只按真正会执行的装备计算
            FillDelta(entry, curBody, curLeg, curShoes, curCharm, chosenBody, chosenLeg, chosenShoes, chosenCharm);

            // 推荐列与提示
            entry.RecommendText = BuildRecommendText(entry);
            entry.DeltaText = entry.DeltaAtk == 0 && entry.DeltaMag == 0 && entry.DeltaDef == 0 && entry.DeltaLife == 0
                ? "—"
                : WardrobePlan.FormatDelta(entry.DeltaAtk, entry.DeltaMag, entry.DeltaDef, entry.DeltaLife);
            entry.Note = BuildNote(entry, chosenBody, chosenLeg, chosenShoes, chosenCharm, hatType);
        }

        // 记录一个槽位的实际变化，并从背包余量中扣减
        static void ApplyChange(WardrobePlanEntry entry, int slot, string slotName, WardrobeSlotInfo before, WardrobeSlotInfo after, bool clearLegAllowed, Dictionary<int, int> remaining)
        {
            var beforeId = before == null ? 0 : before.ItemId;
            var afterId = after == null ? 0 : after.ItemId;

            // 裤子槽：连体上衣会占用裤子格，需要显式清空原来的裤子
            if (slot == SlotLeg && afterId == 0 && beforeId > 0 && !clearLegAllowed)
            {
                return;
            }

            if (beforeId == afterId)
            {
                return;
            }

            // 目标为 0 时是清空；清空只可能发生在连体上衣切换
            if (afterId == 0 && slot != SlotLeg)
            {
                return;
            }

            var fromBackpack = afterId > 0 && beforeId != afterId;
            if (fromBackpack)
            {
                int left;
                if (!remaining.TryGetValue(afterId, out left) || left <= 0)
                {
                    return;
                }

                remaining[afterId] = left - 1;
            }

            entry.Changes.Add(new WardrobeSlotChange
            {
                Slot = slot,
                SlotName = slotName,
                BeforeItemId = beforeId,
                BeforeName = before == null ? "—" : before.ItemName,
                BeforeRank = before == null ? 0 : before.Rank,
                AfterItemId = afterId,
                AfterName = after == null ? "空" : after.ItemName,
                AfterRank = after == null ? 0 : after.Rank,
                FromBackpack = fromBackpack
            });
        }

        // 汇总穿前/穿后属性差
        static void FillDelta(WardrobePlanEntry entry,
            WardrobeSlotInfo curBody, WardrobeSlotInfo curLeg, WardrobeSlotInfo curShoes, WardrobeSlotInfo curCharm,
            WardrobeSlotInfo newBody, WardrobeSlotInfo newLeg, WardrobeSlotInfo newShoes, WardrobeSlotInfo newCharm)
        {
            var before = Sum(curBody, curLeg, curShoes, curCharm);
            var after = Sum(newBody, newLeg, newShoes, newCharm);
            entry.DeltaAtk = after[0] - before[0];
            entry.DeltaMag = after[1] - before[1];
            entry.DeltaDef = after[2] - before[2];
            entry.DeltaLife = after[3] - before[3];
        }

        // 四槽属性合计：攻 / 魔 / 防 / 体
        static int[] Sum(params WardrobeSlotInfo[] slots)
        {
            var result = new int[4];
            foreach (var slot in slots)
            {
                if (slot == null || slot.ItemId <= 0)
                {
                    continue;
                }

                result[0] += slot.Atk;
                result[1] += slot.Mag;
                result[2] += slot.Def;
                result[3] += slot.Life;
            }

            return result;
        }

        // 推荐列文本：只列变化的槽
        static string BuildRecommendText(WardrobePlanEntry entry)
        {
            if (!entry.Changed)
            {
                return "保持";
            }

            var parts = new List<string>();
            foreach (var change in entry.Changes)
            {
                // 清空裤子时用“—”，避免看起来像推荐了空物品
                parts.Add(change.SlotName + "→" + (change.AfterItemId > 0 ? change.AfterName : "空"));
            }

            return string.Join(" ", parts);
        }

        // 提示文本：连体与帽子条件未满足等
        static string BuildNote(WardrobePlanEntry entry, WardrobeSlotInfo body, WardrobeSlotInfo leg, WardrobeSlotInfo shoes, WardrobeSlotInfo charm, int hatType)
        {
            var notes = new List<string>();
            if (body != null && body.IsCombined)
            {
                notes.Add("连体占上衣+裤子");
            }

            foreach (var item in new[] { body, leg, shoes, charm })
            {
                if (item != null && item.ItemId > 0 && item.RequestHat != 0 && item.RequestHat != hatType)
                {
                    notes.Add(item.ItemName + " 需帽型 " + item.RequestHat + "，当前 " + hatType + "，条件效果不计");
                }
            }

            return notes.Count == 0 ? null : string.Join("；", notes);
        }

        // 在“当前物品 + 背包候选”里取分数最高者
        static WardrobeSlotInfo Best(WardrobePlanEntry entry, int hatType, WardrobeSlotInfo current, List<WardrobeSlotInfo> pool, Dictionary<int, int> remaining)
        {
            var best = current;
            var bestScore = Score(entry, current, hatType);

            foreach (var item in pool)
            {
                int left;
                if (!remaining.TryGetValue(item.ItemId, out left) || left <= 0)
                {
                    continue;
                }

                var score = Score(entry, item, hatType);
                if (score > bestScore)
                {
                    best = item;
                    bestScore = score;
                }
            }

            return best;
        }

        // 单件装备对某个村民的评分：基础属性 + 附加效果
        static int Score(WardrobePlanEntry entry, WardrobeSlotInfo item, int hatType)
        {
            if (item == null || item.ItemId <= 0)
            {
                return 0;
            }

            var kind = entry.Kind;
            int score;

            // 基础属性权重：战斗岗看攻防，生产岗看生存，空闲岗只看总量
            switch (kind)
            {
                case WardrobeJobKind.Combat:
                    score = item.Atk * 4 + item.Mag * 3 + item.Def * 3 + item.Life;
                    break;
                case WardrobeJobKind.Craft:
                case WardrobeJobKind.Gather:
                    score = item.Def * 2 + item.Life / 2 + (item.Atk + item.Mag) / 2;
                    break;
                default:
                    score = item.Atk + item.Mag + item.Def + item.Life / 2;
                    break;
            }

            // 条件效果：需要帽型但当前帽子不匹配时，只保留基础属性
            var effectActive = item.RequestHat == 0 || item.RequestHat == hatType;
            if (!effectActive)
            {
                return score;
            }

            // 附加效果按岗位族加权
            switch (item.EffType)
            {
                case 1: // DamageUp
                case 5: // MagicDamageUp
                    score += kind == WardrobeJobKind.Combat ? 10 : 0;
                    break;
                case 2: // WorkSpeedUp
                    score += kind == WardrobeJobKind.Gather || kind == WardrobeJobKind.Craft ? 10 : 3;
                    break;
                case 3: // CraftSpeedUp
                    score += kind == WardrobeJobKind.Craft ? 10 : 2;
                    break;
                case 4: // DamageTakenDown
                    score += kind == WardrobeJobKind.Combat ? 8 : 3;
                    break;
                case 6: // SatDecreaseSpeedDown
                    score += kind == WardrobeJobKind.Gather || kind == WardrobeJobKind.Craft ? 5 : 0;
                    break;
                case 7: // MoveSpeedUp
                    score += 4;
                    break;
                case 8: // ShateShoes
                case 9: // SpikeShoes
                case 10: // FireResistShoes
                    score += 2;
                    break;
                case 11: // Atk2Mag
                    score += kind == WardrobeJobKind.Combat ? 5 : 0;
                    break;
            }

            // 护符效果：TypeParam 非 0 时按战斗向加分
            if (item.TypeParam != 0)
            {
                score += kind == WardrobeJobKind.Combat ? 8 : 3;
            }

            return score;
        }

        // 读当前帽子对应的 HatTypes 数值
        static int CurrentHatType(VillagerSnapshot villager)
        {
            if (villager == null || villager.Instance == null)
            {
                return 0;
            }

            var state = VillagerScanner.ReadHatState(villager.Instance);
            if (state == null || !state.HasHat || string.IsNullOrEmpty(state.TypeName))
            {
                return 0;
            }

            int value;
            return HatTypeValues.TryGetValue(state.TypeName, out value) ? value : 0;
        }

        // 判断村民岗位族：优先用岗位展示名与规则帽型
        static WardrobeJobKind KindOf(VillagerSnapshot villager, Dictionary<string, JobSlot> slotByKey)
        {
            if (villager == null)
            {
                return WardrobeJobKind.Idle;
            }

            JobSlot slot = null;
            if (!string.IsNullOrEmpty(villager.CurrentWorkLayer) && villager.CurrentWorkAddr > 0)
            {
                slotByKey.TryGetValue(villager.CurrentWorkLayer + ":" + villager.CurrentWorkAddr, out slot);
            }

            if (slot == null)
            {
                return WardrobeJobKind.Idle;
            }

            var text = (slot.Display ?? "") + " " + (slot.RuleId ?? "") + " " + (slot.Rule == null ? "" : (slot.Rule.Work ?? ""))
                + " " + (slot.Rule == null ? "" : (slot.Rule.Hat ?? ""));

            // 战斗相关关键词
            if (ContainsAny(text, "巡逻", "瞭望", "弩炮", "守卫", "战斗", "士兵", "骑士", "Warrior", "Knight", "Hunter", "Brawler", "Mage", "Ranger", "Sniper", "Thief", "Assassin", "Ninja", "Sage", "Saint"))
            {
                return WardrobeJobKind.Combat;
            }

            // 制作相关关键词
            if (ContainsAny(text, "制作", "裁缝", "铁匠", "木工", "料理", "烹饪", "工匠", "Tailor", "Blacksmith", "Carpenter", "Chef", "Mastersmith", "Ingenuity", "Craft"))
            {
                return WardrobeJobKind.Craft;
            }

            // 采集相关关键词
            if (ContainsAny(text, "伐木", "采矿", "农业", "畜牧", "渔业", "种植", "采集", "Lumberjack", "Farmer", "Dairy", "Mine", "Fish"))
            {
                return WardrobeJobKind.Gather;
            }

            return WardrobeJobKind.Other;
        }

        // 文本包含任一关键词
        static bool ContainsAny(string text, params string[] keywords)
        {
            foreach (var keyword in keywords)
            {
                if (text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
