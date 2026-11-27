using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using WarotaAutoAssign.Core;

namespace WarotaAutoAssign.Core
{
    // 只读诊断探针：E1 工作状态 / E2 商店存档字段 / E4 村庄列表 / E5 SceneManager 静态成员
    // 只写日志，不修改任何游戏状态
    internal static class DiagnosticsProbe
    {
        // F6 统一入口：每个实验单独 try/catch，一个失败不影响其它
        public static void RunAll()
        {
            RunStep("E1", DumpWorkStates);
            RunStep("E2", DumpShopSaveFields);
            RunStep("E4", DumpInnAndVillageList);
            RunStep("E5", DumpSceneManagerStatics);
            RunStep("E8", DumpAllCharaWorkplaces);
            RunStep("E9", DumpVillageMembershipSignals);
        }

        static void RunStep(string name, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[diag] " + name + " 执行失败：" + ex.Message);
            }
        }

        // E1：逐个村民读 workType / workType2 / workTypeOld / AICondHasValidWorkplace / GetWorkPlace
        static void DumpWorkStates()
        {
            var villagers = VillagerScanner.Scan(Plugin.Settings);
            var objectDataType = GameReflect.FindType("Game.field.ObjectData");
            var working = 0;

            foreach (var snap in villagers)
            {
                var chara = snap.Instance;
                if (chara == null)
                {
                    continue;
                }

                var name = snap.Name ?? "?";
                var key = snap.CurrentWorkKey ?? "无";
                var workType = ReadIntMember(chara, "workType");
                var workType2 = ReadIntMember(chara, "workType2");
                var workTypeOld = ReadIntMember(chara, "workTypeOld");
                if (workType > 0)
                {
                    working++;
                }

                var validWorkplace = InvokeWorkplaceCondition(chara);
                var workPlace = InvokeGetWorkPlace(chara, workType, objectDataType);

                Plugin.Logger?.LogInfo("[E1] " + name
                    + " | 地址=" + key
                    + " | workType=" + FormatInt(workType)
                    + " | workType2=" + FormatInt(workType2)
                    + " | workTypeOld=" + FormatInt(workTypeOld)
                    + " | AICondHasValidWorkplace=" + validWorkplace
                    + " | GetWorkPlace=" + workPlace);
            }

            Plugin.Logger?.LogInfo("[E1] 共 " + villagers.Count + " 名村民，workType>0 的 " + working + " 人");
        }

        // E2：对比本村商店 #4 与三个外村商店的 SaveData 全字段
        static void DumpShopSaveFields()
        {
            var field = GameReflect.ReadStatic(GameReflect.FindType("Game.SceneManager"), "CurrentField", "currentField");
            var list = field == null ? null : GameReflect.Read(field, "ObjectDataList", "objectDataList");
            if (list == null)
            {
                Plugin.Logger?.LogWarning("[E2] 读不到 ObjectDataList");
                return;
            }

            var targets = new[] { 3664452, 3265971, 3382589, 3422710, 3409473 };
            var perBase = new Dictionary<int, Dictionary<string, string>>();

            foreach (var data in GameReflect.Enumerate(list))
            {
                var baseIdx = ToInt(GameReflect.Read(data, "BaseIdx", "baseIdx"));
                if (Array.IndexOf(targets, baseIdx) < 0)
                {
                    continue;
                }

                var save = GameReflect.Read(data, "Data", "data");
                if (save == null)
                {
                    Plugin.Logger?.LogWarning("[E2] base=" + baseIdx + " 读不到 Data");
                    continue;
                }

                var values = new Dictionary<string, string>();
                foreach (var info in save.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (SkipField(info.Name))
                    {
                        continue;
                    }

                    string text;
                    try
                    {
                        text = FormatValue(info.GetValue(save));
                    }
                    catch (Exception ex)
                    {
                        text = "读不到(" + ex.GetType().Name + ")";
                    }

                    values[info.Name] = text;
                    Plugin.Logger?.LogInfo("[E2] base=" + baseIdx + " | Data." + info.Name
                        + " = " + text + " | 类型=" + info.FieldType.Name);
                }

                // SaveData 的真实字段在 interop 里是属性（ObjectId/Pos/WorkerNum/Lv 等），必须一起 dump
                foreach (var info in save.GetType().GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (SkipField(info.Name) || info.GetIndexParameters().Length != 0)
                    {
                        continue;
                    }

                    string text;
                    try
                    {
                        text = FormatValue(info.GetValue(save));
                    }
                    catch (Exception ex)
                    {
                        text = "读不到(" + ex.GetType().Name + ")";
                    }

                    values[info.Name] = text;
                    Plugin.Logger?.LogInfo("[E2] base=" + baseIdx + " | Data." + info.Name
                        + " = " + text + " | 类型=" + info.PropertyType.Name);
                }

                perBase[baseIdx] = values;
            }

            // 只输出四个商店之间取值不同的字段，优先找只在 #4 非零/非空的项
            var allFields = new HashSet<string>();
            foreach (var values in perBase.Values)
            {
                foreach (var key in values.Keys)
                {
                    allFields.Add(key);
                }
            }

            foreach (var fieldName in allFields)
            {
                var texts = new List<string>();
                foreach (var baseIdx in targets)
                {
                    Dictionary<string, string> values;
                    texts.Add(perBase.TryGetValue(baseIdx, out values) && values.ContainsKey(fieldName)
                        ? values[fieldName]
                        : "缺失");
                }

                if (texts.TrueForAll(t => t == texts[0]))
                {
                    continue;
                }

                var line = new StringBuilder("[E2] 差异字段 " + fieldName);
                for (var i = 0; i < targets.Length; i++)
                {
                    line.Append(" | #").Append(i + 1).Append("(").Append(targets[i]).Append(")=").Append(texts[i]);
                }

                Plugin.Logger?.LogInfo(line.ToString());
            }
        }

