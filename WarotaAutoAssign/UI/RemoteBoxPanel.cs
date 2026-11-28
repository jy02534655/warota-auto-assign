using System;
using System.Collections.Generic;
using UnityEngine;
using WarotaAutoAssign.Core;

namespace WarotaAutoAssign.UI
{
    // F9 远程开箱：直接把游戏原生储物箱界面呼出来，不再显示插件自己的容器面板
    // 界面最上方浮动「◀ 箱名 ▶」，点击切换当前场景内的其它储物箱
    // 注意：Unity 6000 IL2CPP 剥离了 GUILayout，这里只用 GUI.Label/GUI.Button + 手动 Rect
    public class RemoteBoxPanel : MonoBehaviour
    {
        // 快捷键
        KeyCode _hotkey = KeyCode.F9;

        // 当前场景储物箱列表
        readonly List<ContainerRef> _boxes = new List<ContainerRef>();

        // 当前箱子在列表中的下标
        int _index;

        // 浮动条是否显示
        bool _visible;

        // 最近一次打开时间，用于给游戏菜单留初始化时间
        float _openedAt;

        // 切换后的读回校验：目标下标 + 校验时间
        int _verifyIndex = -1;
        float _verifyAt;

        // 错误提示与过期时间
        string _error = string.Empty;
        float _errorUntil;

        // 当前箱子的显示标识（开箱/切换时计算一次，避免每帧扫描场景对象）
        string _label = string.Empty;

        // 样式
        GUIStyle _labelStyle;
        GUIStyle _buttonStyle;
        GUIStyle _boxStyle;

        // 挂载日志
        void Awake()
        {
            Plugin.Logger?.LogInfo("[ui] RemoteBoxPanel 已挂载");
        }

        // 解析快捷键
        void Start()
        {
            var configured = Plugin.Settings.ContainerHotkey;
            if (!Enum.TryParse(configured, true, out _hotkey))
            {
                _hotkey = KeyCode.F9;
                Plugin.Logger?.LogWarning("[ui] 远程开箱快捷键解析失败，临时使用 F9（请修改 rules.json）");
            }
        }

