using System;
using System.Collections.Generic;
using System.Reflection;

namespace WarotaAutoAssign.Core
{
    // 村民服装执行：只走运行时接口，逐条回读校验，失败逆序回滚，不触发存档
    internal static class WardrobeService
    {
        // 一条已执行的换装记录，用于回滚
        sealed class AppliedWardrobe
        {
            // 村民
            public VillagerSnapshot Villager;

            // 换装前的状态对象
            public object Status;

            // 换装前的 27 槽模型 id
            public int[] BeforeModels;

            // 换装前的各槽强化等级
            public int[] BeforeRanks;

            // 本次实际写过的槽
            public readonly List<int> TouchedSlots = new List<int>();
        }

        // 执行推荐计划：成功返回摘要，失败已回滚
        public static string Execute(JobBoard board, WardrobePlan plan, out int okCount, out int skipCount, out int failCount)
        {
            okCount = 0;
            skipCount = 0;
            failCount = 0;

            if (plan == null || plan.ChangeCount == 0)
            {
                return "一键穿服装：没有可执行项";
            }

            // 已执行记录，失败时逆序还原
            var applied = new List<AppliedWardrobe>();

            foreach (var entry in plan.Entries)
            {
                // 没有变化的村民直接跳过
                if (!entry.Changed)
                {
                    skipCount++;
                    continue;
                }

                // 实例无效时跳过，不中断其他村民
                if (entry.Villager == null || entry.Villager.Instance == null)
                {
                    failCount++;
                    Plugin.Logger?.LogWarning("[wardrobe] 跳过无效村民：" + (entry.Villager == null ? "null" : entry.Villager.Name));
                    continue;
                }

                var status = VillagerScanner.ReadStatusOf(entry.Villager.Instance);
                if (status == null)
                {
                    failCount++;
                    continue;
                }

                // 写前快照：模型数组与等级数组
                var record = new AppliedWardrobe
                {
                    Villager = entry.Villager,
                    Status = status,
                    BeforeModels = WardrobeScanner.ReadModelIds(status),
                    BeforeRanks = CaptureRanks(status)
                };

                var villagerOk = true;
                foreach (var change in entry.Changes)
                {
                    if (!ApplyChange(status, entry.Villager, change))
                    {
                        villagerOk = false;
                        break;
                    }

                    record.TouchedSlots.Add(change.Slot);
                    okCount++;
                }

                if (!villagerOk)
                {
                    failCount++;
                    var rollbackText = Rollback(applied, record);
                    return "一键穿服装：执行失败（" + entry.Villager.Name + "），已回滚"
                        + (string.IsNullOrEmpty(rollbackText) ? "" : "；" + rollbackText);
                }

                applied.Add(record);
            }

            // 写回完成清缓存，保证下一次扫描读到新装备
            VillagerScanner.InvalidateCaches();
            WardrobeScanner.InvalidateCache();

            return "一键穿服装：成功 " + okCount + " 项 / 跳过 " + skipCount + " 人 / 失败 " + failCount;
        }

        // 执行单槽变化：优先 ClothesEquip，失败退回 SetPartsModelId
        static bool ApplyChange(object status, VillagerSnapshot villager, WardrobeSlotChange change)
        {
            var rank = change.AfterRank;

            // 目标为空：直接写空模型（只发生在连体上衣切换时清空裤子）
            if (change.AfterItemId <= 0)
            {
                WardrobeScanner.SetPartsModel(status, change.Slot, 0, 0);
                var cleared = WardrobeScanner.ReadSlotItemId(status, change.Slot);
                Plugin.Logger?.LogInfo("[wardrobe] 清空 " + villager.Name + " " + change.SlotName + " → 回读=" + cleared);
                return cleared <= 0;
            }

            // 背包序号与等级：用于 ClothesEquip 定位来源格
            var inventoryIdx = FindInventoryIndex(change.AfterItemId, rank, out var inventoryRank);
            if (inventoryRank > 0)
            {
                rank = inventoryRank;
            }

            var param = WardrobeScanner.ReadItemParam(change.AfterItemId);

            // 首选游戏换装主流程，带背包扣除与旧衣回收
            if (param != null && inventoryIdx >= 0)
            {
                TryClothesEquip(villager.Instance, status, change.Slot, param, rank, inventoryIdx);
            }

            // 读回不一致时退回底层写槽，保证预览与实物一致
            if (WardrobeScanner.ReadSlotItemId(status, change.Slot) != change.AfterItemId)
            {
                WardrobeScanner.SetPartsModel(status, change.Slot, change.AfterItemId - 800000, rank);
            }

            var readback = WardrobeScanner.ReadSlotItemId(status, change.Slot);
            var ok = readback == change.AfterItemId;
            Plugin.Logger?.LogInfo("[wardrobe] 穿 " + villager.Name + " " + change.SlotName
                + " ← " + change.AfterName + "(" + change.AfterItemId + ")"
                + " | 背包序号=" + inventoryIdx + " | 回读=" + readback + " | Ok=" + ok);
            return ok;
        }