        // E4：dump innAndVillageList 的元素，判断它是否只含本村对象
        static void DumpInnAndVillageList()
        {
            var field = GameReflect.ReadStatic(GameReflect.FindType("Game.SceneManager"), "CurrentField", "currentField");
            var list = field == null ? null : GameReflect.Read(field, "innAndVillageList", "InnAndVillageList");
            if (list == null)
            {
                Plugin.Logger?.LogWarning("[E4] 读不到 innAndVillageList");
                return;
            }

            var count = 0;
            foreach (var data in GameReflect.Enumerate(list))
            {
                count++;
                var baseIdx = ToInt(GameReflect.Read(data, "BaseIdx", "baseIdx"));
                var save = GameReflect.Read(data, "Data", "data");
                var layer = save == null ? "读不到" : FormatInt(ToInt(GameReflect.Read(save, "ObjectLayer", "objectLayer")));
                var pos = save == null ? null : GameReflect.Read(save, "Pos", "pos");
                var x = pos == null ? "读不到" : FormatInt(ToInt(GameReflect.Read(pos, "x", "X", "m_X")));
                var z = pos == null ? "读不到" : FormatInt(ToInt(GameReflect.Read(pos, "z", "Z", "m_Z")));
                var isStore = InvokeBool(data, "IsStore");
                var isInn = InvokeBool(data, "IsInnAndVillage");
                Plugin.Logger?.LogInfo("[E4] 元素 " + count + " | base=" + baseIdx + " | 层=" + layer
                    + " | 坐标=(" + x + ",?," + z + ") | IsStore=" + isStore + " | IsInnAndVillage=" + isInn);
            }

            Plugin.Logger?.LogInfo("[E4] innAndVillageList 元素类型=" + list.GetType().Name + "，数量=" + count);
        }

