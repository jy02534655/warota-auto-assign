using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace WarotaAutoAssign.Core
{
    // 单次移动的结果（包含回读校验数据）
    internal sealed class TransferOutcome
    {
        // 是否成功（来源扣减与目标增加双向一致才算成功）
        public bool Success;

        // 请求数量
        public int Requested;

        // 实际移动数量
        public int Moved;

        // 结果说明
        public string Message;

        // 回读数据："来源 a→b，目标 c→d"
        public string Verification;
    }

    // 物品移动服务：本插件唯一会写游戏物品数据的模块
    // 策略：先写入目标并回读确认，再从来源扣减；任一步失败都不会丢件
    internal static class ContainerTransferService
    {
        // 把物品从来源移到目标，count 为请求数量（超出可用量时按可用量处理）
        public static TransferOutcome Move(ContainerRef source, ContainerRef target, int id, int rank, int requested)
        {
            var outcome = new TransferOutcome { Requested = requested };

            if (source == null || target == null)
            {
                outcome.Message = "来源或目标为空";
                return outcome;
            }

            if (source.Key == target.Key)
            {
                outcome.Message = "来源与目标是同一个容器";
                return outcome;
            }

            if (requested <= 0)
            {
                outcome.Message = "数量必须大于 0";
                return outcome;
            }

            if (!source.Readable)
            {
                outcome.Message = "来源不可读：" + source.ReadError;
                return outcome;
            }

            if (!target.Readable)
            {
                outcome.Message = "目标不可读：" + target.ReadError;
                return outcome;
            }

            // 移动前快照
            var sourceBefore = ContainerInventory.Read(source);
            var targetBefore = ContainerInventory.Read(target);

            var available = sourceBefore.CountOf(id, rank);
            if (available <= 0)
            {
                outcome.Message = "来源没有该物品：" + ContainerScanner.ResolveItemName(id);
                return outcome;
            }

            // 请求量不超过可用量
            var count = Math.Min(requested, available);

            // 目标容量只读预检
            var block = CheckTargetCapacity(targetBefore, id, rank);
            if (block != null)
            {
                outcome.Message = block;
                return outcome;
            }

            // 第一步：写入目标
            var addError = AddTo(target, id, rank, count, out var added);
            if (added <= 0)
            {
                outcome.Message = "目标拒绝接收（" + (addError ?? "回读数量没有增加") + "），来源未改动";
                return outcome;
            }

            // 第二步：从来源扣减实际被接收的数量
            var removeError = RemoveFrom(source, id, rank, added, out _);

            // 第三步：双向回读
            var sourceAfter = ContainerInventory.Read(source);
            var targetAfter = ContainerInventory.Read(target);

            var sourceNow = sourceBefore.CountOf(id, rank);
            var sourceLater = sourceAfter.CountOf(id, rank);
            var targetNow = targetBefore.CountOf(id, rank);
            var targetLater = targetAfter.CountOf(id, rank);

            var sourceDelta = sourceNow - sourceLater;
            var targetDelta = targetLater - targetNow;

            outcome.Moved = targetDelta;
            outcome.Verification = "来源 " + sourceNow + "→" + sourceLater
                + "，目标 " + targetNow + "→" + targetLater
                + "（扣减 " + sourceDelta + "，增加 " + targetDelta + "）";

            // 双向变化必须一致，不能把“调用没报错”当成功
            var verified = targetDelta > 0 && sourceDelta == targetDelta;
            outcome.Success = verified;

            if (verified)
            {
                outcome.Message = "移动 " + targetDelta + " 件成功";
            }
            else if (targetDelta > sourceDelta)
            {
                outcome.Message = "目标已增加 " + targetDelta + "，来源只扣减 " + sourceDelta
                    + "，多出 " + (targetDelta - sourceDelta) + " 件，请手动核对";
            }
            else
            {
                outcome.Message = "来源扣减 " + sourceDelta + "，目标只增加 " + targetDelta
                    + "，差异 " + (sourceDelta - targetDelta) + " 件，请手动核对";
            }

            if (!string.IsNullOrEmpty(removeError))
            {
                outcome.Message += "；" + removeError;
            }

            Plugin.Logger?.LogInfo("[transfer] " + outcome.Verification + " | " + outcome.Message);
            return outcome;
        }

        // 目标容量只读预检：返回 null 表示可以接收
        public static string CheckTargetCapacity(ContainerSnapshot target, int id, int rank)
        {
            if (target == null)
            {
                return "目标容器读取失败";
            }

            if (!string.IsNullOrEmpty(target.Error))
            {
                return "目标不可读：" + target.Error;
            }

            // 已有同类堆叠时可以并入，不受槽位限制
            if (target.CountOf(id, rank) > 0)
            {
                return null;
            }

            if (target.Ref != null && target.Ref.IsInventory)
            {
                // 背包 max 读不到时不硬拦，交给 AddItem 自己判断
                if (target.SlotCount > 0 && target.UsedSlots >= target.SlotCount)
                {
                    return "背包已满（" + target.UsedSlots + "/" + target.SlotCount + "）";
                }

                return null;
            }

            if (target.SlotCount > 0 && target.UsedSlots >= target.SlotCount)
            {
                return "目标容器已满（" + target.UsedSlots + "/" + target.SlotCount + "）";
            }

            return null;
        }

        // 批量容量预检：distinctItems 为需要放入的不同物品键数量
        public static string CheckBatchCapacity(ContainerSnapshot target, IEnumerable<string> distinctItems, Func<string, bool> alreadyPresent)
        {
            if (target == null)
            {
                return "目标容器读取失败";
            }

            if (!string.IsNullOrEmpty(target.Error))
            {
                return "目标不可读：" + target.Error;
            }

            // 只统计需要占用新槽位的物品
            var needed = distinctItems.Count(key => !alreadyPresent(key));
            if (needed == 0)
            {
                return null;
            }

            if (target.SlotCount > 0 && target.EmptySlots < needed)
            {
                return (target.Ref != null && target.Ref.IsInventory ? "背包" : "目标容器")
                    + "空槽不足：需要 " + needed + " 个，剩余 " + target.EmptySlots + " 个";
            }

            return null;
        }

        // 把物品写入目标，added 返回回读确认的增加量
        static string AddTo(ContainerRef target, int id, int rank, int count, out int added)
        {
            added = 0;

            var before = ContainerInventory.Read(target);
            var beforeCount = before.CountOf(id, rank);

            string error;
            if (target.IsInventory)
            {
                error = AddToInventory(target.InventoryObj, id, rank, count);
            }
            else
            {
                error = AddToBox(target, id, rank, count);
            }

            // 以回读结果为准
            var after = ContainerInventory.Read(target);
            added = after.CountOf(id, rank) - beforeCount;

            if (added <= 0)
            {
                return error ?? "回读数量没有增加";
            }

            return error;
        }

        // 从来源扣减，removed 返回回读确认的扣减量
        static string RemoveFrom(ContainerRef source, int id, int rank, int count, out int removed)
        {
            removed = 0;

            var before = ContainerInventory.Read(source);
            var beforeCount = before.CountOf(id, rank);

            string error;
            if (source.IsInventory)
            {
                error = RemoveFromInventory(source.InventoryObj, id, rank, count);
            }
            else
            {
                error = RemoveFromBox(source, id, rank, count);
            }

            // 以回读结果为准
            var after = ContainerInventory.Read(source);
            removed = beforeCount - after.CountOf(id, rank);

            if (removed <= 0)
            {
                return error ?? "回读数量没有减少";
            }

            return error;
        }

        // 调用背包 AddItem 接口
        static string AddToInventory(object inventory, int id, int rank, int count)
        {
            if (inventory == null)
            {
                return "背包对象为空";
            }

            // 参数组合按“参数个数 + 类型可转换”依次尝试，覆盖不同版本签名
            var variants = new[]
            {
                new object[] { id, rank, count, true, false, false, false },
                new object[] { id, rank, count, true, false, false },
                new object[] { id, rank, count, true, false },
                new object[] { id, rank, count, true },
                new object[] { id, rank, count }
            };

            return GameReflect.TryInvoke(inventory, "背包增加", new[] { "AddItem", "Add", "AddItemData" }, variants, out _, out var error)
                ? null
                : error;
        }

        // 调用背包 ConsumeItem 接口
        static string RemoveFromInventory(object inventory, int id, int rank, int count)
        {
            if (inventory == null)
            {
                return "背包对象为空";
            }

            var variants = new[]
            {
                new object[] { id, rank, count, false },
                new object[] { id, rank, count, true },
                new object[] { id, rank, count }
            };

            return GameReflect.TryInvoke(inventory, "背包扣除", new[] { "ConsumeItem", "RemoveItem", "Remove" }, variants, out _, out var error)
                ? null
                : error;
        }

        // 写入箱子：优先并入同类堆叠，其次找空槽
        static string AddToBox(ContainerRef target, int id, int rank, int count)
        {
            var array = target.ItemsArray;
            if (array == null)
            {
                return "箱子物品数组为空";
            }

            var snapshot = ContainerInventory.Read(target);

            // 已有同类堆叠：直接加数量
            var same = snapshot.Stacks.FirstOrDefault(s => s.Id == id && s.Rank == rank);
            if (same != null)
            {
                return WriteBoxSlot(array, same.Slot, id, rank, same.Num + count, out var mergeError)
                    ? null
                    : mergeError;
            }

            // 找空槽：未被有效堆叠占用的槽
            var used = new HashSet<int>(snapshot.Stacks.Select(s => s.Slot));
            var slotCount = snapshot.SlotCount;

            for (var i = 0; i < slotCount; i++)
            {
                if (used.Contains(i))
                {
                    continue;
                }

                return WriteBoxSlot(array, i, id, rank, count, out var slotError) ? null : slotError;
            }

            return "目标容器没有空槽";
        }

        // 从箱子扣减，可能跨多个堆叠
        static string RemoveFromBox(ContainerRef source, int id, int rank, int count)
        {
            var array = source.ItemsArray;
            if (array == null)
            {
                return "箱子物品数组为空";
            }

            var snapshot = ContainerInventory.Read(source);
            var remaining = count;

            foreach (var stack in snapshot.Stacks.Where(s => s.Id == id && s.Rank == rank).ToList())
            {
                if (remaining <= 0)
                {
                    break;
                }

                var take = Math.Min(stack.Num, remaining);
                var newNum = stack.Num - take;

                // 扣完后把槽位清空，避免残留物品 id
                var ok = WriteBoxSlot(
                    array,
                    stack.Slot,
                    newNum > 0 ? id : 0,
                    newNum > 0 ? rank : 0,
                    newNum,
                    out var error);

                if (!ok)
                {
                    return error;
                }

                remaining -= take;
            }

            return remaining > 0 ? "来源堆叠不足，尚差 " + remaining : null;
        }

        // 写入一个箱子槽位：改元素字段后显式写回数组
        static bool WriteBoxSlot(object array, int slot, int id, int rank, int num, out string error)
        {
            error = null;

            var element = GameReflect.ReadIndexed(array, slot);
            if (element == null)
            {
                error = "槽 " + slot + " 元素不可读";
                return false;
            }

            // 结构体代理需要三字段一起写
            var wrote = GameReflect.Write(element, id, "Id", "id")
                && GameReflect.Write(element, rank, "Rank", "rank")
                && GameReflect.Write(element, num, "Num", "num");

            if (!wrote)
            {
                error = "槽 " + slot + " 字段不可写";
                return false;
            }

            // 结构体数组必须显式写回；失败时交给上层回读判定
            if (!SetArrayElement(array, slot, element, out var writeError))
            {
                Plugin.Logger?.LogWarning("[transfer] 槽 " + slot + " 写回失败：" + writeError + "，交由回读校验");
            }

            return true;
        }

        // 把元素写回数组：兼容托管数组与 il2cpp 结构体数组
        static bool SetArrayElement(object array, int slot, object element, out string error)
        {
            error = null;

            // 托管数组直接 SetValue
            if (array is Array managed)
            {
                try
                {
                    managed.SetValue(element, slot);
                    return true;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    return false;
                }
            }

            // il2cpp 数组实现 IList<T>，通过索引器写回
            try
            {
                var elementType = GetElementType(array);
                if (elementType != null)
                {
                    var listType = typeof(IList<>).MakeGenericType(elementType);
                    if (listType.IsAssignableFrom(array.GetType()))
                    {
                        var indexer = listType.GetProperty("Item");
                        if (indexer != null)
                        {
                            indexer.SetValue(array, element, new object[] { slot });
                            return true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }

            // 最后尝试常见的写回方法
            var called = GameReflect.TryCall(
                array,
                "写回槽位",
                new[] { "SetValue", "Set" },
                new[] { new object[] { slot, element }, new object[] { element, slot } },
                out var callError);

            if (!called)
            {
                error = callError;
            }

            return called;
        }

        // 从泛型基类上取元素类型
        static Type GetElementType(object array)
        {
            for (var type = array.GetType(); type != null; type = type.BaseType)
            {
                if (type.IsGenericType)
                {
                    var args = type.GetGenericArguments();
                    if (args.Length == 1)
                    {
                        return args[0];
                    }
                }
            }

            return null;
        }
    }
}
