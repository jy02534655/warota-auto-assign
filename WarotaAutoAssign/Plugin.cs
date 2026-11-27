using System;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;
using WarotaAutoAssign.Core;
using WarotaAutoAssign.UI;

namespace WarotaAutoAssign
{
    // 插件入口：BepInEx 6 IL2CPP 的 BasePlugin
    [BepInPlugin(Guid, DisplayName, VersionText)]
    public class Plugin : BasePlugin
    {
        // 插件唯一标识
        public const string Guid = "warota.autoassign";
        // 会在 BepInEx 日志和控制台里显示的名字
        public const string DisplayName = "Warota Auto Assign";
        // 版本号
        public const string VersionText = "0.2.0";

        // 全局日志句柄，供其它类使用
        internal static ManualLogSource Logger;

        // 全局规则表（从 BepInEx/config 下的 json 读取）
        internal static RuleConfig Settings;

        // 快捷键配置冲突提示（空表示没有冲突）
        internal static string HotkeyConflictMessage;

        public override void Load()
        {
            // 保存日志句柄
            Logger = Log;
            Log.LogInfo("[WarotaAutoAssign] 开始加载");

            // 读取规则配置；文件不存在时会写出一份带注释说明的默认表
            Settings = RuleConfig.Load();
            Log.LogInfo("[WarotaAutoAssign] 规则条目数 = " + (Settings.Rules == null ? 0 : Settings.Rules.Count) + "，快捷键 = " + Settings.Hotkey);

            // 快捷键冲突不再静默回退，改为在面板顶部提示玩家改配置
            HotkeyConflictMessage = CheckHotkeys();

            // 注册我们自己的 MonoBehaviour 类型到 il2cpp 域
            ClassInjector.RegisterTypeInIl2Cpp<AutoAssignPanel>();
            ClassInjector.RegisterTypeInIl2Cpp<ContainerPanel>();

            // 安装光标守卫补丁：面板打开时不让游戏把鼠标藏起来
            CursorGuard.Init();

            // 换帽探针会 patch IL2CPP 原生方法，默认关闭；只在诊断配置显式开启时才安装
            if (Settings.EnableHatProbe)
            {
                HatProbe.Install();
            }
            else
            {
                Log.LogInfo("[hatprobe] 未启用（rules.json 里 EnableHatProbe=false），避免补丁原生方法导致崩溃");
            }

            // 创建常驻对象，挂上面板脚本
            var go = new GameObject("WarotaAutoAssign");
            // 隐藏对象，避免出现在层级面板/被场景切换清除
            go.hideFlags = HideFlags.HideAndDontSave;
            // 跨场景常驻
            UnityEngine.Object.DontDestroyOnLoad(go);
            // 挂载自动分配面板
            go.AddComponent<AutoAssignPanel>();
            // 挂载全图容器总览面板
            go.AddComponent<ContainerPanel>();

            Log.LogInfo("[WarotaAutoAssign] 加载完成，按 " + Settings.Hotkey + " 打开自动分配面板，按 " + Settings.ContainerHotkey + " 打开容器总览");
        }

        // 检查两个热键配置：冲突或无法解析时返回提示文本
        static string CheckHotkeys()
        {
            var autoOk = Enum.TryParse(Settings.Hotkey, true, out KeyCode autoKey);
            var containerOk = Enum.TryParse(Settings.ContainerHotkey, true, out KeyCode containerKey);

            if (!autoOk || !containerOk)
            {
                // 解析失败时保留原配置，让玩家看到需要改哪一项
                var message = "快捷键配置无法识别：Hotkey=" + Settings.Hotkey + "，ContainerHotkey=" + Settings.ContainerHotkey
                    + "；请在 rules.json 里改成 KeyCode 名称（如 F10 / F9）后重启";
                Logger?.LogWarning("[WarotaAutoAssign] " + message);
                return message;
            }

            if (autoKey == containerKey)
            {
                // 不再静默回退，两个面板会同时响应，必须让玩家自己改
                var message = "快捷键冲突：Hotkey 与 ContainerHotkey 都是 " + Settings.Hotkey
                    + "；请在 rules.json 里改成不同的按键后重启";
                Logger?.LogWarning("[WarotaAutoAssign] " + message);
                return message;
            }

            return null;
        }
    }
}