        // E8：检查所有角色列表（含非村民）里谁持有目标岗位地址，并 dump 相关计数
        static void DumpAllCharaWorkplaces()
        {
            var field = GameReflect.ReadStatic(GameReflect.FindType("Game.SceneManager"), "CurrentField", "currentField");
            if (field != null)
            {
                Plugin.Logger?.LogInfo("[E8] Field.villagerObjectDataCount="
                    + (GameReflect.Read(field, "villagerObjectDataCount", "VillagerObjectDataCount")?.ToString() ?? "读不到"));
                var dispatchList = GameReflect.Read(field, "villagerDispatchList", "VillagerDispatchList");
                var dispatchCount = 0;
                foreach (var ignored in GameReflect.Enumerate(dispatchList))
                {
                    dispatchCount++;
                }

                Plugin.Logger?.LogInfo("[E8] Field.villagerDispatchList 人数=" + dispatchCount);
            }

            var charaType = GameReflect.FindType("Game.Chara");
            foreach (var listName in new[] { "CharaList", "ActiveCharaList" })
            {
                var list = GameReflect.ReadStatic(charaType, listName);
                if (list == null)
                {
                    Plugin.Logger?.LogWarning("[E8] 读不到 Chara." + listName);
                    continue;
                }

                var total = 0;
                var withPlace = 0;
                foreach (var chara in GameReflect.Enumerate(list))
                {
                    total++;
                    var key = VillagerScanner.ReadWorkplaceKey(chara);
                    if (string.IsNullOrEmpty(key))
                    {
                        continue;
                    }

                    withPlace++;
                    var name = VillagerScanner.ReadName(chara) ?? "?";
                    var typeName = chara.GetType().Name;
                    var hit = key == "FirstFloor:3409473" || key == "FirstFloor:3664452";
                    Plugin.Logger?.LogInfo("[E8] " + listName + "：" + name + " | 类型=" + typeName
                        + " | 地址=" + key + (hit ? "  ← 命中目标" : ""));
                }

                Plugin.Logger?.LogInfo("[E8] " + listName + " 共 " + total + " 个，有岗位地址的 " + withPlace + " 个");
            }
        }

        // E9：村庄归属候选信号（Flag.Village / Field.IsInVillage / IsVillageId / IsEnableInnAndVillage）
        static void DumpVillageMembershipSignals()
        {
            var field = GameReflect.ReadStatic(GameReflect.FindType("Game.SceneManager"), "CurrentField", "currentField");
            if (field == null)
            {
                Plugin.Logger?.LogWarning("[E9] 读不到 CurrentField");
                return;
            }

            Plugin.Logger?.LogInfo("[E9] Field：fieldIdx=" + Describe(GameReflect.Read(field, "fieldIdx", "FieldIdx"))
                + " | isVillageTileMapActive=" + Describe(GameReflect.Read(field, "isVillageTileMapActive", "IsVillageTileMapActive"))
                + " | VillageObjectListCount=" + Describe(GameReflect.Read(field, "VillageObjectListCount", "villageObjectListCount"))
                + " | GetVillageBgmId=" + DescribeInvoke(field, "GetVillageBgmId"));

            var list = GameReflect.Read(field, "ObjectDataList", "objectDataList");
            foreach (var data in GameReflect.Enumerate(list))
            {
                if (data == null)
                {
                    continue;
                }

                var name = VillagerScanner.ResolveWorkplaceName(
                    Describe(GameReflect.Read(GameReflect.Read(data, "Data", "data"), "ObjectLayer", "objectLayer")),
                    ToInt(GameReflect.Read(data, "BaseIdx", "baseIdx")));
                if (string.IsNullOrEmpty(name)
                    || (name.IndexOf("商店", StringComparison.Ordinal) < 0
                        && name.IndexOf("挖掘小屋", StringComparison.Ordinal) < 0
                        && name.IndexOf("厕所", StringComparison.Ordinal) < 0
                        && name.IndexOf("农事小屋", StringComparison.Ordinal) < 0
                        && name.IndexOf("教堂", StringComparison.Ordinal) < 0))
                {
                    continue;
                }

                var save = GameReflect.Read(data, "Data", "data");
                var baseIdx = ToInt(GameReflect.Read(data, "BaseIdx", "baseIdx"));
                var flagRaw = save == null ? null : GameReflect.Read(save, "Flag", "flag");
                var flagInt = ToInt(flagRaw);
                var pos = save == null ? null : GameReflect.Read(save, "Pos", "pos");
                var px = ToInt(GameReflect.Read(pos, "x", "X"));
                var py = ToInt(GameReflect.Read(pos, "y", "Y"));
                var pz = ToInt(GameReflect.Read(pos, "z", "Z"));
                var objectId = save == null ? null : GameReflect.Read(save, "ObjectId", "objectId");

                var inVillage = DescribeInvoke(field, "IsInVillage",
                    new object[] { new UnityEngine.Vector3(px, py, pz), 0 });
                var isVillageId = DescribeInvoke(field, "IsVillageId", new[] { objectId });
                var isEnableInn = DescribeInvoke(field, "IsEnableInnAndVillage", new[] { objectId });

                Plugin.Logger?.LogInfo("[E9] " + name + " | base=" + baseIdx
                    + " | 坐标=(" + px + "," + py + "," + pz + ")"
                    + " | Flag=" + Describe(flagRaw) + "(" + flagInt + ")"
                    + " | Village位=" + HasFlag(flagInt, 4)
                    + " | VillageCount位=" + HasFlag(flagInt, 524288)
                    + " | PlayerBuild=" + HasFlag(flagInt, 2097152)
                    + " | NotAvailable=" + HasFlag(flagInt, 2048)
                    + " | IsInVillage=" + inVillage
                    + " | IsVillageId=" + isVillageId
                    + " | IsEnableInnAndVillage=" + isEnableInn);
            }

            // 村民侧对照：蕾娜（绿洲聚落，外村）与一名本村村民
            var villagers = VillagerScanner.Scan(Plugin.Settings);
            var localSeen = false;
            foreach (var snap in villagers)
            {
                if (snap.Instance == null)
                {
                    continue;
                }

                var isOasis = snap.Name != null && snap.Name.IndexOf("蕾娜", StringComparison.Ordinal) >= 0;
                if (!isOasis && localSeen)
                {
                    continue;
                }

                if (!isOasis)
                {
                    localSeen = true;
                }

                Plugin.Logger?.LogInfo("[E9] 村民 " + snap.Name
                    + " | 地址=" + (string.IsNullOrEmpty(snap.CurrentWorkLayer) ? "无" : snap.CurrentWorkLayer + ":" + snap.CurrentWorkAddr)
                    + " | AICondInTheVillage=" + DescribeInvoke(snap.Instance, "AICondInTheVillage")
                    + " | AICondAtHome=" + DescribeInvoke(snap.Instance, "AICondAtHome"));
            }

            var charaType = GameReflect.FindType("Game.Chara");
            Plugin.Logger?.LogInfo("[E9] Chara.IsPlayerInVillage=" + DescribeInvoke(charaType, "IsPlayerInVillage"));
        }

