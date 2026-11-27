using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using WarotaAutoAssign.Core;

namespace WarotaAutoAssign.UI
{
    // 光标守卫：面板打开期间强制显示并解锁鼠标
    // 游戏每帧都会把自己的光标状态写回去，只靠 Toggle 时设置一次不够
    internal static class CursorGuard
    {
        // 自动分配面板是否可见
        public static bool AutoPanelVisible;

        // 容器面板是否可见
        public static bool ContainerPanelVisible;

        // 是否有任意面板打开
        public static bool AnyPanelOpen
        {
            get { return AutoPanelVisible || ContainerPanelVisible; }
        }

        // 关闭面板的那一帧要吞掉 ESC，避免同一帧触发游戏退出界面
        public static int SwallowEscapeFrame = -1;

        // 本次面板打开期间是否已经记录过滚轮拦截命中（避免刷屏）
        static bool _wheelHitLogged;

        // 记录一次拦截命中，证明补丁真的生效
        public static void NoteWheelHit(string source)
        {
            if (_wheelHitLogged)
            {
                return;
            }

            _wheelHitLogged = true;
            Plugin.Logger?.LogInfo("[wheel] 拦截命中：" + source + "（面板打开期间已屏蔽）");
        }

        // 安装 Harmony 补丁（失败只记录日志，不影响面板）
        public static void Init()
        {
            var harmony = new Harmony(Plugin.Guid);

            TryPatch(harmony, typeof(SetCursorPatch));
            TryPatch(harmony, typeof(CursorLockPatch));
            TryPatch(harmony, typeof(InputMouseDeltaPatch));
            TryPatch(harmony, typeof(SceneCameraMousePatch));

            // 面板打开期间屏蔽滚轮，避免游戏快捷栏跟着滚动
            TryPatch(harmony, typeof(InputScrollPatch));
            TryPatch(harmony, typeof(InputScrollDeltaPatch));
            TryPatch(harmony, typeof(InputScrollRawPatch));

            // 游戏自己的滚轮入口：InputManager.GetWheel()，快捷栏切换读的是这里
            TryPatch(harmony, typeof(InputManagerWheelPatch));

            // InControl 鼠标提供者的滚动增量，作为第二层拦截
            TryPatch(harmony, typeof(InControlScrollPatch));

            // ESC 关闭面板时，同一帧不让游戏读到 ESC
            TryPatch(harmony, typeof(GameEscapePatch));

            // 游戏自己的键盘封装：UI 读的是 InputManager.GetKeyInput(Escape)，不是 UnityEngine.Input
            TryPatch(harmony, typeof(InputManagerEscapePatch));

            // 手柄路径：isPadTrigger / IsPadTrigger 读 Cancel / 系统键 / Pause
            TryPatch(harmony, typeof(InputManagerPadTriggerPatch));
            TryPatch(harmony, typeof(InputManagerPadTriggerStaticPatch));

            // UI 兜底：面板打开时不许打开游戏系统菜单（退出游戏就在里面）
            TryPatch(harmony, typeof(SystemMenuOpenPatch));
            TryPatch(harmony, typeof(MenuOpenSystemPatch));

            // 只读本地化探针：收集游戏 key -> 中文，替换硬编码词典
            TryPatch(harmony, typeof(LocalizeProbePatch));

            // 只读派工探针：记录 SetWorkPlace 调用上下文与返回值
            TryPatch(harmony, typeof(SetWorkPlaceProbePatch));
        }

        // 单独捕获，避免一个补丁失败导致另一个也不装
        static void TryPatch(Harmony harmony, Type patchType)
        {
            try
            {
                harmony.PatchAll(patchType);
                Plugin.Logger?.LogInfo("[cursor] 已安装补丁 " + patchType.Name);
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[cursor] 补丁 " + patchType.Name + " 安装失败: " + ex.Message);
            }
        }

