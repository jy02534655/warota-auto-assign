using System;
using System.Reflection;
using UnityEngine;

namespace WarotaAutoAssign.Core
{
    // 岗位解雇：只作用于运行时对象，不读写 Data0.dat，不触发游戏保存
    internal static class DismissService
    {
        // 尝试清掉目标岗位的隐藏占用，返回是否已把 WorkerNum 清到 0
        public static bool TryDismiss(JobSlot slot, out string message)
        {
            message = "未执行";
            if (slot == null || slot.ObjectData == null)
            {
                message = "岗位对象为空";
                return false;
            }

            var data = GameReflect.Read(slot.ObjectData, "Data", "data");
            if (data == null)
            {
                message = "读不到 ObjectData.Data";
                return false;
            }

            var workerBefore = ToInt(GameReflect.Read(data, "WorkerNum", "workerNum"), -1);
            var flagBefore = GameReflect.Read(data, "Flag", "flag")?.ToString() ?? "读不到";
            Plugin.Logger?.LogInfo("[dismiss] 开始解雇：" + slot.Display
                + " | 数据来源=运行时 CurrentField.ObjectDataList（非 Data0.dat，不触发游戏保存）"
                + " | WorkerNum=" + workerBefore + " | Flag=" + flagBefore);

            if (workerBefore <= 0)
            {
                message = "WorkerNum=" + workerBefore + "，没有可解雇的工人";
                Plugin.Logger?.LogInfo("[dismiss] " + slot.Display + " 无需解雇：" + message);
                return false;
            }

            // 先查 Field.villagerDispatchList 里是否有持有该地址的角色
            var dispatcher = FindDispatcher(slot);
            if (dispatcher != null)
            {
                var name = VillagerScanner.ReadName(dispatcher) ?? "?";
                var field = GameReflect.ReadStatic(GameReflect.FindType("Game.SceneManager"), "CurrentField", "currentField");
                Plugin.Logger?.LogInfo("[dismiss] 在 villagerDispatchList 找到占用者：" + name
                    + "，调用 ClearWorkPlace + RemoveVillagerDispatch");
                GameReflect.TryInvoke(field, "[dismiss]", new[] { "ClearWorkPlace", "clearWorkPlace" },
                    new[] { new[] { dispatcher } }, out _, out _);
                GameReflect.TryInvoke(field, "[dismiss]", new[] { "RemoveVillagerDispatch", "removeVillagerDispatch" },
                    new[] { new[] { dispatcher } }, out _, out _);
            }

            // 优先尝试游戏原生的地址清理接口
            var nativeTried = TryClearVillagerAddress(slot, data, workerBefore);
            var workerAfter = ToInt(GameReflect.Read(data, "WorkerNum", "workerNum"), -1);
            if (workerAfter == 0)
            {
                message = "原生接口解雇成功（WorkerNum " + workerBefore + "→0）";
                LogResult(slot, workerBefore, workerAfter, flagBefore, data);
                return true;
            }

            // 原生接口没生效才退到内存字段清零，并回读确认
            var wrote = GameReflect.Write(data, 0, "WorkerNum", "workerNum");
            workerAfter = ToInt(GameReflect.Read(data, "WorkerNum", "workerNum"), -1);
            LogResult(slot, workerBefore, workerAfter, flagBefore, data);

            if (!wrote)
            {
                message = "写入 WorkerNum 失败" + (nativeTried ? "（原生接口也未生效）" : "");
                Plugin.Logger?.LogWarning("[dismiss] " + slot.Display + " 解雇失败：" + message);
                return false;
            }

            if (workerAfter != 0)
            {
                message = "写入后回读 WorkerNum=" + workerAfter + "，解雇未生效";
                Plugin.Logger?.LogWarning("[dismiss] " + slot.Display + " 解雇失败：" + message);
                return false;
            }

            message = "已将 WorkerNum " + workerBefore + "→0（内存字段，未写存档）";
            return true;
        }