        static string Describe(object value)
        {
            return value == null ? "读不到" : value.ToString();
        }

        static string DescribeInvoke(object target, string methodName, object[] args = null)
        {
            if (target == null)
            {
                return "读不到";
            }

            object result;
            string error;
            var ok = GameReflect.TryInvoke(target, "[E9]", new[] { methodName },
                new[] { args ?? new object[0] }, out result, out error);
            return ok ? Describe(result) : "调用失败(" + (error ?? "?") + ")";
        }

        static bool HasFlag(int value, int bit)
        {
            return (value & bit) != 0;
        }

        // E5：列出 SceneManager 的全部静态成员，尝试找单例并读 VillageCenterPos
        static void DumpSceneManagerStatics()
        {
            var type = GameReflect.FindType("Game.SceneManager");
            if (type == null)
            {
                Plugin.Logger?.LogWarning("[E5] 找不到 Game.SceneManager");
                return;
            }

            object instance = null;
            foreach (var current in TypeChain(type))
            {
                foreach (var fieldInfo in current.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                {
                    var value = SafeGet(() => fieldInfo.GetValue(null));
                    Plugin.Logger?.LogInfo("[E5] static field " + fieldInfo.FieldType.Name + " " + fieldInfo.Name
                        + " = " + FormatValue(value));
                    if (IsSceneManagerValue(type, value))
                    {
                        instance = value;
                    }
                }
            }

            foreach (var current in TypeChain(type))
            {
                foreach (var property in current.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                {
                    if (property.GetIndexParameters().Length != 0)
                    {
                        continue;
                    }

                    var value = SafeGet(() =>
                    {
                        var getter = property.GetGetMethod(true);
                        return getter == null ? null : getter.Invoke(null, null);
                    });
                    Plugin.Logger?.LogInfo("[E5] static prop " + property.PropertyType.Name + " " + property.Name
                        + " = " + FormatValue(value));
                    if (IsSceneManagerValue(type, value))
                    {
                        instance = value;
                    }
                }
            }

            Plugin.Logger?.LogInfo("[E5] 单例候选=" + (instance == null ? "未找到" : instance.GetType().Name));

            // 无论有没有实例，都分别尝试静态读与实例读
            LogVector("静态", () => GameReflect.ReadStatic(type, "VillageCenterPos", "villageCenterPos"));
            LogVector("静态", () => GameReflect.ReadStatic(type, "MyHousePos", "myHousePos"));
            if (instance != null)
            {
                LogVector("实例", () => GameReflect.Read(instance, "VillageCenterPos", "villageCenterPos"));
                LogVector("实例", () => GameReflect.Read(instance, "MyHousePos", "myHousePos"));
            }
        }

        // 沿继承链遍历，lib.Singleton<T> 的 Instance 在基类上
        static IEnumerable<Type> TypeChain(Type type)
        {
            for (var current = type; current != null && current != typeof(object); current = current.BaseType)
            {
                yield return current;
            }
        }

        static bool IsSceneManagerValue(Type sceneType, object value)
        {
            return value != null && (sceneType.IsInstanceOfType(value) || value.GetType().Name == sceneType.Name);
        }

        static void LogVector(string source, Func<object> reader)
        {
            try
            {
                var value = reader();
                if (value == null)
                {
                    Plugin.Logger?.LogWarning("[E5] " + source + " VillageCenterPos/MyHousePos = 读不到");
                    return;
                }

                var x = GameReflect.Read(value, "x", "X", "m_X");
                var y = GameReflect.Read(value, "y", "Y", "m_Y");
                var z = GameReflect.Read(value, "z", "Z", "m_Z");
                Plugin.Logger?.LogInfo("[E5] " + source + " 坐标 = (" + x + "," + y + "," + z + ")");
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[E5] " + source + " 读取失败：" + ex.Message);
            }
        }

        static bool SkipField(string name)
        {
            return name.StartsWith("Native")
                || name == "isWrapped"
                || name == "pooledPtr"
                || name.IndexOf("Pointer", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("ObjectClass", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("WasCollected", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("ClassPointer", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static string FormatValue(object value)
        {
            if (value == null)
            {
                return "null";
            }

            if (value is string text)
            {
                return "\"" + text + "\"";
            }

            if (value is IDictionary dictionary)
            {
                var sb = new StringBuilder("Dictionary[" + dictionary.Count + "]{");
                var index = 0;
                foreach (DictionaryEntry entry in dictionary)
                {
                    if (index++ >= 5)
                    {
                        break;
                    }

                    sb.Append(entry.Key).Append("=").Append(entry.Value).Append(";");
                }

                return sb.Append("}").ToString();
            }

            if (value is IList itemList)
            {
                var sb = new StringBuilder(value.GetType().Name + "[" + itemList.Count + "]{");
                for (var i = 0; i < itemList.Count && i < 5; i++)
                {
                    sb.Append(itemList[i]).Append(";");
                }

                return sb.Append("}").ToString();
            }

            var result = value.ToString();
            return result.Length > 160 ? result.Substring(0, 160) + "…" : result;
        }

        static object SafeGet(Func<object> reader)
        {
            try
            {
                return reader();
            }
            catch
            {
                return null;
            }
        }

        static int ReadIntMember(object target, string name)
        {
            if (target == null)
            {
                return -1;
            }

            var value = GameReflect.Read(target, name, char.ToUpperInvariant(name[0]) + name.Substring(1));
            return ToInt(value);
        }

        static string FormatInt(int value)
        {
            return value < 0 ? "读不到" : value.ToString();
        }

        // AICondHasValidWorkplace 可能是无参或需要一个 Field 参数，两种都尝试
        static string InvokeWorkplaceCondition(object chara)
        {
            object result;
            string error;
            if (GameReflect.TryInvoke(chara, "[E1]", new[] { "AICondHasValidWorkplace" },
                new[] { Array.Empty<object>() }, out result, out error))
            {
                return result == null ? "读不到" : result.ToString();
            }

            var field = GameReflect.ReadStatic(GameReflect.FindType("Game.SceneManager"), "CurrentField", "currentField");
            if (field != null && GameReflect.TryInvoke(chara, "[E1]", new[] { "AICondHasValidWorkplace" },
                new[] { new[] { field } }, out result, out error))
            {
                return result == null ? "读不到" : result.ToString();
            }

            return "读不到";
        }

        static string InvokeNoArg(object target, string methodName)
        {
            object result;
            string error;
            if (!GameReflect.TryInvoke(target, "[E1]", new[] { methodName },
                new[] { Array.Empty<object>() }, out result, out error))
            {
                return "读不到" + (string.IsNullOrEmpty(error) ? "" : "(" + error + ")");
            }

            return result == null ? "读不到" : result.ToString();
        }

        static string InvokeBool(object target, string methodName)
        {
            var text = InvokeNoArg(target, methodName);
            return text == "读不到" ? text : text;
        }

        // GetWorkPlace(WorkTypes, out ObjectData)：byref 参数，直接反射调用
        static string InvokeGetWorkPlace(object chara, int workType, Type objectDataType)
        {
            try
            {
                var method = chara.GetType().GetMethod("GetWorkPlace",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (method == null || objectDataType == null)
                {
                    return "读不到方法";
                }

                var parameters = method.GetParameters();
                if (parameters.Length != 2 || !parameters[1].ParameterType.IsByRef)
                {
                    return "签名不符";
                }

                var args = new object[] { Enum.ToObject(parameters[0].ParameterType, Math.Max(workType, 0)), null };
                var result = method.Invoke(chara, args);
                var workPlace = args[1];
                var baseIdx = workPlace == null ? "null" : GameReflect.Read(workPlace, "BaseIdx", "baseIdx")?.ToString();
                return (result is bool ok && ok ? "true" : "false") + " base=" + (baseIdx ?? "?");
            }
            catch (Exception ex)
            {
                return "读不到(" + ex.GetType().Name + ")";
            }
        }

        static int ToInt(object value)
        {
            if (value == null)
            {
                return -1;
            }

            try
            {
                return Convert.ToInt32(value);
            }
            catch
            {
                return -1;
            }
        }
    }

    // E3：给 SetWorkPlace 打点，记录调用上下文与返回值，只读不干预
    [HarmonyPatch]
    internal static class SetWorkPlaceProbePatch
    {
        static MethodBase TargetMethod()
        {
            var type = AccessTools.TypeByName("Game.CharaVillager") ?? AccessTools.TypeByName("Game.Chara");
            if (type == null)
            {
                return null;
            }

            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (method.Name == "SetWorkPlace" && method.GetParameters().Length == 1)
                {
                    return method;
                }
            }

            return null;
        }

        static void Prefix(object __instance, object[] __args)
        {
            try
            {
                var name = VillagerScanner.ReadName(__instance) ?? "?";
                var before = VillagerScanner.ReadWorkplaceKey(__instance) ?? "无";
                var target = __args != null && __args.Length > 0 ? __args[0] : null;
                var baseIdx = target == null ? "?" : (GameReflect.Read(target, "BaseIdx", "baseIdx")?.ToString() ?? "?");
                var layer = target == null ? "?" : (GameReflect.Read(target, "Data", "data") == null
                    ? "?"
                    : GameReflect.Read(GameReflect.Read(target, "Data", "data"), "ObjectLayer", "objectLayer")?.ToString() ?? "?");
                Plugin.Logger?.LogInfo("[E3] SetWorkPlace 调用 " + name + " → base=" + baseIdx
                    + " | 层级=" + layer + " | 调用前地址=" + before);
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[E3] Prefix 记录失败：" + ex.Message);
            }
        }

        static void Postfix(object __instance, object[] __args, ref bool __result)
        {
            try
            {
                var name = VillagerScanner.ReadName(__instance) ?? "?";
                var after = VillagerScanner.ReadWorkplaceKey(__instance) ?? "无";
                var target = __args != null && __args.Length > 0 ? __args[0] : null;
                var baseIdx = target == null ? "?" : (GameReflect.Read(target, "BaseIdx", "baseIdx")?.ToString() ?? "?");
                var workerNum = target == null ? -1 : VillagerScanner.ReadGameWorkerNumOf(target);
                Plugin.Logger?.LogInfo("[E3] SetWorkPlace 返回 " + __result + " | " + name
                    + " → base=" + baseIdx + " | 调用后地址=" + after + " | WorkerNum=" + workerNum);
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[E3] Postfix 记录失败：" + ex.Message);
            }
        }
    }
}