        // 每帧兜底：确保鼠标可见且未锁定
        public static void Enforce()
        {
            if (!AnyPanelOpen)
            {
                // 面板关闭后恢复游戏的 UI 导航（ESC/Cancel 才重新有效）
                RestoreGameNavigation();

                // 面板关闭后允许下次打开重新记录命中
                _wheelHitLogged = false;
                return;
            }

            // 面板打开期间关掉 uGUI 的导航事件，ESC 的 Cancel 事件不会再传给游戏 UI
            SuppressGameNavigation();

            if (!Cursor.visible)
            {
                Cursor.visible = true;
            }

            if (Cursor.lockState != CursorLockMode.None)
            {
                Cursor.lockState = CursorLockMode.None;
            }
        }

        // 是否已经关闭过游戏 UI 导航
        static bool _navigationSuppressed;

        // 关闭游戏 uGUI 导航：EventSystem.sendNavigationEvents = false
        static void SuppressGameNavigation()
        {
            if (_navigationSuppressed)
            {
                return;
            }

            if (SetNavigationEvents(false))
            {
                _navigationSuppressed = true;
                Plugin.Logger?.LogInfo("[esc] 已关闭游戏 EventSystem 导航事件（面板打开期间）");
            }
        }

        // 恢复游戏 uGUI 导航
        static void RestoreGameNavigation()
        {
            if (!_navigationSuppressed)
            {
                return;
            }

            if (SetNavigationEvents(true))
            {
                _navigationSuppressed = false;
                Plugin.Logger?.LogInfo("[esc] 已恢复游戏 EventSystem 导航事件（面板已关闭）");
            }
        }

        // 反射写 EventSystem.sendNavigationEvents，避免编译期依赖 UnityEngine.UI
        static bool SetNavigationEvents(bool enabled)
        {
            try
            {
                // EventSystem.current 是静态属性
                var type = AccessTools.TypeByName("UnityEngine.EventSystems.EventSystem");
                var currentProperty = type == null ? null : type.GetProperty("current", BindingFlags.Public | BindingFlags.Static);
                var current = currentProperty == null ? null : currentProperty.GetValue(null);
                if (current == null)
                {
                    return false;
                }

                // sendNavigationEvents 可写时直接设置
                var navigationProperty = type.GetProperty("sendNavigationEvents", BindingFlags.Public | BindingFlags.Instance);
                if (navigationProperty == null || !navigationProperty.CanWrite)
                {
                    return false;
                }

                navigationProperty.SetValue(current, enabled);
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[esc] 切换 EventSystem 导航失败：" + ex.Message);
                return false;
            }
        }
    }

    // 游戏调用 InputManager.SetCursor(bool isVisible, bool isForce) 时，面板打开期间强制可见
    [HarmonyPatch]
    internal static class SetCursorPatch
    {
        // 运行时按名字解析，避免编译期引用 Assembly-CSharp
        static MethodBase TargetMethod()
        {
            // InputManager 在全局命名空间，兼容写法一并尝试
            var type = AccessTools.TypeByName("Game.InputManager") ?? AccessTools.TypeByName("InputManager");
            return type == null ? null : AccessTools.Method(type, "SetCursor", new[] { typeof(bool), typeof(bool) });
        }

        // 参数名与游戏里一致：isVisible / isForce
        static void Prefix(ref bool isVisible)
        {
            if (CursorGuard.AnyPanelOpen)
            {
                isVisible = true;
            }
        }
    }

    // 游戏锁定光标时，面板打开期间改为不锁
    [HarmonyPatch]
    internal static class CursorLockPatch
    {
        // Game.indicator.HudCursorLock.SetCursorLock() 无参数
        static MethodBase TargetMethod()
        {
            var type = AccessTools.TypeByName("Game.indicator.HudCursorLock");
            return type == null ? null : AccessTools.Method(type, "SetCursorLock");
        }

        // 原方法执行完后再把状态改回来
        static void Postfix()
        {
            CursorGuard.Enforce();
        }
    }

    // 面板打开时把鼠标增量清零，人物视角就不会跟着鼠标转
    [HarmonyPatch]
    internal static class InputMouseDeltaPatch
    {
        // InputManager.Update() 是私有方法，这里按名字取
        static MethodBase TargetMethod()
        {
            var type = AccessTools.TypeByName("Game.InputManager") ?? AccessTools.TypeByName("InputManager");
            return type == null ? null : AccessTools.Method(type, "Update");
        }

