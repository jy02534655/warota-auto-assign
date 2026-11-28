using System;
using System.Reflection;

namespace WarotaAutoAssign.Core
{
    // 远程打开游戏原生储物箱界面：只调用游戏自己的 UI 入口，不搬运物品
    internal static class ContainerMenuService
    {
        // 主角世界 id：供诊断输出
        public static int PlayerWorldId()
        {
            return ReadPlayerWorldId();
        }

        // 菜单状态文本：供 F6 诊断输出
        public static string DescribeMenuState()
        {
            var menu = GetOpenMenu();
            if (menu == null)
            {
                return "未打开";
            }

            var step = ToInt(GameReflect.Read(menu, "step", "Step"), -1);
            var idx = ToInt(GameReflect.Read(menu, "currentStorageBoxIdx", "currentStorageBoxIdx"), -1);
            var gameObject = GameReflect.Read(menu, "gameObject", "gameObject");
            var active = gameObject == null ? null : GameReflect.Read(gameObject, "activeInHierarchy", "activeInHierarchy");
            return "step=" + step + " currentStorageBoxIdx=" + idx + " active=" + (active ?? "?");
        }

        // 取游戏当前正在运行的箱子菜单对象；没打开时为 null
        public static object GetOpenMenu()
        {
            try
            {
                var managerType = GameReflect.FindType("Game.indicator.IndicatorManager");
                var manager = FindManager(managerType);
                if (manager == null)
                {
                    return null;
                }

                foreach (var method in manager.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (method.Name == "GetStorageBoxMenu" && method.GetParameters().Length == 0)
                    {
                        return method.Invoke(manager, null);
                    }
                }
            }
            catch
            {
                // 读不到按未打开处理
            }

            return null;
        }

        // 箱子界面是否仍然显示：step=Exit(200) 或对象失活即视为关闭
        public static bool IsMenuVisible()
        {
            var menu = GetOpenMenu();
            if (menu == null)
            {
                return false;
            }

            var step = ToInt(GameReflect.Read(menu, "step", "Step"), -1);
            if (step == 200)
            {
                return false;
            }

            var gameObject = GameReflect.Read(menu, "gameObject", "gameObject");
            if (gameObject == null)
            {
                return true;
            }

            var active = GameReflect.Read(gameObject, "activeInHierarchy", "activeInHierarchy");
            return active == null || Convert.ToBoolean(active);
        }

        // 当前场景里属于主角自己的储物箱（按世界 id 过滤掉别人/别处的箱子）
        public static System.Collections.Generic.List<ContainerRef> ListCurrentFieldBoxes()
        {
            var result = new System.Collections.Generic.List<ContainerRef>();
            var fieldId = ReadCurrentFieldId();
            var playerWorldId = ReadPlayerWorldId();
            var skipped = 0;

            var containers = ContainerInventory.ListContainers(out _);
            foreach (var container in containers)
            {
                if (container.Kind != ContainerKind.StorageBox)
                {
                    continue;
                }

                // 跨场景箱子没有实体对象，不参与随机与切换
                if (fieldId >= 0 && container.FieldId != fieldId)
                {
                    continue;
                }

                // 只保留主角世界里的箱子：WorldId 来自 StorageBoxLink，
                // 主角世界取 GameData.lastMyHouseWorldId（读不到时退回 currentWorldId）
                if (playerWorldId >= 0 && container.WorldId > 0 && container.WorldId != playerWorldId)
                {
                    skipped++;
                    continue;
                }

                result.Add(container);
            }

            if (skipped > 0)
            {
                Plugin.Logger?.LogInfo("[container] 已排除 " + skipped + " 个非主角世界的箱子（主角世界=" + playerWorldId + "）");
            }

            result.Sort((a, b) => a.BoxIndex.CompareTo(b.BoxIndex));
            Plugin.Logger?.LogInfo("[container] 箱子过滤：主角世界=" + playerWorldId
                + " 当前场景保留=" + result.Count + " 排除其它世界=" + skipped);
            return result;
        }

        // 主角自己的世界 id：优先 lastMyHouseWorldId，缺省用 currentWorldId
        static int ReadPlayerWorldId()
        {
            try
            {
                var gameData = ContainerInventory.ReadGameData();
                if (gameData == null)
                {
                    return -1;
                }

                var id = ToInt(GameReflect.Read(gameData, "lastMyHouseWorldId", "LastMyHouseWorldId"), -1);
                if (id < 0)
                {
                    id = ToInt(GameReflect.Read(gameData, "currentWorldId", "CurrentWorldId"), -1);
                }

                return id;
            }
            catch
            {
                return -1;
            }
        }

