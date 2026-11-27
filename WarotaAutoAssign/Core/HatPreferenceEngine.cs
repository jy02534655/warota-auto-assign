using System;
using System.Collections.Generic;
using System.Linq;

namespace WarotaAutoAssign.Core
{
    // 村民视角的战斗向帽子偏好规则（与岗位帽无关，只用于展示推荐）
    public class VillagerHatRule
    {
        // 规则 id
        public string Id { get; set; }

        // 展示名，例如“弓箭手”
        public string DisplayName { get; set; }

        // 目标帽子，写 HatTypes 枚举名（Hunter / Warrior / Mage）
        public string Hat { get; set; }

        // 类别：Attack / Defense / Magic
        public string Category { get; set; }

        // 命中的正面特性
        public List<string> Attributes { get; set; } = new List<string>();

        // 特性权重（不写按 1 计）
        public Dictionary<string, int> AttributeWeights { get; set; } = new Dictionary<string, int>();

        // 出现任一这些特性就不适合该帽（例如弓箭手要求防御低）
        public List<string> ForbiddenAttributes { get; set; } = new List<string>();

        // 是否要求没有生产类特性
        public bool RequireNoProduction { get; set; }

        // 排除口径：strong（默认，仅强生产）/ weak / all / none
        public string ProductionExclude { get; set; } = "strong";

        // 规则整体权重
        public int Weight { get; set; } = 10;
    }

    // 单个村民的一顶候选帽
    internal sealed class HatRecommendation
    {
        public VillagerHatRule Rule;
        public int Score;
        public List<string> Matched = new List<string>();
        public string HatLabel;

        // 攻 / 防 / 魔
        public string CategoryLabel
        {
            get
            {
                var category = Rule == null ? null : Rule.Category;
                if (string.Equals(category, "Attack", StringComparison.OrdinalIgnoreCase))
                {
                    return "攻";
                }

                if (string.Equals(category, "Defense", StringComparison.OrdinalIgnoreCase))
                {
                    return "防";
                }

                if (string.Equals(category, "Magic", StringComparison.OrdinalIgnoreCase))
                {
                    return "魔";
                }

                return "其他";
            }
        }
    }

    // 村民帽偏好引擎：复用岗位规则的加权方式，但只读不写
    internal static class HatPreferenceEngine
    {
        // 生产类特性按口径取集合：strong（默认）/ weak / all / none
        public static HashSet<string> ProductionAttributeSet(RuleConfig config, string mode)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (config == null)
            {
                return result;
            }

            var keys = new List<string>();
            var normalizedMode = string.IsNullOrEmpty(mode) ? "strong" : mode.ToLowerInvariant();

            if (normalizedMode != "none")
            {
                if (normalizedMode == "weak")
                {
                    keys.AddRange(config.WeakProductionAttributes ?? new List<string>());
                }
                else if (normalizedMode == "all")
                {
                    keys.AddRange(config.StrongProductionAttributes ?? new List<string>());
                    keys.AddRange(config.WeakProductionAttributes ?? new List<string>());
                }
                else
                {
                    // 强生产为空时退回旧字段，兼容尚未迁移的配置
                    var strong = config.StrongProductionAttributes;
                    if (strong == null || strong.Count == 0)
                    {
                        keys.AddRange(config.ProductionAttributes ?? new List<string>());
                    }
                    else
                    {
                        keys.AddRange(strong);
                    }
                }
            }

            foreach (var attribute in keys)
            {
                var key = Normalize(attribute);
                if (!string.IsNullOrEmpty(key))
                {
                    result.Add(key);
                }
            }

            return result;
        }

        // 计算某个村民适合的所有帽子，按分数从高到低排序
        public static List<HatRecommendation> Recommend(VillagerSnapshot villager, RuleConfig config)
        {
            var result = new List<HatRecommendation>();
            if (villager == null || villager.Attributes == null || config == null || config.VillagerHatRules == null)
            {
                return result;
            }

            foreach (var rule in config.VillagerHatRules)
            {
                if (rule == null || string.IsNullOrEmpty(rule.Hat))
                {
                    continue;
                }

                // 要求没有生产类特性；默认只看强生产，口径可在规则里配置
                if (rule.RequireNoProduction)
                {
                    var production = ProductionAttributeSet(config, rule.ProductionExclude);
                    var hasProduction = villager.Attributes.Any(attribute => production.Contains(attribute));
                    if (hasProduction)
                    {
                        continue;
                    }
                }

                // 出现禁止特性直接排除（例如有防御特性就不推荐弓箭手）
                if (rule.ForbiddenAttributes != null)
                {
                    var forbidden = false;
                    foreach (var attribute in rule.ForbiddenAttributes)
                    {
                        if (villager.Attributes.Contains(Normalize(attribute)))
                        {
                            forbidden = true;
                            break;
                        }
                    }

                    if (forbidden)
                    {
                        continue;
                    }
                }

                // 要求没有生产类特性（已在上方按 ProductionExclude 判定）

                // 正面特性加权，命中的同时记录命中项
                var matched = new List<string>();
                var positive = 0;
                if (rule.Attributes != null)
                {
                    foreach (var attribute in rule.Attributes)
                    {
                        var key = Normalize(attribute);
                        if (string.IsNullOrEmpty(key) || !villager.Attributes.Contains(key))
                        {
                            continue;
                        }

                        matched.Add(key);
                        positive += rule.AttributeWeights != null && rule.AttributeWeights.TryGetValue(key, out var weight)
                            ? weight
                            : 1;
                    }
                }

                // 一项都没命中的规则不展示
                if (positive <= 0)
                {
                    continue;
                }

                var label = VillagerScanner.ResolveHatTypeItemName(rule.Hat);
                result.Add(new HatRecommendation
                {
                    Rule = rule,
                    Score = positive * Math.Max(1, rule.Weight),
                    Matched = matched,
                    HatLabel = string.IsNullOrEmpty(label) ? rule.Hat : label
                });
            }

            // 多类同时命中时按分数降序；同分按规则权重、再按 id 稳定排序
            return result
                .OrderByDescending(item => item.Score)
                .ThenByDescending(item => item.Rule.Weight)
                .ThenBy(item => item.Rule.Id ?? "", StringComparer.Ordinal)
                .ToList();
        }

        // 短名补全为 Attribute_ 前缀，与配置加载的规范化保持一致
        static string Normalize(string attribute)
        {
            if (string.IsNullOrEmpty(attribute))
            {
                return null;
            }

            return attribute.StartsWith("Attribute_", StringComparison.OrdinalIgnoreCase)
                ? attribute
                : "Attribute_" + attribute;
        }
    }
}
