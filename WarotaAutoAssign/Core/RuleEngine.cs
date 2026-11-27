using System;
using System.Collections.Generic;
using System.Linq;

namespace WarotaAutoAssign.Core
{
    // 决策引擎：只根据快照里的特性和配置规则打分，不接触游戏状态
    internal static class RuleEngine
    {
        // 当前存档里已存在的建筑对应的规则 id；为空时不做过滤
        public static HashSet<string> AvailableRuleIds { get; private set; } = new HashSet<string>();

        // 规则 id -> 建筑名称关键词（日文/中文都覆盖）
        static readonly Dictionary<string, string[]> RuleKeywords = new Dictionary<string, string[]>
        {
            { "lumberjack", new[] { "薪割", "伐木", "劈柴", "木こり" } },
            { "mining", new[] { "採掘", "采矿", "矿山", "鉱山", "挖掘" } },
            { "agriculture", new[] { "農作業", "农业", "农事", "畑" } },
            { "livestock", new[] { "家畜", "畜牧" } },
            { "fishing", new[] { "釣り", "漁", "钓鱼", "渔" } },
            { "craft", new[] { "クラフト", "制作", "作業台", "工作台", "木桌", "锅", "火炉", "篝火" } },
            { "patrol", new[] { "巡回", "巡逻", "聚落", "見回り", "見回", "警備" } },
            { "watchtower", new[] { "物見", "やぐら", "瞭望" } },
            { "ballista", new[] { "バリスタ", "弩炮" } }
        };

        // 根据建筑名称匹配规则 id（用于岗位实例归类）
        public static string MatchRuleId(string objectName)
        {
            if (string.IsNullOrEmpty(objectName))
            {
                return null;
            }

            foreach (var pair in RuleKeywords)
            {
                foreach (var keyword in pair.Value)
                {
                    if (objectName.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return pair.Key;
                    }
                }
            }

            return null;
        }

        // 根据场景里的建筑名称，计算哪些规则可选
        public static void UpdateAvailability(IEnumerable<string> objectNames)
        {
            var available = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = objectNames == null ? new List<string>() : objectNames.Where(n => !string.IsNullOrEmpty(n)).ToList();

            // 一个建筑名称都没读到时不启用过滤，避免把全部规则误隐藏
            if (names.Count == 0)
            {
                AvailableRuleIds = available;
                return;
            }

            foreach (var pair in RuleKeywords)
            {
                // 任意一个关键词出现在任意建筑名里，就认为该工作可用
                if (names.Any(name => pair.Value.Any(keyword => name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)))
                {
                    available.Add(pair.Key);
                }
            }

            AvailableRuleIds = available;
        }

        // 为每个村民挑选得分最高的规则
        public static void Decide(List<VillagerSnapshot> list, RuleConfig config)
        {
            foreach (var snap in list)
            {
                snap.Suggested = Choose(snap, config);
            }
        }

        // 单村民决策
        public static AssignRule Choose(VillagerSnapshot snap, RuleConfig config)
        {
            AssignRule best = null;
            var bestScore = 0;

            foreach (var rule in config.Rules)
            {
                // 存档里没有对应建筑时跳过该规则（兜底规则除外）
                if (config.OnlyExistingBuildings
                    && AvailableRuleIds.Count > 0
                    && !AvailableRuleIds.Contains(rule.Id))
                {
                    continue;
                }

                var matched = MatchedAttributes(snap, rule);
                if (matched.Count == 0)
                {
                    continue;
                }

                // all 模式要求全部命中，否则跳过
                if (string.Equals(rule.Match, "all", StringComparison.OrdinalIgnoreCase)
                    && matched.Count != rule.Attributes.Count)
                {
                    continue;
                }

                // 得分 = (正面权重之和 - 相关负面扣分) × 规则权重
                var score = Score(snap, rule);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = rule;
                }
            }

            // 一条都没命中时使用兜底规则
            return best ?? config.Fallback;
        }

        // 计算规则得分：(正面权重之和 - 相关负面扣分) × 规则权重
        public static int Score(VillagerSnapshot snap, AssignRule rule)
        {
            if (rule == null)
            {
                return 0;
            }

            // 正面特性按配置权重累加，未配置的按 1 计
            var positive = 0;
            foreach (var key in MatchedAttributes(snap, rule))
            {
                positive += rule.AttributeWeights != null && rule.AttributeWeights.TryGetValue(key, out var weight)
                    ? weight
                    : 1;
            }

            // 只扣规则明确列出的负面特性，其余负面特性视为与岗位无关
            var penalty = 0;
            if (rule.NegativeAttributes != null)
            {
                foreach (var pair in rule.NegativeAttributes)
                {
                    // 负面包也做键归一化，避免配置与游戏枚举拼写差异导致漏扣
                    if (snap.Attributes.Contains(GameReflect.NormalizeAttributeKey(pair.Key)))
                    {
                        penalty += pair.Value;
                    }
                }
            }

            return (positive - penalty) * Math.Max(1, rule.Weight);
        }

        // 计算某条规则命中的特性
        public static List<string> MatchedAttributes(VillagerSnapshot snap, AssignRule rule)
        {
            var result = new List<string>();
            if (rule == null || rule.Attributes == null)
            {
                return result;
            }

            foreach (var attribute in rule.Attributes)
            {
                // 规则侧键归一化后再与村民特性比对，兼容 Idylic / Idyllic 两种拼写
                var key = GameReflect.NormalizeAttributeKey(attribute);
                if (!string.IsNullOrEmpty(key) && snap.Attributes.Contains(key))
                {
                    result.Add(key);
                }
            }

            return result;
        }

        // 生成“建议理由”文本
        public static string BuildReason(VillagerSnapshot snap, RuleConfig config)
        {
            var rule = snap.Effective;
            if (rule == null)
            {
                return "无可用规则";
            }

            var matched = MatchedAttributes(snap, rule);

            // 兜底规则没有特性可列
            if (rule.Attributes == null || rule.Attributes.Count == 0)
            {
                return "未命中特性，按默认采集处理";
            }

            // 理由完全由实际命中项生成，不再加固定前缀
            var names = matched.Select(config.AttributeLabel).ToList();
            var text = names.Count > 0
                ? string.Join("、", names)
                : rule.DisplayName + "（未命中特性）";

            // 只展示真正产生的扣分项
            var negatives = new List<string>();
            if (rule.NegativeAttributes != null)
            {
                foreach (var pair in rule.NegativeAttributes)
                {
                    if (snap.Attributes.Contains(GameReflect.NormalizeAttributeKey(pair.Key)))
                    {
                        negatives.Add(config.AttributeLabel(pair.Key));
                    }
                }
            }

            if (negatives.Count > 0)
            {
                text += "；负面：" + string.Join("、", negatives);
            }

            return text + "（得分 " + Score(snap, rule) + "）";
        }
    }
}