        // 在 Field.villagerDispatchList 中按岗位地址找占用者；找不到返回 null
        static object FindDispatcher(JobSlot slot)
        {
            try
            {
                var field = GameReflect.ReadStatic(GameReflect.FindType("Game.SceneManager"), "CurrentField", "currentField");
                var list = field == null ? null : GameReflect.Read(field, "villagerDispatchList", "VillagerDispatchList");
                if (list == null)
                {
                    Plugin.Logger?.LogWarning("[dismiss] 读不到 Field.villagerDispatchList");
                    return null;
                }

                var count = 0;
                foreach (var chara in GameReflect.Enumerate(list))
                {
                    count++;
                    var key = VillagerScanner.ReadWorkplaceKey(chara);
                    var name = VillagerScanner.ReadName(chara) ?? "?";
                    Plugin.Logger?.LogInfo("[dismiss] 派遣表 " + count + "：" + name + " | 地址=" + (key ?? "无"));
                    if (string.Equals(key, slot.Key, StringComparison.OrdinalIgnoreCase))
                    {
                        return chara;
                    }
                }

                Plugin.Logger?.LogInfo("[dismiss] 派遣表共 " + count + " 人，没有命中 " + slot.Key);
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[dismiss] 读取派遣表失败：" + ex.Message);
            }

            return null;
        }

        // Field.ClearVillagerAddress(centerPos, baseIdx, layer, objectId, flag, villagerNum, workerNum)
        static bool TryClearVillagerAddress(JobSlot slot, object data, int workerNum)
        {
            try
            {
                var field = GameReflect.ReadStatic(GameReflect.FindType("Game.SceneManager"), "CurrentField", "currentField");
                if (field == null)
                {
                    Plugin.Logger?.LogWarning("[dismiss] 读不到 CurrentField，跳过原生接口");
                    return false;
                }

                var method = field.GetType().GetMethod("ClearVillagerAddress",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (method == null)
                {
                    Plugin.Logger?.LogWarning("[dismiss] 未找到 Field.ClearVillagerAddress");
                    return false;
                }

                var pos = GameReflect.Read(data, "Pos", "pos");
                var layer = GameReflect.Read(data, "ObjectLayer", "objectLayer");
                var objectId = GameReflect.Read(data, "ObjectId", "objectId");
                var flag = GameReflect.Read(data, "Flag", "flag");
                if (pos == null || layer == null || objectId == null || flag == null)
                {
                    Plugin.Logger?.LogWarning("[dismiss] ClearVillagerAddress 参数不完整，跳过");
                    return false;
                }

                var center = new Vector3(
                    ToInt(GameReflect.Read(pos, "x", "X", "m_X"), 0),
                    ToInt(GameReflect.Read(pos, "y", "Y", "m_Y"), 0),
                    ToInt(GameReflect.Read(pos, "z", "Z", "m_Z"), 0));

                var args = new object[]
                {
                    center,
                    slot.BaseIdx,
                    layer,
                    objectId,
                    flag,
                    slot.Current == null ? 0 : slot.Current.Count,
                    workerNum
                };

                Plugin.Logger?.LogInfo("[dismiss] 调用 Field.ClearVillagerAddress："
                    + slot.Display + " | center=" + center + " | base=" + slot.BaseIdx
                    + " | layer=" + layer + " | objectId=" + objectId
                    + " | flag=" + flag + " | villagerNum=" + args[5] + " | workerNum=" + workerNum);
                method.Invoke(field, args);
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[dismiss] ClearVillagerAddress 调用失败：" + ex.Message);
                return false;
            }
        }

        static void LogResult(JobSlot slot, int before, int after, string flagBefore, object data)
        {
            var flagAfter = GameReflect.Read(data, "Flag", "flag")?.ToString() ?? "读不到";
            Plugin.Logger?.LogInfo("[dismiss] 回读：" + slot.Display
                + " | WorkerNum " + before + "→" + after
                + " | Flag " + flagBefore + "→" + flagAfter);
        }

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