        // 原方法跑完后清零，后续摄像机就读不到位移
        static void Postfix(object __instance)
        {
            if (!CursorGuard.AnyPanelOpen)
            {
                return;
            }

            ZeroVector(__instance, "MouseDelta");
            ZeroVector(__instance, "SmoothMouseDelta");
        }

        // 反射写入 Vector3 零值
        static void ZeroVector(object instance, string name)
        {
            try
            {
                var property = instance.GetType().GetProperty(name);
                if (property != null && property.CanWrite)
                {
                    property.SetValue(instance, Vector3.zero);
                }
            }
            catch
            {
                // 个别版本属性只读时忽略
            }
        }
    }

    // 面板打开时屏蔽滚轮轴，避免游戏快捷栏跟着滚动
    [HarmonyPatch(typeof(Input), nameof(Input.GetAxis), new[] { typeof(string) })]
    internal static class InputScrollPatch
    {
        // 只拦滚轮轴，其余轴照常返回
        static bool Prefix(string axisName, ref float __result)
        {
            if (CursorGuard.AnyPanelOpen && string.Equals(axisName, "Mouse ScrollWheel", StringComparison.OrdinalIgnoreCase))
            {
                __result = 0f;
                return false;
            }

            return true;
        }
    }

    // 有些 Input 版本直接读 mouseScrollDelta 属性，这里一并清零
    [HarmonyPatch(typeof(Input), "get_mouseScrollDelta")]
    internal static class InputScrollDeltaPatch
    {
        static bool Prefix(ref Vector2 __result)
        {
            if (CursorGuard.AnyPanelOpen)
            {
                __result = Vector2.zero;
                return false;
            }

            return true;
        }
    }

    // GetAxis 的 Raw 版本：InControl 的 UnityMouseProvider 读滚轮用的是 GetAxisRaw
    [HarmonyPatch(typeof(Input), nameof(Input.GetAxisRaw), new[] { typeof(string) })]
    internal static class InputScrollRawPatch
    {
        // 只拦滚轮轴，其余轴照常返回
        static bool Prefix(string axisName, ref float __result)
        {
            if (CursorGuard.AnyPanelOpen && string.Equals(axisName, "Mouse ScrollWheel", StringComparison.OrdinalIgnoreCase))
            {
                __result = 0f;
                return false;
            }

            return true;
        }
    }

    // 游戏自己的滚轮入口：InputManager.GetWheel() 返回 float，快捷栏切换用它
    [HarmonyPatch]
    internal static class InputManagerWheelPatch
    {
        // 只记录一次命中
        static bool _hitLogged;

        static MethodBase TargetMethod()
        {
            // 类型在全局命名空间，兼容带 Game 前缀的写法
            var type = AccessTools.TypeByName("InputManager") ?? AccessTools.TypeByName("Game.InputManager");
            return type == null ? null : AccessTools.Method(type, "GetWheel");
        }

        static bool Prefix(ref float __result)
        {
            if (!CursorGuard.AnyPanelOpen)
            {
                return true;
            }

            __result = 0f;

            if (!_hitLogged)
            {
                _hitLogged = true;
                Plugin.Logger?.LogInfo("[wheel] 拦截命中：InputManager.GetWheel（面板打开期间已屏蔽，不再切换快捷栏）");
            }

            return false;
        }
    }

    // InControl 鼠标提供者的滚动增量，作为第二层保险
    [HarmonyPatch]
    internal static class InControlScrollPatch
    {
        // 只记录一次命中
        static bool _hitLogged;

        static MethodBase TargetMethod()
        {
            // UnityMouseProvider 是 InControl 实际的鼠标实现
            var type = AccessTools.TypeByName("InControl.UnityMouseProvider");
            return type == null ? null : AccessTools.Method(type, "GetDeltaScroll");
        }