        // 箱子标识：只显示简洁序号与坐标
        public static string Describe(ContainerRef box)
        {
            if (box == null)
            {
                return "未选择";
            }

            return "箱#" + (box.BoxIndex + 1) + "  " + box.Position;
        }

        // 远程打开失败时返回原因；成功返回空字符串
        public static string TryOpen(ContainerRef container)
        {
            if (container == null)
            {
                return "未选择容器";
            }

            if (container.Kind != ContainerKind.StorageBox)
            {
                return "随身背包没有独立的存取界面";
            }

            // 箱子必须在当前已加载场景：跨场景箱子缺少实体对象，游戏界面无法正确定位
            var currentFieldId = ReadCurrentFieldId();
            if (currentFieldId >= 0 && container.FieldId != currentFieldId)
            {
                return "只能远程打开当前场景的箱子（该箱在 " + Display(container.SceneName) + "）";
            }

            if (container.PosRaw == null)
            {
                return "箱子坐标缺失，请按 F5 重新扫描";
            }

            var managerType = GameReflect.FindType("Game.indicator.IndicatorManager");
            var manager = FindManager(managerType);
            if (manager == null)
            {
                return "未找到游戏 IndicatorManager";
            }

            var method = FindOpenMethod(managerType);
            if (method == null)
            {
                return "游戏没有 OpenStorageBoxMenu 接口";
            }

            try
            {
                var parameters = method.GetParameters();

                // 第一个参数是 StorageBoxMenu/Types，0 表示普通储物箱
                var typeArg = parameters[0].ParameterType.IsEnum
                    ? Enum.ToObject(parameters[0].ParameterType, 0)
                    : (object)0;

                method.Invoke(manager, new[] { typeArg, (object)container.BoxIndex, container.PosRaw });
                Plugin.Logger?.LogInfo("[container] 远程打开箱子 idx=" + container.BoxIndex
                    + " pos=" + container.Position + " 场景=" + Display(container.SceneName));
                return string.Empty;
            }
            catch (Exception ex)
            {
                var inner = ex.InnerException ?? ex;
                Plugin.Logger?.LogWarning("[container] 远程打开箱子失败：" + inner.GetType().Name + " " + inner.Message);
                return inner.GetType().Name + " " + inner.Message;
            }
        }

        // 读当前场景 Field 对象
        static object ReadCurrentField()
        {
            try
            {
                var sceneManager = GameReflect.FindType("Game.SceneManager");
                return sceneManager == null ? null : GameReflect.ReadStatic(sceneManager, "CurrentField", "currentField");
            }
            catch
            {
                return null;
            }
        }

        // 读当前场景 Field.id
        static int ReadCurrentFieldId()
        {
            try
            {
                var field = ReadCurrentField();
                if (field == null)
                {
                    return -1;
                }

                return ToInt(GameReflect.Read(field, "id", "Id"), -1);
            }
            catch
            {
                return -1;
            }
        }

        // 找 OpenStorageBoxMenu(Types, int, Vector3Int)
        static MethodInfo FindOpenMethod(Type managerType)
        {
            if (managerType == null)
            {
                return null;
            }

            foreach (var method in managerType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (method.Name == "OpenStorageBoxMenu" && method.GetParameters().Length == 3)
                {
                    return method;
                }
            }

            return null;
        }

        // 取 IndicatorManager 单例：优先 lib.Singleton.Instance，其次场景对象查找
        static object FindManager(Type managerType)
        {
            if (managerType == null)
            {
                return null;
            }

            try
            {
                var property = managerType.GetProperty(
                    "Instance",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.FlattenHierarchy);
                var instance = property == null ? null : property.GetValue(null);
                if (instance != null)
                {
                    return instance;
                }
            }
            catch
            {
                // 单例属性不可用时走场景查找
            }

            return FindSceneObject(managerType);
        }

        // Unity 场景查找：先找激活对象，再连未激活对象一起找
        static object FindSceneObject(Type type)
        {
            try
            {
                var finder = typeof(UnityEngine.Object).GetMethod("FindObjectOfType", new[] { typeof(Type) });
                var found = finder == null ? null : finder.Invoke(null, new object[] { type });
                if (found != null)
                {
                    return found;
                }

                var includeInactive = typeof(UnityEngine.Object).GetMethod("FindObjectOfType", new[] { typeof(Type), typeof(bool) });
                return includeInactive == null ? null : includeInactive.Invoke(null, new object[] { type, true });
            }
            catch
            {
                return null;
            }
        }

        // 空文本兜底
        static string Display(string text)
        {
            return string.IsNullOrEmpty(text) ? "未知场景" : text;
        }

        // 安全转 int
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
