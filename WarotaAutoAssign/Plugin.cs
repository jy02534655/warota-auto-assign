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
        public const string VersionText = "0.3.0";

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
            ClassInjector.RegisterTypeInIl2Cpp<RemoteBoxPanel>();

            // 安装光标守卫补丁：面板打开时不让游戏把鼠标藏起来
            CursorGuard.Init();

            // 创建常驻对象，挂上面板脚本
            var go = new GameObject("WarotaAutoAssign");
            // 隐藏对象，避免出现在层级面板/被场景切换清除
            go.hideFlags = HideFlags.HideAndDontSave;
            // 跨场景常驻
            UnityEngine.Object.DontDestroyOnLoad(go);
            // 挂载自动分配面板（岗位推荐 / 村民帽子 / 村民装备）
            go.AddComponent<AutoAssignPanel>();
            // 挂载远程开箱：F9 直接呼出游戏原生箱子界面，并在顶部浮动切换条
            go.AddComponent<RemoteBoxPanel>();

            Log.LogInfo("[WarotaAutoAssign] 加载完成，按 " + Settings.Hotkey + " 打开岗位自动推荐面板，按 "
                + Settings.ContainerHotkey + " 远程打开随机储物箱");
        }

        // 检查面板热键配置：无法解析时返回提示文本
        static string CheckHotkeys()
        {
            if (!Enum.TryParse(Settings.Hotkey, true, out KeyCode autoKey))
            {
                // 解析失败时保留原配置，让玩家看到需要改哪一项
                var message = "快捷键配置无法识别：Hotkey=" + Settings.Hotkey
                    + "；请在 rules.json 里改成 KeyCode 名称（如 F10）后重启";
                Logger?.LogWarning("[WarotaAutoAssign] " + message);
                return message;
            }

            return null;
        }
    }
}