        // 每帧检测快捷键与界面状态
        void Update()
        {
            try
            {
                if (Input.GetKeyDown(_hotkey))
                {
                    OnHotkey();
                }

                // 快捷页面显示时按 F6：把当前箱子/菜单/物品概况写入日志
                if (_visible && Input.GetKeyDown(KeyCode.F6))
                {
                    DumpDiagnostics();
                }

                // 箱子界面打开时，方向键左右切换箱子（← 上一个，→ 下一个）
                if (_visible)
                {
                    if (Input.GetKeyDown(KeyCode.LeftArrow) || GamepadDirectionPressed(true))
                    {
                        Switch(-1);
                    }
                    else if (Input.GetKeyDown(KeyCode.RightArrow) || GamepadDirectionPressed(false))
                    {
                        Switch(1);
                    }
                }

                // 读回校验：游戏可能忽略第二次 Open，超时后按实际箱子校正名称
                if (_verifyIndex >= 0 && Time.unscaledTime >= _verifyAt)
                {
                    VerifyOpen();
                }

                // 箱子界面关闭后自动收起浮动条
                if (_visible && Time.unscaledTime - _openedAt > 0.6f && !ContainerMenuService.IsMenuVisible())
                {
                    _visible = false;
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[ui] 远程开箱按键处理失败: " + ex.Message);
            }
        }

        // F9：随机打开当前场景的一个储物箱
        void OnHotkey()
        {
            if (ContainerMenuService.IsMenuVisible())
            {
                return;
            }

            _boxes.Clear();
            _boxes.AddRange(ContainerMenuService.ListCurrentFieldBoxes());
            if (_boxes.Count == 0)
            {
                Plugin.Logger?.LogWarning("[container] 当前场景没有可远程打开的储物箱");
                return;
            }

            _index = UnityEngine.Random.Range(0, _boxes.Count);
            OpenCurrent(true);
        }

        // 手柄方向左右：只认十字键，左摇杆不参与切换
        static bool GamepadDirectionPressed(bool left)
        {
            return PollGamepadControl(left ? "DPadLeft" : "DPadRight");
        }

        // 轮询所有 InControl 设备的指定控制项是否在本帧按下
        static bool PollGamepadControl(string controlName)
        {
            try
            {
                var managerType = GameReflect.FindType("InControl.InputManager");
                if (managerType == null)
                {
                    return false;
                }

                var devices = GameReflect.ReadStatic(managerType, "ActiveDevices", "activeDevices", "Devices", "devices");
                foreach (var device in GameReflect.Enumerate(devices))
                {
                    if (device == null)
                    {
                        continue;
                    }

                    var control = GameReflect.Read(device, controlName);
                    if (control == null)
                    {
                        continue;
                    }

                    var pressed = GameReflect.Read(control, "WasPressed", "wasPressed");
                    if (pressed != null && Convert.ToBoolean(pressed))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // 无手柄或 InControl 未初始化时忽略
            }

            return false;
        }

        // F6 诊断：输出当前菜单状态、主角世界、以及每个箱子的坐标与占用
        void DumpDiagnostics()
        {
            try
            {
                Plugin.Logger?.LogInfo("[boxdbg] ===== 快捷箱子诊断 =====");
                Plugin.Logger?.LogInfo("[boxdbg] 当前 " + _label + "  位置=" + (_index + 1) + "/" + _boxes.Count
                    + "  浮动条=" + _visible);
                Plugin.Logger?.LogInfo("[boxdbg] 菜单 " + ContainerMenuService.DescribeMenuState()
                    + "  主角世界=" + ContainerMenuService.PlayerWorldId());

                for (var i = 0; i < _boxes.Count; i++)
                {
                    var box = _boxes[i];
                    var snapshot = ContainerInventory.Read(box);
                    var first = snapshot.Stacks.Count > 0
                        ? snapshot.Stacks[0].Name + " x" + snapshot.Stacks[0].Num
                        : "空";
                    Plugin.Logger?.LogInfo("[boxdbg] [" + i + "] 箱#" + (box.BoxIndex + 1) + " " + box.Position
                        + " 世界=" + box.WorldId + " 格=" + snapshot.UsedSlots + "/" + snapshot.SlotCount
                        + " 首项=" + first + (i == _index ? "  <=当前" : ""));
                }

                Plugin.Logger?.LogInfo("[boxdbg] ===== 结束 =====");
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[boxdbg] 诊断失败：" + ex.Message);
            }
        }

        // 切换方向：-1 上一个，+1 下一个，循环
        void Switch(int direction)
        {
            if (_boxes.Count == 0)
            {
                return;
            }

            var previous = _index;
            _index = (_index + direction + _boxes.Count) % _boxes.Count;
            if (!OpenCurrent(false))
            {
                _index = previous;
            }
        }

        // 打开当前下标对应的箱子，返回是否请求成功
        bool OpenCurrent(bool initial)
        {
            var box = _boxes[_index];
            var error = ContainerMenuService.TryOpen(box);
            if (!string.IsNullOrEmpty(error))
            {
                _error = error;
                _errorUntil = Time.unscaledTime + 5f;
                Plugin.Logger?.LogWarning("[container] 远程打开失败：" + error);
                return false;
            }

            _error = string.Empty;
            _visible = true;
            _openedAt = Time.unscaledTime;
            _label = ContainerMenuService.Describe(box);
            Plugin.Logger?.LogInfo("[container] 当前箱子：" + _label);
            _verifyIndex = box.BoxIndex;
            _verifyAt = Time.unscaledTime + (initial ? 0.6f : 0.35f);
            return true;
        }

        // 读回游戏实际打开的箱子下标，校正浮动条显示
        void VerifyOpen()
        {
            _verifyIndex = -1;

            var menu = ContainerMenuService.GetOpenMenu();
            if (menu == null)
            {
                return;
            }

            var actual = ReadInt(menu, "currentStorageBoxIdx");
            if (actual < 0)
            {
                return;
            }

            // 游戏忽略了切换请求时，把名称退回实际箱子
            for (var i = 0; i < _boxes.Count; i++)
            {
                if (_boxes[i].BoxIndex == actual)
                {
                    if (i != _index)
                    {
                        _index = i;
                        _label = ContainerMenuService.Describe(_boxes[i]);
                        _error = "游戏未切换箱子，已回到当前界面";
                        _errorUntil = Time.unscaledTime + 3f;
                    }

                    return;
                }
            }
        }

        // 浮动切换条
        void OnGUI()
        {
            if (!_visible)
            {
                return;
            }

            EnsureStyles();

            var scale = Mathf.Clamp(Screen.height / 1080f, 0.8f, 2.2f);
            var width = Mathf.Min(520f * scale, Screen.width - 20f);
            var height = 46f * scale;
            var x = (Screen.width - width) * 0.5f;
            var y = 8f * scale;
            var barRect = new Rect(x, y, width, height);

            // IL2CPP 剥离了 GUIContent.none 字段，必须走字符串重载
            GUI.Box(barRect, string.Empty, _boxStyle);

            var buttonWidth = 46f * scale;
            var padding = 4f * scale;

            if (GUI.Button(new Rect(x + padding, y + padding, buttonWidth, height - padding * 2f), "◀", _buttonStyle))
            {
                Switch(-1);
            }

            if (GUI.Button(new Rect(x + width - padding - buttonWidth, y + padding, buttonWidth, height - padding * 2f), "▶", _buttonStyle))
            {
                Switch(1);
            }

            // 箱子标识：序号 + 坐标，开箱时已算好
            var text = _errorUntil > Time.unscaledTime && !string.IsNullOrEmpty(_error)
                ? _error
                : _label;
            GUI.Label(new Rect(x + buttonWidth + padding * 2f, y, width - buttonWidth * 2f - padding * 4f, height), text, _labelStyle);
        }

        // 延迟创建样式
        void EnsureStyles()
        {
            if (_labelStyle != null)
            {
                return;
            }

            var scale = Mathf.Clamp(Screen.height / 1080f, 0.8f, 2.2f);

            _labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = Mathf.RoundToInt(19f * scale),
                alignment = TextAnchor.MiddleCenter,
                clipping = TextClipping.Clip
            };
            _labelStyle.normal.textColor = Color.white;

            _buttonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = Mathf.RoundToInt(18f * scale)
            };

            _boxStyle = new GUIStyle(GUI.skin.box);
        }

        // 读 int 属性
        static int ReadInt(object target, params string[] names)
        {
            var value = GameReflect.Read(target, names);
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
}
