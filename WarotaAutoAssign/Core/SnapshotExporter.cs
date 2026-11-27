using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;

namespace WarotaAutoAssign.Core
{
    // 全量快照导出：村民、岗位、推荐结果、装备缺口一次性写成 Markdown
    // 用于离线复核推荐算法，不修改任何游戏状态
    internal static class SnapshotExporter
    {
        // 导出当前存档快照，返回文件路径；失败返回 null
        public static string Export(JobBoard board, RuleConfig config)
        {
            if (board == null)
            {
                return null;
            }

            try
            {
                var sb = new StringBuilder();

                // 头部：时间、版本、规模
                sb.AppendLine("# Warota 自动派工快照");
                sb.AppendLine();
                sb.AppendLine("- 导出时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("- 配置版本：" + (config == null ? "?" : config.ConfigVersion.ToString())
                    + " / 插件支持 " + RuleConfig.CurrentConfigVersion);
                sb.AppendLine("- 村民数：" + board.Villagers.Count + "，岗位数：" + board.Slots.Count);
                sb.AppendLine();

                // 规则与权重
                sb.AppendLine("## 1. 规则与权重");
                sb.AppendLine();
                sb.AppendLine("| 规则 | 帽 | 正面特性(权重) | 负面特性(权重) | 岗位权重 |");
                sb.AppendLine("|------|----|----------------|----------------|----------|");
                foreach (var rule in config?.Rules ?? new List<AssignRule>())
                {
                    var positives = rule.AttributeWeights == null
                        ? ""
                        : string.Join("、", rule.AttributeWeights.Select(p => config.AttributeLabel(p.Key) + " " + p.Value));
                    var negatives = rule.NegativeAttributes == null
                        ? ""
                        : string.Join("、", rule.NegativeAttributes.Select(k => config.AttributeLabel(k.Key)));
                    sb.AppendLine("| " + rule.Id + " | " + (rule.Hat ?? "-") + " | " + positives
                        + " | " + negatives + " | " + rule.Weight + " |");
                }
                sb.AppendLine();

                // 村民全量：特性与各规则得分
                sb.AppendLine("## 2. 村民全量（" + board.Villagers.Count + " 人）");
                sb.AppendLine();
                sb.AppendLine("| 村民 | 当前岗位 | 当前帽 | 特性 | 建议 | 各规则得分 |");
                sb.AppendLine("|------|----------|--------|------|------|------------|");

                // 预先算好每个村民对各规则的分数，空分不输出
                var rules = config?.Rules ?? new List<AssignRule>();
                foreach (var villager in board.Villagers)
                {
                    var labels = villager.Attributes == null
                        ? ""
                        : string.Join("、", villager.Attributes.Select(k => config == null ? k : config.AttributeLabel(k)));

                    var scored = new List<string>();
                    foreach (var rule in rules)
                    {
                        var score = RuleEngine.Score(villager, rule);
                        if (score > 0)
                        {
                            scored.Add(rule.Id + "=" + score);
                        }
                    }

                    sb.AppendLine("| " + villager.Name
                        + " | " + (string.IsNullOrEmpty(villager.CurrentWorkKey) ? "空闲" : villager.CurrentWorkKey)
                        + " | " + (villager.CurrentHatKey ?? "-")
                        + " | " + labels
                        + " | " + (villager.Suggested == null ? "-" : villager.Suggested.Id)
                        + " | " + (scored.Count == 0 ? "-" : string.Join("; ", scored))
                        + " |");
                }
                sb.AppendLine();

                // 岗位全量：在岗、推荐、命中类型
                sb.AppendLine("## 3. 岗位全量（" + board.Slots.Count + " 个）");
                sb.AppendLine();
                sb.AppendLine("| 岗位 | 规则 | 容量 | WorkerNum | 在岗者(分数) | 推荐 | 类型 | 分数 | 目标 |");
                sb.AppendLine("|------|------|------|-----------|--------------|------|------|------|------|");
                foreach (var slot in board.Slots)
                {
                    var current = slot.Current.Count == 0
                        ? "空缺"
                        : string.Join("、", slot.Current.Select(v =>
                            v.Name + "(" + (slot.Rule == null ? 0 : RuleEngine.Score(v, slot.Rule)) + ")"));

                    var recommended = slot.Recommended == null ? "-" : slot.Recommended.Name;
                    var kind = DescribeKind(slot);
                    var target = slot.Target == null ? "-" : slot.Target.Name;

                    sb.AppendLine("| " + slot.Display
                        + " | " + (slot.RuleId ?? (slot.Rule == null ? "未匹配" : slot.Rule.Id))
                        + " | " + slot.Capacity
                        + " | " + slot.GameWorkerNum
                        + " | " + current
                        + " | " + recommended
                        + " | " + kind
                        + " | " + slot.RecommendedScore
                        + " | " + target
                        + " |");
                }
                sb.AppendLine();

                // 装备缺口
                sb.AppendLine("## 4. 装备缺口与制作建议");
                sb.AppendLine();
                var plan = EquipmentPlanner.Compute(board, config);
                sb.AppendLine(plan.Summary);
                sb.AppendLine();
                sb.AppendLine("| 帽子 | 帽型 | 类别 | itemId | 库存 | 需求 | 缺口 | 建议 | 说明 |");
                sb.AppendLine("|------|------|------|--------|------|------|------|------|------|");
                foreach (var entry in plan.Entries)
                {
                    sb.AppendLine("| " + entry.HatLabel
                        + " | " + entry.HatType
                        + " | " + (entry.Category ?? "工作")
                        + " | " + entry.ItemId
                        + " | " + entry.Owned
                        + " | " + entry.Need
                        + " | " + entry.Missing
                        + " | " + (entry.Advice ?? "-").Replace("|", "/")
                        + " | " + (entry.Description ?? "-").Replace("|", "/")
                        + " |");
                }
                sb.AppendLine();

                // 文件落到 plugins 目录，方便直接上传
                var directory = Paths.PluginPath ?? Paths.BepInExRootPath;
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "WarotaAutoAssign-snapshot-"
                    + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".md");
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));

                Plugin.Logger?.LogInfo("[export] 快照已导出：" + path);
                return path;
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogError("[export] 导出失败: " + ex);
                return null;
            }
        }

        // 推荐结论的类型描述
        static string DescribeKind(JobSlot slot)
        {
            if (slot.Locked)
            {
                return "锁定";
            }

            if (slot.Picked != null)
            {
                return "手选";
            }

            if (slot.Recommended == null)
            {
                return "无";
            }

            if (slot.RecommendedInPlace)
            {
                return "保持";
            }

            if (slot.RecommendedOccupied)
            {
                return "次选(跨岗)";
            }

            return "推荐";
        }
    }
}
