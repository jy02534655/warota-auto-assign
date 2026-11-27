using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace WarotaAutoAssign.Core
{
    // 换帽原生命中链探针：只读 Prefix/Postfix，不改参数、不跳过原方法
    // 玩家手动换一次帽后，日志里就能看出游戏真正走了哪个方法
    internal static class HatProbe
    {
        // 已安装标记，避免重复打补丁
        static bool _installed;

        // 调用序号，用于还原调用顺序
        static int _sequence;

        // 日志上限，避免刷屏
        const int MaxEntries = 600;

        // 候选方法：类型名 + 方法名（按名字精确匹配）
        static readonly string[][] Candidates =
        {
            new[] { "Game.Chara", "AutoChangeHat" },
            new[] { "Game.Chara", "ChangeHat" },
            new[] { "Game.Chara", "SetVillagerEquipHat" },
            new[] { "Game.Chara", "EquipHatOnVillager" },
            new[] { "Game.CharaStatus", "AutoChangeHat" },
            new[] { "Game.CharaStatus", "ChangeEquipHat" },
            new[] { "Game.CharaStatus", "SetEquipHatItemId" }
        };

        // 安装探针（插件加载时调用一次）
        public static void Install()
        {
            if (_installed)
            {
                return;
            }

            _installed = true;

            try
            {
                var harmony = new Harmony("warota.autoassign.hatprobe");
                var prefix = new HarmonyMethod(typeof(HatProbe).GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic));
                var postfix = new HarmonyMethod(typeof(HatProbe).GetMethod("Postfix", BindingFlags.Static | BindingFlags.NonPublic));
                var count = 0;

                foreach (var candidate in Candidates)
                {
                    var type = GameReflect.FindType(candidate[0]);
                    if (type == null)
                    {
                        continue;
                    }

                    foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                    {
                        if (method.Name != candidate[1] || method.ContainsGenericParameters)
                        {
                            continue;
                        }

                        try
                        {
                            // 只有有返回值的方法才挂 Postfix，避免 __result 注入失败
                            harmony.Patch(method, prefix: prefix, postfix: method.ReturnType == typeof(void) ? null : postfix);
                            count++;
                            Plugin.Logger?.LogInfo("[hatprobe] 已挂探针 " + candidate[0] + "." + Describe(method));
                        }
                        catch (Exception ex)
                        {
                            Plugin.Logger?.LogWarning("[hatprobe] 挂探针失败 " + candidate[0] + "." + method.Name + ": " + ex.Message);
                        }
                    }
                }

                Plugin.Logger?.LogInfo("[hatprobe] 探针安装完成，共 " + count + " 个方法");
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogError("[hatprobe] 安装失败: " + ex);
            }
        }

        // 进入原方法之前记录：方法、参数、调用顺序、调用栈
        static void Prefix(MethodBase __originalMethod, object[] __args)
        {
            if (_sequence >= MaxEntries)
            {
                return;
            }

            try
            {
                var seq = ++_sequence;
                var args = __args == null
                    ? ""
                    : string.Join(", ", __args.Select(item => item == null ? "null" : item.ToString()));

                Plugin.Logger?.LogInfo("[hatprobe] #" + seq + " 进入 " + Describe(__originalMethod) + " 参数=[" + args + "]");

                // 调用栈只取前几层，足够区分“界面 -> 游戏逻辑 -> 原生”这条链
                var trace = new StackTrace(2, false);
                var frames = new List<string>();
                for (var i = 0; i < Math.Min(4, trace.FrameCount); i++)
                {
                    var frame = trace.GetFrame(i);
                    var method = frame == null ? null : frame.GetMethod();
                    if (method != null)
                    {
                        frames.Add(method.DeclaringType?.Name + "." + method.Name);
                    }
                }

                Plugin.Logger?.LogInfo("[hatprobe]    调用栈 " + string.Join(" <- ", frames));
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[hatprobe] 记录失败: " + ex.Message);
            }
        }

        // 原方法执行后记录返回值
        static void Postfix(MethodBase __originalMethod, object __result)
        {
            if (_sequence > MaxEntries)
            {
                return;
            }

            try
            {
                // MethodBase 没有 ReturnType，需要转成 MethodInfo 再判断
                var original = __originalMethod as MethodInfo;
                if (original == null || original.ReturnType == typeof(void))
                {
                    return;
                }

                Plugin.Logger?.LogInfo("[hatprobe]    返回 " + (__result == null ? "null" : __result.ToString()));
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[hatprobe] 记录返回值失败: " + ex.Message);
            }
        }

        // 帽子唯一性探测：输出判定依据
        public static void RunUniquenessProbe()
        {
            try
            {
                Plugin.Logger?.LogInfo("[hatunique] ===== 帽子唯一性探测开始 =====");

                // 背包里每种 itemId 的堆叠数量
                var stock = VillagerScanner.SnapshotInventory();
                if (stock.Count == 0)
                {
                    Plugin.Logger?.LogWarning("[hatunique] 背包快照为空，无法判断");
                }

                // 当前佩戴情况：帽型 -> 佩戴人数与 itemId 集合
                var wornByType = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var wornItemIds = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
                var charaType = GameReflect.FindType("Game.Chara");
                var charaList = charaType == null ? null : GameReflect.ReadStatic(charaType, "CharaList", "ActiveCharaList");
                foreach (var chara in GameReflect.Enumerate(charaList))
                {
                    var state = VillagerScanner.ReadHatState(chara);
                    if (!state.HasHat)
                    {
                        continue;
                    }

                    wornByType.TryGetValue(state.TypeName, out var people);
                    wornByType[state.TypeName] = people + 1;

                    if (!wornItemIds.TryGetValue(state.TypeName, out var ids))
                    {
                        ids = new HashSet<int>();
                        wornItemIds[state.TypeName] = ids;
                    }

                    if (state.ItemId > 0)
                    {
                        ids.Add(state.ItemId);
                    }
                }

                // 逐帽型输出：背包数量、佩戴人数、itemId 种类
                var duplicated = 0;
                var checkedTypes = 0;
                foreach (var pair in VillagerScanner.HatTypeItemIds())
                {
                    checkedTypes++;
                    var hatType = pair.Key;
                    var itemId = pair.Value;
                    stock.TryGetValue(itemId, out var stockNum);
                    wornByType.TryGetValue(hatType, out var wornNum);
                    wornItemIds.TryGetValue(hatType, out var ids);
                    var idCount = ids == null ? 0 : ids.Count;

                    var duplicatedHere = stockNum > 1 || wornNum > 1 || idCount > 1;
                    if (duplicatedHere)
                    {
                        duplicated++;
                    }

                    Plugin.Logger?.LogInfo("[hatunique] " + hatType + " itemId=" + itemId
                        + " 背包数量=" + stockNum + " 佩戴人数=" + wornNum + " 佩戴itemId种类=" + idCount
                        + " -> " + (duplicatedHere ? "可重复" : "未见重复"));
                }

                Plugin.Logger?.LogInfo("[hatunique] 共检查帽型 " + checkedTypes + " 个，其中可重复 " + duplicated + " 个");
                Plugin.Logger?.LogInfo("[hatunique] 判定依据：同 itemId 背包堆叠数>1、同帽型佩戴人数>1、或同帽型出现多个 itemId，任一成立即视为帽子不唯一");
                Plugin.Logger?.LogInfo("[hatunique] 结论：" + (duplicated > 0
                    ? "帽子不唯一，批量分配必须按库存数量占位"
                    : "未发现重复，可暂按唯一处理（仍需实机换帽验证）"));
                Plugin.Logger?.LogInfo("[hatunique] ===== 帽子唯一性探测结束 =====");
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogError("[hatunique] 探测失败: " + ex);
            }
        }

        // 方法签名文本
        static string Describe(MethodBase method)
        {
            if (method == null)
            {
                return "未知方法";
            }

            var parameters = string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name));
            return method.Name + "(" + parameters + ")";
        }
    }
}
