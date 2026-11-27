using System;

namespace WarotaAutoAssign.Core
{
    // 最终帽子的来源
    internal enum HatSource
    {
        // 不戴/不处理
        None = 0,
        // 岗位绑定
        JobBinding = 1,
        // 村民自己的帽子偏好
        VillagerPreference = 2,
        // 玩家手动锁定
        ManualLock = 3
    }

    // 仲裁结果：一个村民在某个岗位上最终戴什么帽子
    internal sealed class HatDecision
    {
        // 被仲裁的村民与岗位
        public VillagerSnapshot Villager;
        public JobSlot Slot;

        // 最终帽子键（帽型名或帽子资源名），为空表示不换
        public string HatKey;

        // 来源
        public HatSource Source;

        // 是否覆盖了岗位绑定帽
        public bool OverridesJobHat;

        // 库存是否已知 / 是否可用 / 数量
        public bool InventoryKnown;
        public bool Available;
        public int InventoryCount;

        // 展示用说明
        public string Note;

        // 来源中文名
        public string SourceLabel
        {
            get
            {
                switch (Source)
                {
                    case HatSource.JobBinding: return "岗位绑定";
                    case HatSource.VillagerPreference: return "村民偏好";
                    case HatSource.ManualLock: return "手动锁定";
                    default: return "不换帽";
                }
            }
        }
    }

    // 分配仲裁器：把岗位结论、村民偏好、手动锁定、库存约束合成为最终帽子
    // UI 只展示结果，不做裁决
    internal static class AllocationArbiter
    {
        // 优先级：手动锁定 > 村民帽子偏好 > 岗位绑定 > 不换
        public static HatDecision Decide(VillagerSnapshot villager, JobSlot slot, RuleConfig config, HatInventory inventory)
        {
            var decision = new HatDecision { Villager = villager, Slot = slot };

            var jobHat = slot == null || slot.Rule == null ? null : slot.Rule.Hat;
            var locked = config == null || villager == null ? null : config.LockedHatOf(villager.Name);
            var preferred = villager == null ? null : villager.HatPreference;

            // 按优先级取第一个非空来源
            if (!string.IsNullOrEmpty(locked))
            {
                decision.HatKey = locked;
                decision.Source = HatSource.ManualLock;
            }
            else if (!string.IsNullOrEmpty(preferred))
            {
                decision.HatKey = preferred;
                decision.Source = HatSource.VillagerPreference;
            }
            else if (!string.IsNullOrEmpty(jobHat))
            {
                decision.HatKey = jobHat;
                decision.Source = HatSource.JobBinding;
            }
            else
            {
                decision.Source = HatSource.None;
            }

            // 只有“非岗位来源”且与岗位帽不同，才算覆盖了岗位帽
            decision.OverridesJobHat = decision.Source != HatSource.JobBinding
                && decision.Source != HatSource.None
                && !string.IsNullOrEmpty(jobHat)
                && !HatEquals(decision.HatKey, jobHat);

            // 库存约束：读不到库存时按“不可用”处理
            var lookup = HatLookupKey(decision.HatKey);
            decision.InventoryKnown = inventory != null && inventory.Known;
            if (!string.IsNullOrEmpty(lookup) && inventory != null)
            {
                inventory.Counts.TryGetValue(lookup, out var count);
                decision.InventoryCount = count;
                decision.Available = decision.InventoryKnown && (count > 0 || inventory.Keys.Contains(lookup));
            }

            decision.Note = BuildNote(decision, jobHat);
            return decision;
        }

        // 判断两个帽子键是否等价（资源名与帽型名互相比较）
        public static bool HatEquals(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            {
                return string.IsNullOrEmpty(a) && string.IsNullOrEmpty(b);
            }

            var typeA = RuleConfig.HatTypeOf(a);
            var typeB = RuleConfig.HatTypeOf(b);
            var left = string.IsNullOrEmpty(typeA) ? a : typeA;
            var right = string.IsNullOrEmpty(typeB) ? b : typeB;
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }

        // 库存字典的查找键：优先帽型名
        static string HatLookupKey(string hatKey)
        {
            if (string.IsNullOrEmpty(hatKey))
            {
                return null;
            }

            var type = RuleConfig.HatTypeOf(hatKey);
            return string.IsNullOrEmpty(type) ? hatKey : type;
        }

        // 生成仲裁说明
        static string BuildNote(HatDecision decision, string jobHat)
        {
            if (string.IsNullOrEmpty(decision.HatKey))
            {
                return "没有可用帽子";
            }

            var text = decision.SourceLabel + "：" + decision.HatKey;
            if (decision.OverridesJobHat)
            {
                text += "（覆盖岗位帽 " + jobHat + "）";
            }

            if (!decision.InventoryKnown)
            {
                text += "；库存未知";
            }
            else if (!decision.Available)
            {
                text += "；库存不足";
            }

            return text;
        }
    }
}