        // 调用 Chara.ClothesEquip(Chara, PartsSlotTypes, ItemParamData, rank, baseParamIdx, CharaStatus, sub, add)
        static bool TryClothesEquip(object chara, object status, int slot, object param, int rank, int inventoryIdx)
        {
            try
            {
                var type = GameReflect.FindType("Game.Chara");
                if (type == null)
                {
                    return false;
                }

                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                {
                    if (method.Name != "ClothesEquip")
                    {
                        continue;
                    }

                    var parameters = method.GetParameters();
                    if (parameters.Length != 8)
                    {
                        continue;
                    }

                    var slotArg = parameters[1].ParameterType.IsEnum
                        ? Enum.ToObject(parameters[1].ParameterType, slot)
                        : (object)slot;

                    var args = new object[]
                    {
                        chara,
                        slotArg,
                        param,
                        rank,
                        inventoryIdx,
                        status,
                        true,
                        true
                    };

                    method.Invoke(null, args);
                    return true;
                }
            }
            catch (Exception ex)
            {
                var inner = ex.InnerException ?? ex;
                Plugin.Logger?.LogWarning("[wardrobe] ClothesEquip 调用失败：" + inner.GetType().Name + " " + inner.Message);
            }

            return false;
        }

        // 找背包里该物品的格子序号与等级
        static int FindInventoryIndex(int itemId, int rank, out int foundRank)
        {
            foundRank = rank;

            try
            {
                var managerType = GameReflect.FindType("Game.GameManager");
                var gameData = managerType == null ? null : GameReflect.ReadStatic(managerType, "GameData", "gameData");
                var inventory = gameData == null ? null : GameReflect.Read(gameData, "itemInvntory", "ItemInvntory");
                if (inventory == null)
                {
                    return -1;
                }

                foreach (var method in inventory.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (method.Name != "GetInvntoryIdx" || method.GetParameters().Length != 3)
                    {
                        continue;
                    }

                    var result = ToInt(method.Invoke(inventory, new object[] { itemId, rank, true }), -1);

                    // 顺带读该格的实际强化等级
                    if (result >= 0)
                    {
                        var data = InvokeInt(inventory, "GetItemData", result);
                        var dataRank = data == null ? 0 : ToInt(GameReflect.Read(data, "Rank", "rank"), 0);
                        if (dataRank > 0)
                        {
                            foundRank = dataRank;
                        }
                    }

                    return result;
                }
            }
            catch
            {
                // 读不到背包序号时按 -1 传入，由回读校验兜底
            }

            return -1;
        }

        // 抓取 27 槽强化等级
        static int[] CaptureRanks(object status)
        {
            var ranks = new int[27];
            for (var i = 0; i < ranks.Length; i++)
            {
                ranks[i] = WardrobeScanner.ReadSlotRank(status, i);
            }

            return ranks;
        }

        // 逆序回滚：先滚当前失败的村民，再滚之前成功的
        static string Rollback(List<AppliedWardrobe> applied, AppliedWardrobe current)
        {
            var errors = new List<string>();

            if (current != null)
            {
                RollbackOne(current, errors);
            }

            for (var i = applied.Count - 1; i >= 0; i--)
            {
                RollbackOne(applied[i], errors);
            }

            return errors.Count == 0 ? "" : "回滚异常：" + string.Join("；", errors);
        }

        // 还原单个村民的受影响的槽
        static void RollbackOne(AppliedWardrobe record, List<string> errors)
        {
            if (record == null || record.Status == null || record.BeforeModels == null)
            {
                return;
            }

            foreach (var slot in record.TouchedSlots)
            {
                if (slot < 0 || slot >= record.BeforeModels.Length)
                {
                    continue;
                }

                var model = record.BeforeModels[slot];
                var rank = record.BeforeRanks != null && slot < record.BeforeRanks.Length ? record.BeforeRanks[slot] : 0;
                if (!WardrobeScanner.SetPartsModel(record.Status, slot, model, rank))
                {
                    errors.Add(record.Villager.Name + " 槽" + slot);
                }
            }

            Plugin.Logger?.LogInfo("[wardrobe] 已回滚 " + record.Villager.Name + "，槽 " + string.Join(",", record.TouchedSlots));
        }

        // 调用带一个 int 参数的实例方法
        static object InvokeInt(object target, string name, int argument)
        {
            try
            {
                foreach (var method in target.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (method.Name == name && method.GetParameters().Length == 1)
                    {
                        return method.Invoke(target, new object[] { argument });
                    }
                }
            }
            catch
            {
                // 读不到等级不影响主流程
            }

            return null;
        }

        // 兼容转换 int
        static int ToInt(object value, int fallback)
        {
            if (value == null)
            {
                return fallback;
            }

            try
            {
                return Convert.ToInt32(value);
            }
            catch
            {
                return fallback;
            }
        }
    }
}
