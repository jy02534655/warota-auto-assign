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
        // 找出村民当前所在岗位，用于跨岗调动的来源判断
        static JobSlot FindSourceSlot(JobBoard board, VillagerSnapshot villager)
        {
            if (board == null || villager == null)
            {
                return null;
            }

            foreach (var slot in board.Slots)
            {
                if (slot.Current.Contains(villager))
                {
                    return slot;
                }
            }

            return null;
        }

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

                // 跨岗推荐：推荐者已在别的岗位。
                // 只有来源岗位存在补位者时才允许批量调岗，避免调走后原岗位凭空空缺
                VillagerSnapshot crossMover = null;
                if (slot.Picked == null && slot.RecommendedOccupied)
                {
                    var mover = slot.Recommended;
                    var source = FindSourceSlot(board, mover);
                    if (source == null || !board.SlotPlaceholders.ContainsKey(source))
                    {
                        plan.Items.Add(new BatchItem { Slot = slot, State = BatchItemState.CrossSlotSkipped, Reason = "跨岗推荐无补位，批量不自动调岗" });
                        plan.CrossSlotSkippedCount++;
                        continue;
                    }

                    // 有补位者：按正常可执行项处理，执行阶段会顺带把补位者填回来源岗位
                    crossMover = mover;
                }

                var villager = slot.Picked ?? crossMover ?? slot.Target;

                // 本岗位没有任何动作（例如“当前已是最优”）：不计入计划，避免误报成跳过
                if (villager == null)
                {
                    continue;
                }

                // 满员岗位：只有推荐分严格高于在岗者最高分才允许顶替；
                // 同分或更低分保持原样，避免批量把同分/带负面的人换上来
                // 只按真实在岗人数判断：WorkerNum 含历史残留，不能作为满员依据
                if (slot.Picked == null && slot.Current.Count >= slot.Capacity)
                {
                    var currentBest = 0;
                    var hasCurrent = false;
                    foreach (var current in slot.Current)
                    {
                        var score = board.ScoreOf(current, slot);
                        if (!hasCurrent || score > currentBest)
                        {
                            currentBest = score;
                            hasCurrent = true;
                        }
                    }

                    if (!hasCurrent || board.ScoreOf(villager, slot) <= currentBest)
                    {
                        plan.Items.Add(new BatchItem { Slot = slot, State = BatchItemState.FullSkipped, Reason = "满员且无更高分推荐，批量不顶替" });
                        plan.FullSkippedCount++;
                        continue;
                    }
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

                // 不再要求“先单行验证过 API”：单条派工本身有地址+WorkerNum 回读校验，
                // 批量直接尝试写，失败的条目会带真实原因进入跳过清单
                item.State = BatchItemState.Ready;
                item.Reason = "可执行";
                plan.ReadyCount++;
            }

            return plan;
        }
    }
}
