using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WarotaAutoAssign.Core
{
    // 六维计算结果：只存内存，P0 不参与任何决策
    internal sealed class DimensionResult
    {
        // 维度顺序固定，所有数组都按此顺序
        public static readonly string[] Dims = { "Farming", "Husbandry", "Gathering", "Crafting", "Combat", "Logistics" };

        // 正向原始分（只含正向特性与全局增益）
        public double[] RawPos = new double[Dims.Length];

        // 负分绝对值（未归一化）
        public double[] PenaltyRaw = new double[Dims.Length];

        // 归一化后的扣分（0-100）
        public double[] Penalty = new double[Dims.Length];

        // 最终维度分（0-100）
        public double[] DimScore = new double[Dims.Length];

        // Combat 数值通道的原值、归一值、数值部分
        public double AtkRaw;
        public double DefRaw;
        public double MagRaw;
        public double AtkNorm;
        public double DefNorm;
        public double MagNorm;
        public double NumPart;

        // 数值通道是否参与计算
        public bool NumericActive;
    }

    // K 推导结果与明细
    internal sealed class KContext
    {
        // 维度 -> K
        public Dictionary<string, double> K = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        // 推导明细（日志与 F6 共用）
        public string Detail = string.Empty;

        // 参与推导的 Confirmed 互斥组数量
        public int ConfirmedGroups;
    }

    // 维度评分器：P0 只计算、不生效
    internal static class DimensionScorer
    {
        // 亲和度缓存：村民名 + 规则 Id -> 维度向量
        static readonly Dictionary<string, Dictionary<string, double>> AffinityCache =
            new Dictionary<string, Dictionary<string, double>>(StringComparer.OrdinalIgnoreCase);

        // 推导 K：互斥组内取最大值后求和 + 未分组正向求和，负向不计
        public static KContext BuildK(RuleConfig config)
        {
            var context = new KContext();
            var model = config.DimensionModel;
            var production = new HashSet<string>(model.ProductionSet, StringComparer.OrdinalIgnoreCase);

            // 每个特性对指定维度的正向贡献
            Func<string, string, double> positive = (attribute, dim) =>
            {
                var sum = 0d;
                if (model.AttributeMap.TryGetValue(attribute, out var map))
                {
                    sum += Expand(map, dim, production);
                }

                if (model.GlobalBoosts.TryGetValue(attribute, out var boost))
                {
                    sum += Expand(boost, dim, production);
                }

                return sum;
            };

            // 只统计 Confirmed 组，组内成员去重
            var confirmed = model.MutualExclusionGroups
                .Where(g => g != null && g.Members != null && g.Members.Count >= 2
                    && string.Equals(g.Status, "Confirmed", StringComparison.OrdinalIgnoreCase))
                .ToList();
            context.ConfirmedGroups = confirmed.Count;

            var grouped = new HashSet<string>(confirmed.SelectMany(g => g.Members), StringComparer.OrdinalIgnoreCase);
            var allPositiveAttributes = model.AttributeMap.Keys
                .Concat(model.GlobalBoosts.Keys)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var detail = new StringBuilder();
            foreach (var dim in DimensionResult.Dims)
            {
                var expected = 0d;

                // 互斥组：组内取最大值，再跨组求和
                foreach (var group in confirmed)
                {
                    var max = 0d;
                    foreach (var member in group.Members)
                    {
                        max = Math.Max(max, positive(member, dim));
                    }

                    expected += max;
                }

                // 未分组正向特性：直接求和
                foreach (var attribute in allPositiveAttributes)
                {
                    if (grouped.Contains(attribute))
                    {
                        continue;
                    }

                    expected += positive(attribute, dim);
                }

                // Combat 数值通道已标定时，把数值权重上限计入 K（文档 §5.1）
                if (string.Equals(dim, "Combat", StringComparison.OrdinalIgnoreCase) && NumericReady(model))
                {
                    foreach (var pair in model.CombatNumeric.Weights)
                    {
                        expected += pair.Value;
                    }
                }

                // K 不能为 0，避免除零
                context.K[dim] = expected > 0 ? expected : 1d;
                detail.Append(dim).Append('=').Append(Math.Round(context.K[dim], 2)).Append(' ');
            }

            context.Detail = detail.ToString().Trim();
            Plugin.Logger?.LogInfo("[dim] K 推导：" + context.Detail + "（Confirmed 互斥组 " + context.ConfirmedGroups + " 组）");
            return context;
        }

        // 特性权重里若含 Production 别名，按生产维度集合逐维全额计入（文档 §6.2）
        static double Expand(Dictionary<string, double> weights, string dim, HashSet<string> production)
        {
            if (weights == null || !weights.TryGetValue(dim, out var direct))
            {
                direct = 0d;
            }

            var alias = 0d;
            // Production 不是均分：四维各自获得同样的增量
            if (weights != null && weights.TryGetValue("Production", out var total) && production.Contains(dim))
            {
                alias = total;
            }

            return direct + alias;
        }

        // 计算单个村民的六维结果
        public static DimensionResult Compute(VillagerSnapshot villager, RuleConfig config, KContext k)
        {
            var result = new DimensionResult();
            var model = config.DimensionModel;
            var production = new HashSet<string>(model.ProductionSet, StringComparer.OrdinalIgnoreCase);

            // 正向
            foreach (var attribute in villager.Attributes)
            {
                if (model.AttributeMap.TryGetValue(attribute, out var map))
                {
                    AddWeights(result.RawPos, map, production);
                }

                if (model.GlobalBoosts.TryGetValue(attribute, out var boost))
                {
                    AddWeights(result.RawPos, boost, production);
                }
            }

            // 负向：按绝对值累计到 PenaltyRaw
            foreach (var attribute in villager.Attributes)
            {
                if (model.NegativeMap.TryGetValue(attribute, out var negative))
                {
                    AddNegative(result.PenaltyRaw, negative, production);
                }

                if (model.GlobalPenalties.TryGetValue(attribute, out var penalty))
                {
                    AddNegative(result.PenaltyRaw, penalty, production);
                }
            }

            // Combat 数值通道：默认关闭；任一 Ref<=0 也视为关闭
            var numeric = model.CombatNumeric;
            result.NumericActive = NumericReady(model);

            if (result.NumericActive)
            {
                result.AtkRaw = villager.Atk;
                result.DefRaw = villager.Def;
                result.MagRaw = villager.Mag;
                result.AtkNorm = Clamp01(villager.Atk / numeric.Refs["Atk"]);
                result.DefNorm = Clamp01(villager.Def / numeric.Refs["Def"]);
                result.MagNorm = Clamp01(villager.Mag / numeric.Refs["Mag"]);
                result.NumPart = result.AtkNorm * numeric.Weights["Atk"]
                    + result.DefNorm * numeric.Weights["Def"]
                    + result.MagNorm * numeric.Weights["Mag"];

                // 数值部分只加在 Combat 维度
                result.RawPos[4] += result.NumPart;
            }

            // 归一化与扣分
            for (var i = 0; i < DimensionResult.Dims.Length; i++)
            {
                var dim = DimensionResult.Dims[i];
                var kValue = k.K.TryGetValue(dim, out var found) ? found : 1d;

                // 正向先钳到 0-100
                var positiveScore = Math.Max(0d, Math.Min(100d, result.RawPos[i] / kValue * 100d));

                // 扣分同样按 K 归一
                result.Penalty[i] = Math.Max(0d, result.PenaltyRaw[i] / kValue * 100d);

                // 最终维度分再钳到 0-100
                result.DimScore[i] = Math.Max(0d, Math.Min(100d, positiveScore - result.Penalty[i]));
            }

            return result;
        }

        // 维度向量与岗位权重的亲和度（0-100），按 (村民, 规则) 缓存
        public static double Affinity(VillagerSnapshot villager, DimensionResult result, string ruleId, RuleConfig config)
        {
            var key = villager.Name + "|" + ruleId;
            if (AffinityCache.TryGetValue(key, out var cached))
            {
                return Dot(result.DimScore, cached);
            }

            var model = config.DimensionModel;
            if (!model.JobWeights.TryGetValue(ruleId, out var weights)
                || !IsValidJobWeights(weights))
            {
                model.JobWeights.TryGetValue("fallback", out weights);
            }

            var vector = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var totalWeight = 0d;
            if (weights != null)
            {
                foreach (var pair in weights)
                {
                    if (pair.Value <= 0)
                    {
                        continue;
                    }

                    if (string.Equals(pair.Key, "Production", StringComparison.OrdinalIgnoreCase)
                        && model.ProductionSet.Count > 0)
                    {
                        // Production 别名均分到各生产维度
                        var share = pair.Value / model.ProductionSet.Count;
                        foreach (var productionDim in model.ProductionSet)
                        {
                            var expanded = NormalizeDimension(productionDim, model);
                            if (expanded == null)
                            {
                                continue;
                            }

                            vector[expanded] = vector.TryGetValue(expanded, out var existing) ? existing + share : share;
                            totalWeight += share;
                        }

                        continue;
                    }

                    var dim = NormalizeDimension(pair.Key, model);
                    if (dim == null)
                    {
                        continue;
                    }

                    vector[dim] = vector.TryGetValue(dim, out var current) ? current + pair.Value : pair.Value;
                    totalWeight += pair.Value;
                }
            }

            if (totalWeight <= 0)
            {
                return 0d;
            }

            var score = Dot(result.DimScore, vector) / totalWeight;
            AffinityCache[key] = vector;
            return score;
        }

        // 岗位权重合法性：维度名合法、权重和为正
        static bool IsValidJobWeights(Dictionary<string, double> weights)
        {
            if (weights == null || weights.Count == 0)
            {
                return false;
            }

            var sum = 0d;
            foreach (var pair in weights)
            {
                if (pair.Key != "Production" && !DimensionResult.Dims.Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                {
                    return false;
                }

                sum += Math.Abs(pair.Value);
            }

            return sum > 0;
        }

        // 把维度名归一到固定大小写
        static string NormalizeDimension(string dim, DimensionModelConfig model)
        {
            if (string.Equals(dim, "Production", StringComparison.OrdinalIgnoreCase))
            {
                return "Production";
            }

            return DimensionResult.Dims.FirstOrDefault(d => string.Equals(d, dim, StringComparison.OrdinalIgnoreCase));
        }

        // 维度分与权重向量的点积
        static double Dot(double[] scores, Dictionary<string, double> weights)
        {
            var sum = 0d;
            foreach (var pair in weights)
            {
                var index = Array.FindIndex(DimensionResult.Dims,
                    d => string.Equals(d, pair.Key, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                {
                    sum += scores[index] * pair.Value;
                }
            }

            return sum;
        }

        // 累加正向权重（支持 Production 别名均分）
        static void AddWeights(double[] target, Dictionary<string, double> weights, HashSet<string> production)
        {
            foreach (var pair in weights)
            {
                if (pair.Value <= 0)
                {
                    continue;
                }

                var index = Array.FindIndex(DimensionResult.Dims,
                    d => string.Equals(d, pair.Key, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                {
                    target[index] += pair.Value;
                    continue;
                }

                // Production 别名：四个生产维各自加全额，不做均分
                if (string.Equals(pair.Key, "Production", StringComparison.OrdinalIgnoreCase) && production.Count > 0)
                {
                    foreach (var dim in production)
                    {
                        var productionIndex = Array.FindIndex(DimensionResult.Dims,
                            d => string.Equals(d, dim, StringComparison.OrdinalIgnoreCase));
                        if (productionIndex >= 0)
                        {
                            target[productionIndex] += pair.Value;
                        }
                    }
                }
            }
        }

        // 累加负向权重（取绝对值）
        static void AddNegative(double[] target, Dictionary<string, double> weights, HashSet<string> production)
        {
            foreach (var pair in weights)
            {
                var value = Math.Abs(pair.Value);
                if (value <= 0)
                {
                    continue;
                }

                var index = Array.FindIndex(DimensionResult.Dims,
                    d => string.Equals(d, pair.Key, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                {
                    target[index] += value;
                    continue;
                }

                // Production 别名：四个生产维各自扣全额，不做均分
                if (string.Equals(pair.Key, "Production", StringComparison.OrdinalIgnoreCase) && production.Count > 0)
                {
                    foreach (var dim in production)
                    {
                        var productionIndex = Array.FindIndex(DimensionResult.Dims,
                            d => string.Equals(d, dim, StringComparison.OrdinalIgnoreCase));
                        if (productionIndex >= 0)
                        {
                            target[productionIndex] += value;
                        }
                    }
                }
            }
        }

        // 数值通道是否可参与计算：启用且三路基准均大于 0
        static bool NumericReady(DimensionModelConfig model)
        {
            var numeric = model?.CombatNumeric;
            return numeric != null && numeric.Enabled
                && numeric.Refs != null
                && numeric.Refs.TryGetValue("Atk", out var atkRef) && atkRef > 0
                && numeric.Refs.TryGetValue("Def", out var defRef) && defRef > 0
                && numeric.Refs.TryGetValue("Mag", out var magRef) && magRef > 0;
        }

        // 归一值钳制到 0-1
        static double Clamp01(double value)
        {
            return Math.Max(0d, Math.Min(1d, value));
        }

        // F6 输出：六维表、Combat 数值分布、K 明细
        public static void Dump(RuleConfig config, List<VillagerSnapshot> villagers, KContext k)
        {
            Plugin.Logger?.LogInfo("[dim] ===== 六维诊断开始 =====");
            Plugin.Logger?.LogInfo("[dim] K 明细：" + k.Detail + "（Confirmed 组 " + k.ConfirmedGroups + "）");

            // 数值通道是否真正参与计算（任一 Ref<=0 即视为未标定）
            var numericActive = NumericReady(config.DimensionModel);
            DumpKComparison(k, numericActive);

            var combatK = k.K.TryGetValue("Combat", out var combatFound) ? combatFound : 4d;
            if (numericActive)
            {
                var numeric = config.DimensionModel.CombatNumeric;
                Plugin.Logger?.LogInfo("[dim] Combat 数值通道已标定：AtkRef=" + numeric.Refs["Atk"]
                    + " DefRef=" + numeric.Refs["Def"] + " MagRef=" + numeric.Refs["Mag"]
                    + "，K_Combat=" + combatK.ToString("0.00") + "，Atk/Def/Mag 等权");
            }
            else
            {
                Plugin.Logger?.LogInfo("[dim] Combat 数值通道未标定（Enabled=false 或 Ref≤0），NumPart=0，K_Combat=" + combatK.ToString("0.00"));
            }

            // 未被任何映射消费的特性键，提示需要补哪几条
            DumpUnmappedAttributes(config, villagers);

            foreach (var group in config.DimensionModel.MutualExclusionGroups)
            {
                if (group?.Members == null)
                {
                    continue;
                }

                Plugin.Logger?.LogInfo("[dim] 互斥组[" + group.Status + "]：" + string.Join(" / ", group.Members));
            }

            // 每位村民一行
            foreach (var villager in villagers.OrderBy(v => v.Name, StringComparer.Ordinal))
            {
                var d = villager.Dimensions;
                if (d == null)
                {
                    continue;
                }

                var raw = string.Join(" ", DimensionResult.Dims.Select((dim, i) =>
                    dim + "=" + Math.Round(d.RawPos[i], 2)));
                var penalty = string.Join(" ", DimensionResult.Dims.Select((dim, i) =>
                    dim + "=" + Math.Round(d.Penalty[i], 2)));
                var score = string.Join(" ", DimensionResult.Dims.Select((dim, i) =>
                    dim + "=" + Math.Round(d.DimScore[i], 1)));

                Plugin.Logger?.LogInfo("[dim] " + villager.Name + " | RawPos " + raw
                    + " | Penalty " + penalty + " | DimScore " + score);

                if (d.NumericActive)
                {
                    Plugin.Logger?.LogInfo("[dim] " + villager.Name + " | Atk " + d.AtkRaw + "→" + Math.Round(d.AtkNorm, 3)
                        + " Def " + d.DefRaw + "→" + Math.Round(d.DefNorm, 3)
                        + " Mag " + d.MagRaw + "→" + Math.Round(d.MagNorm, 3)
                        + " NumPart=" + Math.Round(d.NumPart, 3));
                }
            }

            // Combat 数值分布（全部人类村民）：P50 / P95 / max，最近秩法
            DumpNumericDistribution(villagers, "Atk", v => v.Atk);
            DumpNumericDistribution(villagers, "Def", v => v.Def);
            DumpNumericDistribution(villagers, "Mag", v => v.Mag);

            Plugin.Logger?.LogInfo("[dim] ===== 六维诊断结束 =====");
        }

        // 文档 v2 §5 的未标定期望 K，用于 F6 直接对照
        static readonly Dictionary<string, double> DocumentedK = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            { "Farming", 1.65 },
            { "Husbandry", 1.65 },
            { "Gathering", 1.25 },
            { "Crafting", 1.05 },
            // Combat 已标定时为 5.00；未标定时按 4.00 比较（见 DumpKComparison）
            { "Combat", 5.00 },
            { "Logistics", 1.20 }
        };

        // 输出实际 K 与文档期望值的逐维对照（Combat 期望值随数值通道是否标定变化）
        static void DumpKComparison(KContext k, bool numericActive)
        {
            var lines = new List<string>();
            foreach (var dim in DimensionResult.Dims)
            {
                // 实际值缺失时按 1 处理，与计算口径保持一致
                var actual = k.K.TryGetValue(dim, out var found) ? found : 1d;
                // 文档 v2：Combat 未标定 4.00，标定后 5.00
                var expected = string.Equals(dim, "Combat", StringComparison.OrdinalIgnoreCase)
                    ? (numericActive ? 5.00 : 4.00)
                    : DocumentedK[dim];
                var diff = actual - expected;
                // 0.01 以内视为一致
                var mark = Math.Abs(diff) <= 0.01 ? "一致" : "偏差 " + (diff > 0 ? "+" : "") + Math.Round(diff, 2);
                lines.Add(dim + " 文档 " + expected.ToString("0.00") + " / 实际 " + actual.ToString("0.00") + "（" + mark + "）");
            }

            Plugin.Logger?.LogInfo("[dim] K 对照文档 v2：" + string.Join(" | ", lines));
        }

        // 输出没有被任何维度映射消费的特性键，便于补齐
        static void DumpUnmappedAttributes(RuleConfig config, List<VillagerSnapshot> villagers)
        {
            var model = config.DimensionModel;
            var mapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // 四张映射表里的键都算已消费
            if (model.AttributeMap != null) { foreach (var key in model.AttributeMap.Keys) { mapped.Add(key); } }
            if (model.GlobalBoosts != null) { foreach (var key in model.GlobalBoosts.Keys) { mapped.Add(key); } }
            if (model.NegativeMap != null) { foreach (var key in model.NegativeMap.Keys) { mapped.Add(key); } }
            if (model.GlobalPenalties != null) { foreach (var key in model.GlobalPenalties.Keys) { mapped.Add(key); } }

            // 收集村民身上出现但未进映射的特性
            var unmapped = villagers
                .SelectMany(v => v.Attributes)
                .Where(a => !string.IsNullOrEmpty(a) && !mapped.Contains(a))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(a => a, StringComparer.Ordinal)
                .ToList();

            if (unmapped.Count == 0)
            {
                Plugin.Logger?.LogInfo("[dim] 未映射特性：无（村民特性均已进入维度模型）");
                return;
            }

            Plugin.Logger?.LogWarning("[dim] 未映射特性 " + unmapped.Count + " 条：" + string.Join("、", unmapped));
        }

        // 输出单项数值的 P50/P95/max
        static void DumpNumericDistribution(List<VillagerSnapshot> villagers, string label, Func<VillagerSnapshot, int> selector)
        {
            var values = villagers.Select(selector).OrderBy(v => v).ToList();
            if (values.Count == 0)
            {
                Plugin.Logger?.LogInfo("[dim] Combat." + label + " 无数据");
                return;
            }

            // 最近秩法：索引 = ceil(p * n) - 1
            var p50 = values[Math.Max(0, (int)Math.Ceiling(0.50 * values.Count) - 1)];
            var p95 = values[Math.Max(0, (int)Math.Ceiling(0.95 * values.Count) - 1)];
            var max = values[values.Count - 1];
            Plugin.Logger?.LogInfo("[dim] Combat." + label + " P50=" + p50 + " P95=" + p95 + " max=" + max
                + "（样本 " + values.Count + "，最近秩法）");
        }
    }
}