        static bool Prefix(ref float __result)
        {
            if (!CursorGuard.AnyPanelOpen)
            {
                return true;
            }

            __result = 0f;

            if (!_hitLogged)
            {
                _hitLogged = true;
                Plugin.Logger?.LogInfo("[wheel] 拦截命中：InControl.UnityMouseProvider.GetDeltaScroll（面板打开期间已屏蔽）");
            }

            return false;
        }
    }

    // ESC 拦截：面板打开期间以及关闭面板的那一帧，Input.GetKeyDown(Escape) 返回 false
    [HarmonyPatch(typeof(Input), nameof(Input.GetKeyDown), new[] { typeof(KeyCode) })]
    internal static class GameEscapePatch
    {
        // 只记录一次“补丁确实被调用”，避免每帧刷屏
        static bool _hitLogged;

        static bool Prefix(KeyCode key, ref bool __result)
        {
            if (key != KeyCode.Escape)
            {
                return true;
            }

            if (!CursorGuard.AnyPanelOpen && CursorGuard.SwallowEscapeFrame != Time.frameCount)
            {
                return true;
            }

            __result = false;

            if (!_hitLogged)
            {
                _hitLogged = true;
                Plugin.Logger?.LogInfo("[esc] 拦截命中：面板打开期间已屏蔽游戏 Escape");
            }

            // 关闭那一帧顺手把标记推进到当前帧，防止游戏后续脚本再次读到
            if (CursorGuard.SwallowEscapeFrame == Time.frameCount)
            {
                Plugin.Logger?.LogInfo("[esc] 拦截命中：关闭面板帧已吞掉 Escape");
            }

            return false;
        }
    }

    // 游戏真实 ESC 入口：InputManager.GetKeyInput(KeyCode) 是 UI 读取键盘的封装，
    // UnityEngine.Input.GetKeyDown 只覆盖了插件自己，游戏暂停/退出界面走的是这里。
    [HarmonyPatch]
    internal static class InputManagerEscapePatch
    {
        // 只记录一次，避免每帧刷屏
        static bool _hitLogged;

        static MethodBase TargetMethod()
        {
            var type = AccessTools.TypeByName("InputManager") ?? AccessTools.TypeByName("Game.InputManager");
            return type == null ? null : AccessTools.Method(type, "GetKeyInput", new[] { typeof(KeyCode) });
        }

        static bool Prefix(KeyCode key, ref bool __result)
        {
            if (key != KeyCode.Escape)
            {
                return true;
            }

            if (!CursorGuard.AnyPanelOpen && CursorGuard.SwallowEscapeFrame != Time.frameCount)
            {
                return true;
            }

            __result = false;

            if (!_hitLogged)
            {
                _hitLogged = true;
                Plugin.Logger?.LogInfo("[esc] 拦截命中：InputManager.GetKeyInput(Escape)（面板打开期间已屏蔽）");
            }

            return false;
        }
    }

    // 手柄路径一：InputManager.isPadTrigger(PadButtons) 私有实例方法
    // Cancel=16777216，SubKey_SystemAndClose=9007199254740992，Pause/Start=4096
    [HarmonyPatch]
    internal static class InputManagerPadTriggerPatch
    {
        // 只记录一次命中
        static bool _hitLogged;

        static MethodBase TargetMethod()
        {
            // 类型在全局命名空间，兼容带 Game 前缀的写法
            var type = AccessTools.TypeByName("InputManager") ?? AccessTools.TypeByName("Game.InputManager");
            return type == null ? null : AccessTools.Method(type, "isPadTrigger");
        }

        // 用 __args 拿枚举参数，避免编译期依赖游戏的 PadButtons 类型
        static bool Prefix(object[] __args, ref bool __result)
        {
            if (!CursorGuard.AnyPanelOpen || __args == null || __args.Length == 0)
            {
                return true;
            }

            // 转成 long 后按位判断是否包含 Cancel / 系统键 / Pause
            long value;
            try
            {
                value = Convert.ToInt64(__args[0]);
            }
            catch
            {
                return true;
            }

            var masked = (value & 16777216L) != 0
                || (value & 9007199254740992L) != 0
                || (value & 4096L) != 0;
            if (!masked)
            {
                return true;
            }

            __result = false;

            if (!_hitLogged)
            {
                _hitLogged = true;
                Plugin.Logger?.LogInfo("[esc] 拦截命中：InputManager.isPadTrigger(Cancel/System/Pause)（面板打开期间已屏蔽）");
            }

            return false;
        }
    }

