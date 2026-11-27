using System;
using System.Collections.Generic;

namespace WarotaAutoAssign.Core
{
    // 批量预检的单条结论（岗位精简版只判断派工）
    internal enum BatchItemState
    {
        // 可执行
        Ready = 0,
        // 锁定跳过（岗位精简版不再使用，保留枚举兼容界面）
        LockConflict = 1,
        // 库存不足（岗位精简版不再使用，保留枚举兼容界面）
        InventoryShort = 2,
        // 岗位实例已不存在
        SlotChanged = 3,
        // 村民数据不可读
        VillagerInvalid = 4,
        // 写回 API 还没通过回读验证
        ApiUnverified = 5,
        // 满员：批量不自动顶替
        FullSkipped = 6,
        // 推荐来自其它岗位：批量不自动挖人
        CrossSlotSkipped = 7
    }

    // 一条批量计划
    internal sealed class BatchItem
    {
        public JobSlot Slot;
        public VillagerSnapshot Villager;
        public BatchItemState State;
        public string Reason;
    }

    // 整批预检结果
    internal sealed class BatchPlan
    {
        public List<BatchItem> Items = new List<BatchItem>();

        public int ReadyCount;
        public int LockConflictCount;
        public int InventoryShortCount;
        public int SlotChangedCount;
        public int VillagerInvalidCount;
        public int ApiUnverifiedCount;
        public int FullSkippedCount;
        public int CrossSlotSkippedCount;

        // 面板状态栏用的汇总
        public string Summary
        {
            get
            {
                var text = "可执行 " + ReadyCount + " / 岗位已变化 " + SlotChangedCount;
                if (VillagerInvalidCount > 0)
                {
                    text += " / 村民不可读 " + VillagerInvalidCount;
                }

                if (ApiUnverifiedCount > 0)
                {
                    text += " / API未验证 " + ApiUnverifiedCount;
                }

                if (FullSkippedCount > 0)
                {
                    text += " / 满员跳过 " + FullSkippedCount;
                }

                if (CrossSlotSkippedCount > 0)
                {
                    text += " / 跨岗不自动调 " + CrossSlotSkippedCount;
                }

                return text;
            }
        }
    }

    // 只读预检：不改游戏状态，只判断这一批能不能派工
    internal static class BatchPlanner
    {
        public static BatchPlan Build(JobBoard board, RuleConfig config)
        {
            var plan = new BatchPlan();
            if (board == null)
            {
                return plan;
            }

            // 重新读一次岗位实例，确认还在当前地图上
            var freshByKey = new Dictionary<string, WorkplaceSlot>(StringComparer.OrdinalIgnoreCase);
            foreach (var slot in VillagerScanner.ReadWorkplaceSlots())
            {
                if (!freshByKey.ContainsKey(slot.Key))
                {
                    freshByKey[slot.Key] = slot;
                }
            }

            foreach (var slot in board.Slots)
            {
                // 锁定岗位：批量完全跳过
                if (slot.Locked)
                {
                    continue;
                }

                // 批量不自动顶替：满员岗位只在用户手选时才处理
                if (slot.Picked == null && slot.Current.Count >= slot.Capacity)
                {
                    plan.Items.Add(new BatchItem { Slot = slot, State = BatchItemState.FullSkipped, Reason = "满员，批量不自动顶替" });
                    plan.FullSkippedCount++;
                    continue;
                }

                // 批量不自动挖人：推荐者已在其它岗位时跳过，等用户手选
                if (slot.Picked == null && slot.RecommendedOccupied)
                {
                    plan.Items.Add(new BatchItem { Slot = slot, State = BatchItemState.CrossSlotSkipped, Reason = "推荐来自其它岗位，批量不自动调岗" });
                    plan.CrossSlotSkippedCount++;
                    continue;
                }

                var villager = slot.Target;
                if (villager == null)
                {
                    continue;
                }

                var item = new BatchItem { Slot = slot, Villager = villager };
                plan.Items.Add(item);

                // 岗位实例是否还在
                if (!freshByKey.TryGetValue(slot.Key, out var fresh))
                {
                    item.State = BatchItemState.SlotChanged;
                    item.Reason = "岗位已变化";
                    plan.SlotChangedCount++;
                    continue;
                }

                // 用新读到的对象替换旧引用，避免派工用到失效实例
                slot.ObjectData = fresh.ObjectData;

                // 村民是否可派工
                if (VillagerScanner.ReadStatusOf(villager.Instance) == null)
                {
                    item.State = BatchItemState.VillagerInvalid;
                    item.Reason = "村民数据不可读";
                    plan.VillagerInvalidCount++;
                    continue;
                }

                // 批量只允许已验证的派工写回
                if (AssignService.WorkConfidence < WriteConfidence.Verified)
                {
                    item.State = BatchItemState.ApiUnverified;
                    item.Reason = "派工 API 未验证，请先单行执行一次";
                    plan.ApiUnverifiedCount++;
                    continue;
                }

                item.State = BatchItemState.Ready;
                item.Reason = "可执行";
                plan.ReadyCount++;
            }

            return plan;
        }
    }
}
