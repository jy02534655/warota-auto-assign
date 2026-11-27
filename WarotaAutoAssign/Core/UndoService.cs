using System;
using System.Collections.Generic;

namespace WarotaAutoAssign.Core
{
    // 可撤销的操作类型
    internal enum UndoKind
    {
        Job = 0,
        Hat = 1
    }

    // 一条写回记录
    internal sealed class UndoAction
    {
        public UndoKind Kind;
        public string VillagerName;
        public object Villager;
        public string SlotKey;
        public string SlotDisplay;

        // 写前值：岗位是 楼层:地址，帽子是帽型名
        public string Previous;

        // 写后值：用于撤销前比对当前状态
        public string Written;
    }

    // 会话内撤销栈：只记录本插件真正写成功、且回读一致的操作
    internal static class UndoService
    {
        static readonly List<UndoAction> _stack = new List<UndoAction>();

        // 可撤销步数
        public static int Count { get { return _stack.Count; } }

        // 记录一次派工
        public static void PushJob(VillagerSnapshot snap, JobSlot slot, string previousKey, string writtenKey)
        {
            if (snap == null || slot == null)
            {
                return;
            }

            _stack.Add(new UndoAction
            {
                Kind = UndoKind.Job,
                VillagerName = snap.Name,
                Villager = snap.Instance,
                SlotKey = slot.Key,
                SlotDisplay = slot.Display,
                Previous = previousKey,
                Written = writtenKey
            });
        }

        // 记录一次换帽
        public static void PushHat(VillagerSnapshot snap, string previousHatType, string writtenHatType)
        {
            if (snap == null)
            {
                return;
            }

            _stack.Add(new UndoAction
            {
                Kind = UndoKind.Hat,
                VillagerName = snap.Name,
                Villager = snap.Instance,
                Previous = previousHatType,
                Written = writtenHatType
            });
        }

        // 撤销栈顶操作；当前状态与写入值不一致时跳过，避免覆盖玩家手动修改
        public static bool TryUndo(RuleConfig config, out string message)
        {
            message = null;

            while (_stack.Count > 0)
            {
                var action = _stack[_stack.Count - 1];

                if (action.Kind == UndoKind.Job)
                {
                    var current = VillagerScanner.ReadWorkplaceKey(action.Villager);
                    if (!SameKey(current, action.Written))
                    {
                        _stack.RemoveAt(_stack.Count - 1);
                        message = action.VillagerName + " 的岗位已被手动修改，跳过以免覆盖玩家操作";
                        return false;
                    }

                    WriteResult result;
                    if (string.IsNullOrEmpty(action.Previous))
                    {
                        result = AssignService.ClearJob(action.Villager);
                    }
                    else
                    {
                        result = AssignService.RestoreJob(action.Villager, action.Previous);
                    }

                    if (result.Ok)
                    {
                        _stack.RemoveAt(_stack.Count - 1);
                        VillagerScanner.InvalidateCaches();
                        message = "已撤销：解除 " + action.VillagerName + " 在 " + action.SlotDisplay + " 的岗位";
                        return true;
                    }

                    // 恢复失败时保留记录，玩家可以重试或手动处理
                    message = "撤销失败：" + result.Message;
                    return false;
                }

                var hatState = VillagerScanner.ReadHatState(action.Villager);
                var currentType = hatState.HasHat ? hatState.TypeName : "Clear";
                if (!SameHat(currentType, action.Written))
                {
                    _stack.RemoveAt(_stack.Count - 1);
                    message = action.VillagerName + " 的帽子已被手动修改，跳过以免覆盖玩家操作";
                    return false;
                }

                var hatResult = AssignService.ApplyJobHat(action.Villager, action.Previous, config, null);
                if (hatResult.Ok)
                {
                    _stack.RemoveAt(_stack.Count - 1);
                    VillagerScanner.InvalidateCaches();
                    message = "已撤销：" + action.VillagerName + " 的帽子恢复为 " + AssignService.HatLabel(action.Previous);
                    return true;
                }

                message = "撤销失败：" + hatResult.Message;
                return false;
            }

            message = "没有可撤销的操作";
            return false;
        }

        // 逆序撤销全部：仍逐条做写前比对，状态已变的条目跳过
        public static bool TryUndoAll(RuleConfig config, out string message)
        {
            var done = 0;
            var skipped = 0;

            while (_stack.Count > 0)
            {
                var before = _stack.Count;

                if (TryUndo(config, out _))
                {
                    done++;
                    continue;
                }

                skipped++;

                // 恢复失败时 TryUndo 会保留栈顶，这里必须停下，避免死循环
                if (_stack.Count >= before)
                {
                    break;
                }
            }

            message = "全部撤销：成功 " + done + " 项" + (skipped > 0 ? "，跳过 " + skipped + " 项" : "");
            return done > 0;
        }

        // 比较岗位地址（空值与 null 等价）
        static bool SameKey(string current, string written)
        {
            return string.Equals(current ?? "", written ?? "", StringComparison.OrdinalIgnoreCase);
        }

        // 比较帽型（Clear/None 等价）
        static bool SameHat(string current, string written)
        {
            var left = AssignService.IsClearHat(current) ? "Clear" : current;
            var right = AssignService.IsClearHat(written) ? "Clear" : written;
            return string.Equals(left ?? "", right ?? "", StringComparison.OrdinalIgnoreCase);
        }
    }
}