    // 手柄路径二：InputManager.IsPadTrigger(PadButtons, bool) 公开静态方法
    [HarmonyPatch]
    internal static class InputManagerPadTriggerStaticPatch
    {
        // 只记录一次命中
        static bool _hitLogged;

        static MethodBase TargetMethod()
        {
            // 同名公开静态重载，按两个参数定位
            var type = AccessTools.TypeByName("InputManager") ?? AccessTools.TypeByName("Game.InputManager");
            if (type == null)
            {
                return null;
            }

            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            {
                if (method.Name == "IsPadTrigger" && method.GetParameters().Length == 2)
                {
                    return method;
                }
            }

            return null;
        }

        // 同样用 __args 按位屏蔽
        static bool Prefix(object[] __args, ref bool __result)
        {
            if (!CursorGuard.AnyPanelOpen || __args == null || __args.Length == 0)
            {
                return true;
            }

            long value;
            try
            {
                value = Convert.ToInt64(__args[0]);
            }
            catch
            {
                return true;
            }

            var masked = (value & 16777216L) != 0
                || (value & 9007199254740992L) != 0
                || (value & 4096L) != 0;
            if (!masked)
            {
                return true;
            }

            __result = false;

            if (!_hitLogged)
            {
                _hitLogged = true;
                Plugin.Logger?.LogInfo("[esc] 拦截命中：InputManager.IsPadTrigger(Cancel/System/Pause)（面板打开期间已屏蔽）");
            }

            return false;
        }
    }

    // UI 兜底一：系统菜单真正弹出的入口，面板打开时直接不打开
    [HarmonyPatch]
    internal static class SystemMenuOpenPatch
    {
        // 只记录一次命中
        static bool _hitLogged;

        static MethodBase TargetMethod()
        {
            // SystemMenu.Open(Pages, Modes, bool)：Page 枚举类型不必显式指定
            var type = AccessTools.TypeByName("Game.indicator.SystemMenu");
            return type == null ? null : AccessTools.Method(type, "Open");
        }

        static bool Prefix()
        {
            if (!CursorGuard.AnyPanelOpen)
            {
                return true;
            }

            if (!_hitLogged)
            {
                _hitLogged = true;
                Plugin.Logger?.LogInfo("[esc] 拦截命中：SystemMenu.Open（面板打开期间已阻止系统菜单）");
            }

            return false;
        }
    }

    // UI 兜底二：点击/按键请求系统菜单的入口
    [HarmonyPatch]
    internal static class MenuOpenSystemPatch
    {
        // 只记录一次命中
        static bool _hitLogged;

        static MethodBase TargetMethod()
        {
            // Menu.OnClick_SystemMenu() 是系统菜单的统一入口
            var type = AccessTools.TypeByName("Game.indicator.Menu");
            return type == null ? null : AccessTools.Method(type, "OnClick_SystemMenu");
        }

        static bool Prefix()
        {
            if (!CursorGuard.AnyPanelOpen)
            {
                return true;
            }

            if (!_hitLogged)
            {
                _hitLogged = true;
                Plugin.Logger?.LogInfo("[esc] 拦截命中：Menu.OnClick_SystemMenu（面板打开期间已阻止系统菜单）");
            }

            return false;
        }
    }

    // 双重保险：面板打开时直接跳过摄像机的鼠标更新
    [HarmonyPatch]
    internal static class SceneCameraMousePatch
    {
        static MethodBase TargetMethod()
        {
            var type = AccessTools.TypeByName("SceneCameraController");
            return type == null ? null : AccessTools.Method(type, "UpdateMouse");
        }

        // 返回 false 跳过原方法
        static bool Prefix()
        {
            return !CursorGuard.AnyPanelOpen;
        }
    }
}
