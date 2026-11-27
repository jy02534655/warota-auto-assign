using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using WarotaAutoAssign.Core;

namespace WarotaAutoAssign.UI
{
    // 只读探针：记录游戏本地化 key -> 最终显示文本
    // 目的：用游戏自己的映射替换插件里的硬编码中文词典
    [HarmonyPatch]
    internal static class LocalizeProbePatch
    {
        // 已记录过的 “key => 文本”，避免同一项反复刷日志
        static readonly HashSet<string> Logged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 日志上限，防止一次性写出几万行
        const int MaxEntries = 800;

        // 目标方法：CUGUILocalizeTextMeshPro.GetString()（private，但 Harmony 可以补）
        static MethodBase TargetMethod()
        {
            var type = AccessTools.TypeByName("Game.CUGUILocalizeTextMeshPro");
            return type == null ? null : AccessTools.Method(type, "GetString");
        }

        // 原方法执行后，key 在 StringParamLabel 上，结果在 __result 里
        static void Postfix(object __instance, ref string __result)
        {
            if (Logged.Count >= MaxEntries)
            {
                return;
            }

            try
            {
                // 读出这一项对应的本地化 key
                var key = GameReflect.Read(__instance, "StringParamLabel") as string;
                if (string.IsNullOrEmpty(key))
                {
                    return;
                }

                // 只记录第一次出现的组合
                var line = key + " => " + (__result ?? "");
                if (Logged.Add(line))
                {
                    Plugin.Logger?.LogInfo("[localize] " + line);
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[localize] 记录失败: " + (ex.InnerException ?? ex).Message);
            }
        }
    }
}
