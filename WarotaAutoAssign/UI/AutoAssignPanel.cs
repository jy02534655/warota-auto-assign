using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using WarotaAutoAssign.Core;

namespace WarotaAutoAssign.UI
{
    // 自动分配面板（F10）
    // 页签一：岗位视角（岗位 → 村民 → 换帽）
    // 页签二：村民帽子（锁定管理）
    // Unity 6000 IL2CPP 剥离了几乎所有 GUILayout 方法
    // 本面板只用 GUI.Label/GUI.Button + 手动 Rect 坐标
    public class AutoAssignPanel : MonoBehaviour
    {
        // 面板是否可见
        bool _visible;

        // 是否已经扫描过
        bool _scanned;

        // 当前数据板（岗位 + 村民 + 仲裁结果）
        // 岗位板：先给一个空实例，保证延迟扫描前也能绘制面板骨架
        JobBoard _board = new JobBoard();

        // 状态栏文本
        string _status = "按 F10 打开面板";

        // 当前页签：0 岗位视角，1 村民帽子
        int _tab;

        // 岗位表当前排序列，-1 表示默认顺序（规则 + 地址）
        int _sortColumn = -1;

        // 当前排序列是否降序
        bool _sortDesc;

        // 当前展开下拉的岗位索引，-1 表示没有
        int _openRow = -1;

        // 下拉列表的滚动起点
        float _dropScroll;

        // 岗位列表滚动位置
        Vector2 _scroll;

        // 村民页滚动位置
        Vector2 _villagerScroll;

        // 村民页排序列，-1 表示按名字默认顺序
        int _vSortColumn = -1;

        // 村民页排序列是否降序
        bool _vSortDesc;

        // 村民页打开中的换帽下拉行号，-1 表示没有
        int _vHatRow = -1;

        // 村民页打开中的换岗下拉行号，-1 表示没有
        int _vJobRow = -1;

        // 村民页下拉滚动位置
        float _vDropScroll;

        // 村民页下拉面板矩形（用于点击外部关闭）
        Rect _vDropRectGui;

        // 村民页换帽/换岗按钮矩形（用于点击外部关闭与锚定）
        Rect _vHatRectGui;
        Rect _vJobRectGui;

        // 村民帽子页是否显示旧的帽子库存/缺口清单
        bool _showHatInventory;

        // 村民装备只读快照
        List<VillagerWardrobe> _wardrobes = new List<VillagerWardrobe>();

        // 村民装备页滚动位置
        Vector2 _wardrobeScroll;

        // 解析后的快捷键
        KeyCode _hotkey = KeyCode.F10;

        // 批量预检计划与二次确认截止时间
        BatchPlan _batchPlan;
        // 单行跨岗调动的二次确认
        string _confirmKey;
        float _confirmUntil;

        // 装备缺口规划缓存（村民页底部摘要用）
        EquipmentPlan _equipPlan;

        // 下次重算装备缺口的时间（节流，避免每帧反射）
        float _equipNextCalc;

        // 一键穿装备的二次确认截止时间
        float _equipArmUntil;

        // 待执行的装备计划：确认后只执行这一份，保证“预览”与“实际”同源
        EquipmentPlan _equipPendingPlan;

        // 服装推荐计划：推荐列、属性变化列与一键穿服装共用
        WardrobePlan _wardrobePlan;

        // 待执行的服装计划：确认后只执行这一份
        WardrobePlan _wardrobePendingPlan;

        // 一键穿服装的二次确认截止时间
        float _wardrobeArmUntil;

        // 装备列表滚动位置
        float _equipScroll;

        // 派工成功后的延迟复核：游戏可能先写地址、稍后才撤销
        sealed class PendingVerify
        {
            public JobSlot Slot;
            public VillagerSnapshot Snap;
            public string TargetKey;
            public int StartFrame;
            public int NextCheckFrame;
        }

        readonly List<PendingVerify> _pendingVerifies = new List<PendingVerify>();

        float _batchArmedUntil;

        // 自定义大字体样式
        GUIStyle _labelStyle;
        GUIStyle _wrapStyle;
        GUIStyle _buttonStyle;
        GUIStyle _boxStyle;
        GUIStyle _warnStyle;
        GUIStyle _dropItemStyle;

        // 表头排序按钮样式
        GUIStyle _headerStyle;

        // 行内小字：容量假设、帽型不可靠等提示
        GUIStyle _smallStyle;
        GUIStyle _attrStyle;

        // 村民页单行特性：支持富文本分色，但不换行
        GUIStyle _attrInlineStyle;

        // 表格单元格通用换行样式（普通 / 小字）
        GUIStyle _cellWrapStyle;
        GUIStyle _cellWrapSmallStyle;

        // 下拉悬停高亮底板
        Texture2D _hoverBg;

        // 界面整体缩放系数（按屏幕高度自适应）
        float _uiScale = 1.25f;

        // 下拉菜单与底板的纯色背景
        Texture2D _menuBg;

        // 鼠标悬停时的完整说明
        string _hoverTip;

        // 下拉与选择按钮的屏幕矩形（用于点击外部关闭）
        Rect _dropRectGui;

        // 下拉锚定的选择按钮矩形（每帧按行当前位置重算）
        Rect _pickRectGui;

        // 本帧是否画出了下拉所在的岗位行
        bool _openRowVisible;

        // 本帧是否点击了某个岗位的“村民”按钮（用于避免随后被外部点击关闭逻辑误关）
        bool _pickClickedThisPass;

        // 是否保存了原来的鼠标状态
        bool _cursorSaved;
        bool _prevCursorVisible;
        CursorLockMode _prevCursorLock;

        // 列宽（设计分辨率下的数值）
        const float ColName = 150f;
        const float ColHat = 110f;
        const float ColCurrent = 146f;
        const float ColCurAttr = 330f;
        const float ColPick = 260f;
        const float ColAttr = 300f;
        const float ColResult = 60f;
        const float ColAction = 90f;

        // 行高
        const float RowHeight = 40f;

        // 写入类名到日志，确认注入类型工作正常
        void Awake()
        {
            Plugin.Logger?.LogInfo("[ui] AutoAssignPanel 已挂载");
        }

        // 初始化快捷键
        void Start()
        {
            if (!Enum.TryParse(Plugin.Settings.Hotkey, true, out _hotkey))
            {
                _hotkey = KeyCode.F10;
                Plugin.Logger?.LogWarning("[ui] 快捷键解析失败，临时使用 F10（请修改 rules.json）");
            }
        }

        // 上一帧 ESC 是否处于按下状态：GetKeyDown 已被 GameEscapePatch 屏蔽，改用 GetKey 做边沿检测
        bool _escHeldLastFrame;

        // 每帧检测快捷键
        void Update()
        {
            try
            {
                // 不依赖被补丁屏蔽的 GetKeyDown，自己用 GetKey 计算“本帧刚按下”
                var escHeld = Input.GetKey(KeyCode.Escape);
                var escPressed = escHeld && !_escHeldLastFrame;
                _escHeldLastFrame = escHeld;

                // 复核已显示成功的派工是否被游戏撤销
                TickPendingVerification();
                // 到点执行延迟扫描，避免在 Toggle 里同步阻塞导致面板出不来
                if (_visible && _scanAtFrame >= 0 && Time.frameCount >= _scanAtFrame)
                {
                    _scanAtFrame = -1;
                    Refresh();
                }

                // F10 切换面板
                if (Input.GetKeyDown(_hotkey))
                {
                    Toggle();
                }

                // 全局 F6 诊断：不要求面板打开
                if (Input.GetKeyDown(KeyCode.F6))
                {
                    VillagerScanner.RunDiagnostics();
                    ContainerScanner.RunDiagnostics();
                    DumpDimensions();
                    // E1–E5 只读诊断：工作状态、商店存档字段、村庄列表、SceneManager 静态成员
                    DiagnosticsProbe.RunAll();
                    // 村民装备只读探针：4 项待实测数据一并输出
                    WardrobeScanner.RunProbe(_wardrobes);
                    _status = "诊断已写入日志";
                }

                // F8 导出全量快照：村民、岗位、推荐结果、装备缺口
                if (Input.GetKeyDown(KeyCode.F8))
                {
                    if (_board == null || _board.Villagers.Count == 0)
                    {
                        _status = "请先按 F5 刷新数据，再按 F8 导出快照";
                    }
                    else
                    {
                        var exportPath = SnapshotExporter.Export(_board, Plugin.Settings);
                        _status = string.IsNullOrEmpty(exportPath)
                            ? "导出失败，详见 BepInEx 日志"
                            : "快照已导出：" + exportPath;
                    }
                }

                // 面板打开时的额外快捷键
                if (_visible && escPressed)
                {
                    // 关闭面板的这一帧把 ESC 彻底吞掉，避免同时打开游戏退出界面
                    CursorGuard.SwallowEscapeFrame = Time.frameCount;
                    Plugin.Logger?.LogInfo("[ui] ESC 关闭自动分配面板");
                    Toggle();
                }

                if (_visible && Input.GetKeyDown(KeyCode.F5))
                {
                    Refresh();
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[ui] 读取按键失败: " + ex.Message);
            }
        }

        // 打开/关闭面板
        void Toggle()
        {
            _visible = !_visible;

            // 通知光标守卫当前面板状态
            CursorGuard.AutoPanelVisible = _visible;

            if (_visible)
            {
                // 显示鼠标光标
                if (!_cursorSaved)
                {
                    _prevCursorVisible = Cursor.visible;
                    _prevCursorLock = Cursor.lockState;
                    _cursorSaved = true;
                }
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;

                // 先让面板立即画出来，扫描推迟到下一帧（IL2CPP 剥了 StartCoroutine，不能用协程）
                _scanAtFrame = Time.frameCount + 1;
                Plugin.Logger?.LogInfo("[ui] F10 打开面板，下一帧开始扫描");
            }
            else
            {
                Plugin.Logger?.LogInfo("[ui] F10 关闭面板");

                // 恢复鼠标状态
                if (_cursorSaved)
                {
                    Cursor.visible = _prevCursorVisible;
                    Cursor.lockState = _prevCursorLock;
                    _cursorSaved = false;
                }
            }

            _openRow = -1;
            _vHatRow = -1;
            _vJobRow = -1;
            _batchPlan = null;
            _batchArmedUntil = 0f;
            _equipPendingPlan = null;
            _equipArmUntil = 0f;
        }

        // 打开后延迟一帧再扫描：先出面板骨架，再执行阻塞扫描
        int _scanAtFrame = -1;

        // F6：输出六维表与 Combat 数值分布（P0 只读诊断）
        void DumpDimensions()
        {
            try
            {
                var k = _board.KContext ?? DimensionScorer.BuildK(Plugin.Settings);
                DimensionScorer.Dump(Plugin.Settings, _board.Villagers, k);
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[dim] 六维诊断输出失败：" + ex.Message);
            }
        }

        // 派工成功后登记延迟复核：游戏可能先写地址、随后撤销
        void QueueVerification(JobSlot slot, VillagerSnapshot snap)
        {
            _pendingVerifies.Add(new PendingVerify
            {
                Slot = slot,
                Snap = snap,
                TargetKey = slot.Key,
                StartFrame = Time.frameCount,
                NextCheckFrame = Time.frameCount + 2
            });
        }

        // 每帧检查待复核的派工：只记录，不修改快照/UI，也不调用任何游戏接口
        void TickPendingVerification()
        {
            if (_pendingVerifies.Count == 0)
            {
                return;
            }

            if (!_verifyDowngradeLogged)
            {
                _verifyDowngradeLogged = true;
                Plugin.Logger?.LogInfo("[verify] 复核已降级为只记录：不修改快照/UI，不调用任何游戏写接口");
            }

            for (var i = _pendingVerifies.Count - 1; i >= 0; i--)
            {
                var pending = _pendingVerifies[i];
                if (pending.Snap == null || pending.Snap.Instance == null)
                {
                    _pendingVerifies.RemoveAt(i);
                    continue;
                }

                var now = Time.frameCount;
                if (now < pending.NextCheckFrame)
                {
                    continue;
                }

                var currentKey = VillagerScanner.ReadWorkplaceKey(pending.Snap.Instance);
                var workType = VillagerScanner.ReadWorkType(pending.Snap.Instance);
                if (!string.Equals(currentKey, pending.TargetKey, StringComparison.OrdinalIgnoreCase))
                {
                    // 只记录异常，不回滚快照、不改行内“成功”标记
                    Plugin.Logger?.LogWarning("[verify] 复核异常（仅记录）：" + pending.Snap.Name
                        + " → " + pending.TargetKey + " | 当前=" + (currentKey ?? "无")
                        + " | workType=" + workType);
                    _pendingVerifies.RemoveAt(i);
                    continue;
                }

                if (now - pending.StartFrame >= 180)
                {
                    Plugin.Logger?.LogInfo("[verify] 复核完成（仅记录）：" + pending.Snap.Name
                        + " 仍在 " + pending.TargetKey + " | workType=" + workType);
                    _pendingVerifies.RemoveAt(i);
                    continue;
                }

                pending.NextCheckFrame = now + 30;
            }
        }

        // 复核降级提示只打印一次
        bool _verifyDowngradeLogged;

        // 重新扫描岗位与村民
        void Refresh()
        {
            try
            {
                // 全量刷新前清缓存，保证库存/建筑名是最新的
                VillagerScanner.InvalidateCaches();

                var refreshWatch = System.Diagnostics.Stopwatch.StartNew();
                _board = JobBoard.Scan(Plugin.Settings);
                Plugin.Logger?.LogInfo("[perf] 刷新总耗时 " + refreshWatch.ElapsedMilliseconds + "ms");
                _scanned = true;

                // 刷新后按当前排序列重排（默认顺序时为无操作）
                ApplySort();
                ApplyVillagerSort();

                // 装备只读快照也一起重建，保证切到装备页看到的是最新数据
                WardrobeScanner.InvalidateCache();
                _wardrobes = WardrobeScanner.Scan(_board.Villagers);
                _openRow = -1;
                _vHatRow = -1;
                _vJobRow = -1;
                _dropScroll = 0f;
                _scroll = Vector2.zero;
                _villagerScroll = Vector2.zero;
                _batchPlan = null;
                _batchArmedUntil = 0f;
                _equipPendingPlan = null;
                _equipArmUntil = 0f;
                _wardrobePlan = null;
                _wardrobePendingPlan = null;
                _wardrobeArmUntil = 0f;

                var internalCount = _board.Slots.Count(s => s.InternalOccupied);
                _status = "岗位 " + _board.Slots.Count + " 个（可分配 " + _board.AssignableCount + " 个"
                    + (_board.UnmatchedCount > 0 ? "，未匹配规则 " + _board.UnmatchedCount + " 个" : "")
                    + "）· 村民 " + _board.Villagers.Count + " 人"
                    + (internalCount > 0 ? " · 内部残留占用 " + internalCount + " 个（建议拆除重建）" : "")
                    + (_board.PickCleanupCount > 0 ? " · 已清理失效手选 " + _board.PickCleanupCount + " 条" : "")
                    + " | F5刷新 F6诊断 F8导出快照";
            }
            catch (Exception ex)
            {
                _board = null;
                _status = "扫描失败：" + ex.Message;
                Plugin.Logger?.LogError("[ui] 扫描失败: " + ex);
            }
        }

        // 初始化样式
        void EnsureStyles()
        {
            if (_labelStyle == null)
            {
                _labelStyle = new GUIStyle(GUI.skin.label);
                _labelStyle.normal.textColor = Color.white;

                _buttonStyle = new GUIStyle(GUI.skin.button);
                _boxStyle = new GUIStyle(GUI.skin.box);

                // 下拉条目：左对齐、加内边距，避免长名字被两侧裁切
                _dropItemStyle = new GUIStyle(GUI.skin.button);
                _dropItemStyle.alignment = TextAnchor.MiddleLeft;
                _dropItemStyle.padding = new RectOffset(12, 12, 4, 4);

                // 表头：做成按钮，点击即按该列排序
                _headerStyle = new GUIStyle(GUI.skin.button);
                _headerStyle.alignment = TextAnchor.MiddleLeft;

                // 行内小字提示，用琥珀色区分于正文
                _smallStyle = new GUIStyle(GUI.skin.label);
                _smallStyle.normal.textColor = new Color(1f, 0.85f, 0.35f);

                // 特性列：支持富文本，用来高亮命中特性
                _attrStyle = new GUIStyle(GUI.skin.label);
                _attrStyle.normal.textColor = Color.white;
                _attrStyle.richText = true;

                // 村民页特性只占一行，富文本分色但关闭换行
                _attrInlineStyle = new GUIStyle(_labelStyle);
                _attrInlineStyle.richText = true;

                // 特性列自动换行，行高由 MeasureRowHeight 计算
                _attrStyle.wordWrap = true;
                _attrStyle.clipping = TextClipping.Clip;

                // 提示文本允许换行
                _wrapStyle = new GUIStyle(GUI.skin.label);
                _wrapStyle.normal.textColor = Color.white;
                _wrapStyle.wordWrap = true;
                _wrapStyle.clipping = TextClipping.Clip;

                // 配置冲突红字
                _warnStyle = new GUIStyle(GUI.skin.label);
                _warnStyle.normal.textColor = new Color(1f, 0.32f, 0.28f);
                _warnStyle.wordWrap = true;

                // 表格单元格通用样式：统一自动换行，行高由 MeasureWrappedHeight 计算
                _cellWrapStyle = new GUIStyle(GUI.skin.label);
                _cellWrapStyle.normal.textColor = Color.white;
                _cellWrapStyle.wordWrap = true;
                _cellWrapStyle.clipping = TextClipping.Clip;

                // 属性变化列的小字强调色
                _cellWrapSmallStyle = new GUIStyle(_cellWrapStyle);
                _cellWrapSmallStyle.normal.textColor = new Color(1f, 0.85f, 0.35f);
            }

            // 每次按当前缩放系数更新字号，换分辨率后也能生效
            _labelStyle.fontSize = Mathf.RoundToInt(16f * _uiScale);
            _buttonStyle.fontSize = Mathf.RoundToInt(16f * _uiScale);
            _dropItemStyle.fontSize = Mathf.RoundToInt(16f * _uiScale);
            _headerStyle.fontSize = Mathf.RoundToInt(15f * _uiScale);
            _attrStyle.fontSize = Mathf.RoundToInt(15f * _uiScale);
            // 村民页特性与正文同字号，避免复制样式后停留在皮肤默认小字
            _attrInlineStyle.fontSize = _labelStyle.fontSize;
            _boxStyle.fontSize = Mathf.RoundToInt(18f * _uiScale);
            _wrapStyle.fontSize = Mathf.RoundToInt(15f * _uiScale);
            _warnStyle.fontSize = Mathf.RoundToInt(15f * _uiScale);

            // 按钮文字强制白色，避免不同皮肤下对比度不足
            _buttonStyle.normal.textColor = Color.white;
            _buttonStyle.hover.textColor = Color.white;
            _buttonStyle.active.textColor = Color.white;
            _dropItemStyle.normal.textColor = Color.white;
            _dropItemStyle.hover.textColor = new Color(1f, 0.92f, 0.55f);
            _dropItemStyle.active.textColor = Color.white;
            _headerStyle.normal.textColor = Color.white;
            _headerStyle.hover.textColor = new Color(1f, 0.92f, 0.55f);
            _headerStyle.active.textColor = Color.white;
            _headerStyle.wordWrap = false;
            _headerStyle.clipping = TextClipping.Clip;

            // 下拉条目不使用皮肤背景，改由代码画不透明底板与悬停高亮
            _dropItemStyle.normal.background = null;
            _dropItemStyle.hover.background = null;
            _dropItemStyle.active.background = null;

            // 行内小字提示
            _smallStyle.fontSize = Mathf.RoundToInt(12f * _uiScale);

            // 表格换行样式与正文/小字保持同一字号
            _cellWrapStyle.fontSize = _labelStyle.fontSize;
            _cellWrapSmallStyle.fontSize = _smallStyle.fontSize;

            // 单行显示，超出部分裁剪
            _labelStyle.wordWrap = false;
            _labelStyle.clipping = TextClipping.Clip;
            _buttonStyle.wordWrap = false;
            _buttonStyle.clipping = TextClipping.Clip;
            _dropItemStyle.wordWrap = false;
            _dropItemStyle.clipping = TextClipping.Clip;
            // 特性列必须换行：行高由 MeasureRowHeight 按换行后的行数计算
            _attrStyle.wordWrap = true;
            _attrStyle.clipping = TextClipping.Clip;

            // 下拉菜单需要纯色背景，否则会透出后面的表格文字
            if (_menuBg == null)
            {
                _menuBg = new Texture2D(1, 1);
                _menuBg.SetPixel(0, 0, new Color(0.07f, 0.09f, 0.11f, 1f));
                _menuBg.Apply();
            }

            // 悬停高亮：比底板亮一档，保证选中项可辨认
            if (_hoverBg == null)
            {
                _hoverBg = new Texture2D(1, 1);
                _hoverBg.SetPixel(0, 0, new Color(0.20f, 0.26f, 0.32f, 1f));
                _hoverBg.Apply();
            }
        }

        // 按缩放系数换算矩形（布局按 1080p 设计坐标书写）
        Rect R(float x, float y, float w, float h)
        {
            return new Rect(x * _uiScale, y * _uiScale, w * _uiScale, h * _uiScale);
        }

        // 绘制面板
        void OnGUI()
        {
            if (!_visible)
            {
                return;
            }

            try
            {
                // 按屏幕高度自适应缩放：1080p 以上放大到 1.25~2.5 倍
                _uiScale = Mathf.Clamp(Screen.height / 1080f, 1.25f, 2.5f);

                // 每帧重置：供外部点击关闭逻辑判断本帧是否刚点了下拉按钮
                _pickClickedThisPass = false;

                EnsureStyles();

                // 每帧重置悬停提示
                _hoverTip = null;

                // 设计分辨率：所有布局仍按原数值书写
                var sw = Screen.width / _uiScale;
                var sh = Screen.height / _uiScale;

                // 面板尺寸
                var pw = Mathf.Min(sw - 40f, 1496f);
                var ph = Mathf.Min(sh - 40f, 860f);
                var px = (sw - pw) * 0.5f;
                var py = (sh - ph) * 0.5f;

                // 不透明底板，避免游戏世界文字透出来造成“重影”
                GUI.DrawTexture(R(px, py, pw, ph), _menuBg);
                GUI.Box(R(px, py, pw, ph), "岗位自动推荐（每行一个岗位）", _boxStyle);

                // 内容区域坐标
                var cx = px + 16f;
                var cy = py + 36f;
                var cw = pw - 32f;

                // 快捷键配置冲突：红字提示玩家改配置
                if (!string.IsNullOrEmpty(Plugin.HotkeyConflictMessage))
                {
                    GUI.Label(R(cx, cy, cw, 40f), "【警告】" + Plugin.HotkeyConflictMessage, _warnStyle);
                    cy += 40f;
                }

                // 页签：岗位视角 / 村民帽子 / 村民装备（装备页本轮为只读展示）
                var tabW = 150f;
                for (var i = 0; i < 3; i++)
                {
                    var title = i == 0 ? "岗位视角" : (i == 1 ? "村民帽子" : "村民装备");
                    var label = _tab == i ? "▣ " + title : title;
                    if (GUI.Button(R(cx + i * (tabW + 6f), cy, tabW, 32f), label, _buttonStyle))
                    {
                        SwitchTab(i);
                    }
                }

                cy += 40f;

                // 工具条
                if (GUI.Button(R(cx, cy, 90f, 34f), "刷新(F5)", _buttonStyle))
                {
                    Refresh();
                }

                if (GUI.Button(R(cx + 96f, cy, 90f, 34f), "诊断(F6)", _buttonStyle))
                {
                    VillagerScanner.RunDiagnostics();
                    DumpDimensions();
                    // E1–E5 只读诊断：工作状态、商店存档字段、村庄列表、SceneManager 静态成员
                    DiagnosticsProbe.RunAll();
                    // 村民装备只读探针
                    WardrobeScanner.RunProbe(_wardrobes);
                    _status = "诊断已写入日志";
                }

                // 撤销按钮：只撤销本插件写成功且未被手动改动的操作
                var undoLabel = UndoService.Count > 0 ? "撤销上一步(" + UndoService.Count + ")" : "撤销上一步";
                if (GUI.Button(R(cx + 192f, cy, 160f, 34f), undoLabel, _buttonStyle))
                {
                    // 撤销后全量刷新，保证面板与游戏状态一致
                    UndoService.TryUndo(Plugin.Settings, out var undoMessage);
                    Refresh();
                    _status = undoMessage;
                }

                // 全部撤销：仍按逆序、逐条做写前比对
                if (GUI.Button(R(cx + 358f, cy, 110f, 34f), "全部撤销", _buttonStyle))
                {
                    UndoService.TryUndoAll(Plugin.Settings, out var allMessage);
                    Refresh();
                    _status = allMessage;
                }

                // 批量按钮只出现在岗位页
                var batchX = cx + 474f;
                if (_tab == 0 && GUI.Button(R(batchX, cy, 210f, 34f), BatchButtonLabel(), _buttonStyle))
                {
                    OnBatchButton();
                }

                // 村民帽子页：帽子库存清单 + 一键穿帽子（穿戴链路保持原样）
                if (_tab == 1 && GUI.Button(R(cx + 474f, cy, 110f, 34f), _showHatInventory ? "返回村民" : "帽子库存", _buttonStyle))
                {
                    _showHatInventory = !_showHatInventory;
                    _villagerScroll = Vector2.zero;
                }

                if (_tab == 1 && GUI.Button(R(cx + 590f, cy, 170f, 34f), EquipButtonLabel(), _buttonStyle))
                {
                    OnEquipButton();
                }

                // 村民装备页：一键穿服装放在顶部，两段式（先预览再确认）
                if (_tab == 2 && GUI.Button(R(batchX, cy, 210f, 34f), WardrobeButtonLabel(), _buttonStyle))
                {
                    OnWardrobeButton();
                }

                // 显示全部：把商店这类只靠容量命中的生活设施也列出来
                var statusX = _tab == 0 ? batchX + 226f : (_tab == 1 ? cx + 766f : batchX + 226f);
                GUI.Label(R(statusX, cy, cw - (statusX - cx), 34f), _status, _labelStyle);

                cy += 44f;

                // 数据缺失：只显示明确提示，不画空表头
                if (_board == null)
                {
                    GUI.Label(R(cx, cy, cw, 40f), _scanned ? "数据为空，请按 F5 重新扫描" : "正在读取岗位与村民数据…", _labelStyle);
                    DrawFooter(py, ph, cx, cw);
                    return;
                }

                if (!string.IsNullOrEmpty(_board.MissingHint))
                {
                    GUI.Label(R(cx, cy, cw, 56f), _board.MissingHint, _wrapStyle);
                    cy += 64f;
                }

                if (_tab == 0)
                {
                    DrawJobPage(cx, cy, cw, py, ph);
                }
                else if (_tab == 1)
                {
                    if (_showHatInventory)
                    {
                        DrawEquipPage(cx, cy, cw, py, ph);
                    }
                    else
                    {
                        DrawVillagerPage(cx, cy, cw, py, ph);
                    }
                }
                else
                {
                    DrawWardrobePage(cx, cy, cw, py, ph);
                }

                // 操作栏先画，下拉最后画，保证浮层永远盖在操作栏之上
                DrawFooter(py, ph, cx, cw);

                // 下拉要最后画，避免被后续行或操作栏覆盖；锚点是该行选择按钮的当前屏幕矩形
                if (_tab == 0 && _openRow >= 0 && _openRow < _board.Slots.Count && _pickRectGui.width > 0f)
                {
                    DrawCandidateDropdown(_board.Slots[_openRow], _pickRectGui, cx + cw, cy, py + ph - 62f);
                }

                // 村民页的换帽 / 换岗下拉同样最后画
                if (_tab == 1)
                {
                    DrawVillagerDropdown(cx + cw, cy, py + ph - 62f);
                }

                // 下拉打开时点击面板其他区域：关闭下拉并消费这次点击
                // 但本帧刚点了某个岗位的“村民”按钮时不能关，否则切换下拉会被立刻关掉
                if (_openRow >= 0 && !_pickClickedThisPass && Event.current.type == EventType.MouseDown)
                {
                    var mouse = Event.current.mousePosition;
                    if (!_dropRectGui.Contains(mouse) && !_pickRectGui.Contains(mouse))
                    {
                        _openRow = -1;
                        Event.current.Use();
                        Plugin.Logger?.LogInfo("[drop] 外部点击关闭 mouse=" + mouse);
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogError("[ui] OnGUI 异常: " + ex);
            }
        }

        // 岗位页
        void DrawJobPage(float cx, float cy, float cw, float py, float ph)
        {
            // 列位置：推荐与选择合并在同一列
            var hatX = cx + ColName;
            var currentX = hatX + ColHat;
            var curAttrX = currentX + ColCurrent;
            var pickX = curAttrX + ColCurAttr;
            var attrX = pickX + ColPick;
            var resultX = attrX + ColAttr;

            // 有被折叠的生活设施时给一行明确入口，避免“本来该有的东西完全看不见”
            var headerY = cy;
            // R() 内部会乘 _uiScale，所以这里必须是设计坐标（28），不能再乘一次缩放
            var headerHeight = 28f;
            DrawSortHeader(cx, headerY, ColName, headerHeight, "岗位", 0);
            DrawSortHeader(hatX, headerY, ColHat, headerHeight, "岗位帽子", 1);
            DrawSortHeader(currentX, headerY, ColCurrent, headerHeight, "当前村民", 2);
            DrawSortHeader(curAttrX, headerY, ColCurAttr, headerHeight, "当前特性（★命中）", 3);
            DrawSortHeader(pickX, headerY, ColPick, headerHeight, "村民（推荐 / 选择）", 4);
            DrawSortHeader(attrX, headerY, ColAttr, headerHeight, "所选特性（★命中）", 5);
            DrawSortHeader(resultX, headerY, ColResult, headerHeight, "结果", 6);
            DrawSortHeader(cx + cw - ColAction, headerY, ColAction, headerHeight, "操作", 7);

            // 表头实际占用高度 + 间距（设计坐标，R() 会统一缩放）
            cy += headerHeight + 8f;

            // 行区域：底部按设计坐标预留操作条高度，避免最后一行压到按钮
            var footerReserve = 62f;
            var listBottom = py + ph - footerReserve;
            var totalRows = _board.Slots.Count;

            // 每行高度按特性列换行后的实际高度动态计算
            var rowHeights = new float[totalRows];
            var rowTops = new float[totalRows];
            var totalHeight = 0f;
            for (var i = 0; i < totalRows; i++)
            {
                rowHeights[i] = MeasureRowHeight(_board.Slots[i]);
                rowTops[i] = totalHeight;
                totalHeight += rowHeights[i];
            }

            var maxScroll = Mathf.Max(0f, totalHeight - (listBottom - cy));

            // 滚轮滚动岗位列表
            if (Event.current.type == EventType.ScrollWheel)
            {
                var listRect = R(cx, cy, cw, listBottom - cy);
                if (listRect.Contains(Event.current.mousePosition) && _openRow < 0)
                {
                    _scroll.y = Mathf.Clamp(_scroll.y + Event.current.delta.y * RowHeight, 0f, maxScroll);
                    Event.current.Use();
                }
            }

            _scroll.y = Mathf.Clamp(_scroll.y, 0f, maxScroll);

            // 找到第一个与视口相交的行
            var startRow = 0;
            while (startRow < totalRows && rowTops[startRow] + rowHeights[startRow] <= _scroll.y)
            {
                startRow++;
            }

            // 每帧先假设打开行不可见，画到它时再置 true
            _openRowVisible = false;

            for (var i = startRow; i < totalRows; i++)
            {
                var slot = _board.Slots[i];
                var ry = cy + rowTops[i] - _scroll.y;
                // 行顶越过视口上沿时不画：半行会压到固定表头上
                if (ry < cy)
                {
                    continue;
                }
                // 整行放不下时不画，避免半行压到表头或底部操作条
                if (ry >= listBottom || ry + rowHeights[i] > listBottom)
                {
                    break;
                }

                DrawJobRow(slot, i, cx, ry, cw, rowHeights[i], hatX, currentX, curAttrX, pickX, attrX, resultX);
            }

            // 打开的下拉所在行被滚出视野时收起，避免下拉停在旧位置
            if (_openRow >= 0 && !_openRowVisible)
            {
                _openRow = -1;
                _dropScroll = 0f;
            }

            if (totalRows == 0)
            {
                GUI.Label(R(cx, cy, cw, 34f), "当前场景没有可显示的岗位（已读到村民 " + _board.Villagers.Count + " 人）。", _labelStyle);
            }
        }

        // 表头排序按钮：点一次升序，再点同一列切换降序
        void DrawSortHeader(float x, float y, float w, float h, string title, int column)
        {
            var label = title;
            if (_sortColumn == column)
            {
                label += _sortDesc ? " ▼" : " ▲";
            }

            if (GUI.Button(R(x, y, w, h), label, _headerStyle))
            {
                if (_sortColumn == column)
                {
                    // 同一列再点一次：升序/降序互换
                    _sortDesc = !_sortDesc;
                }
                else
                {
                    // 换列：默认升序
                    _sortColumn = column;
                    _sortDesc = false;
                }

                // 重排后行号全变，收起下拉并回到顶部
                _openRow = -1;
                _scroll = Vector2.zero;
                ApplySort();
            }
        }

        // 按当前排序列重排岗位表；同值用 Key 兜底，保证顺序稳定
        void ApplySort()
        {
            if (_board == null || _sortColumn < 0)
            {
                return;
            }

            _board.Slots.Sort((a, b) =>
            {
                var result = CompareSortText(SortText(a, _sortColumn), SortText(b, _sortColumn));
                if (result == 0)
                {
                    result = string.Compare(a.Key, b.Key, StringComparison.Ordinal);
                }

                return _sortDesc ? -result : result;
            });
        }

        // 取某一列的排序文本
        string SortText(JobSlot slot, int column)
        {
            switch (column)
            {
                case 0:
                    return slot.Display ?? "";
                case 1:
                    return HatSortText(slot);
                case 2:
                    return CurrentText(slot);
                case 3:
                    return PlainText(CurrentAttributeText(slot));
                case 4:
                    return PickLabel(slot);
                case 5:
                    return PlainText(SelectedAttrText(slot));
                case 6:
                    return CompactMark(slot.WorkMark, "派") + " " + CompactMark(slot.HatMark, "帽");
                case 7:
                    return ActionSortText(slot);
                default:
                    return "";
            }
        }

        // 岗位帽子的排序文本：与行内显示保持一致
        string HatSortText(JobSlot slot)
        {
            if (slot.HatUnreliable && slot.Rule != null)
            {
                return "未绑定";
            }

            if (slot.Hat != null && slot.Hat.Source != HatSource.None)
            {
                return AssignService.HatLabel(slot.Hat.HatKey);
            }

            if (slot.Rule == null)
            {
                return "-";
            }

            var text = HatText(Plugin.Settings, slot.Rule);
            return string.IsNullOrEmpty(text) ? "未绑定" : text;
        }

        // 操作列的排序文本：与行内按钮文案保持一致
        string ActionSortText(JobSlot slot)
        {
            if (slot.Locked)
            {
                return "锁定";
            }

            if (slot.InternalOccupied)
            {
                return "需重建";
            }

            if (slot.GameWorkerNum > 0 && slot.Current.Count == 0)
            {
                return "解雇";
            }

            if (slot.Target != null)
            {
                return "分配";
            }

            return slot.RecommendedOccupied ? "手选" : "无";
        }

        // 文本比较：忽略大小写，空值排在最后
        static int CompareSortText(string a, string b)
        {
            var left = string.IsNullOrEmpty(a);
            var right = string.IsNullOrEmpty(b);
            if (left && right)
            {
                return 0;
            }

            if (left)
            {
                return 1;
            }

            if (right)
            {
                return -1;
            }

            return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        }

        // 去掉 <color> 等富文本标签，只留可见文字用于排序
        static string PlainText(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('<') < 0)
            {
                return text ?? "";
            }

            var builder = new System.Text.StringBuilder(text.Length);
            var inTag = false;
            foreach (var ch in text)
            {
                if (ch == '<')
                {
                    inTag = true;
                    continue;
                }

                if (ch == '>')
                {
                    inTag = false;
                    continue;
                }

                if (!inTag)
                {
                    builder.Append(ch);
                }
            }

            return builder.ToString();
        }

        // 绘制单个岗位行
        void DrawJobRow(JobSlot slot, int index, float cx, float ry, float cw, float height,
            float hatX, float currentX, float curAttrX, float pickX, float attrX, float resultX)
        {
            var config = Plugin.Settings;

            // 岗位名：只显示名字，未匹配规则的事实放在悬停提示里
            // 容量字段没读到时，在小字里明确写“容量假设=1”
            if (slot.CapacityAssumed)
            {
                GUI.Label(R(cx, ry + 1f, ColName, 22f), slot.Display, _labelStyle);
                GUI.Label(R(cx, ry + 21f, ColName, 16f), "容量假设=" + slot.Capacity, _smallStyle);
            }
            else
            {
                GUI.Label(R(cx, ry, ColName, RowHeight), slot.Display, _labelStyle);
            }

            // 岗位帽子：只显示帽子名，来源与锁定状态放到悬停提示里
            var hatText = slot.Rule == null ? "-" : HatText(config, slot.Rule);
            if (slot.Hat != null && slot.Hat.Source != HatSource.None)
            {
                hatText = AssignService.HatLabel(slot.Hat.HatKey);
            }

            // 帽型不可靠（渔业无映射、巡逻复用伐木帽）时不显示猜测的帽子名，安静地标“未绑定”
            var hatLabel = string.IsNullOrEmpty(hatText) ? "未绑定" : hatText;
            if (slot.HatUnreliable && slot.Rule != null)
            {
                GUI.Label(R(hatX, ry, ColHat, RowHeight), "未绑定", _labelStyle);
            }
            else
            {
                GUI.Label(R(hatX, ry, ColHat, RowHeight), hatLabel, _labelStyle);
            }

            // 当前占用者与匹配度
            GUI.Label(R(currentX, ry, ColCurrent, RowHeight), CurrentText(slot), _labelStyle);

            // 当前在岗村民的特性，命中岗位规则的加 ★（自动换行，行高随内容增长）
            GUI.Label(R(curAttrX, ry, ColCurAttr, height), CurrentAttributeText(slot), _attrStyle);

            // 推荐与选择合并：一格显示最终人选，点开就是完整候选列表
            // 下拉展开且鼠标在其上方时，不能让本行按钮抢走事件，否则下拉收不到点击
            var pickLabel = PickLabel(slot);
            var dropBlocked = DropBlocksMouse();
            if (dropBlocked)
            {
                GUI.Label(R(pickX, ry, ColPick - 8f, RowHeight), Text(pickLabel) + " ▾", _buttonStyle);
            }
            else if (GUI.Button(R(pickX, ry, ColPick - 8f, RowHeight), Text(pickLabel) + " ▾", _buttonStyle))
            {
                _openRow = _openRow == index ? -1 : index;
                _dropScroll = 0f;
                _pickClickedThisPass = true;

                // 候选完整性诊断：0 分村民也必须出现在下拉里，这里记录总数与 0 分人数
                if (_openRow == index)
                {
                    var allCandidates = _board.RankCandidates(slot);
                    var zeroCount = allCandidates.Count(v => _board.ScoreOf(v, slot) == 0);
                    Plugin.Logger?.LogInfo("[drop] 岗位 " + slot.Display + " 候选 " + allCandidates.Count
                        + " 人（0 分 " + zeroCount + " 人，含全部可读村民）");
                }

                Plugin.Logger?.LogInfo("[drop] 点击村民按钮 row=" + index + " → openRow=" + _openRow);
            }

            // 记录选择按钮位置，供下拉锚定与点击外部关闭判断
            if (_openRow == index)
            {
                _pickRectGui = R(pickX, ry, ColPick - 8f, RowHeight);
                _openRowVisible = true;
            }

            // 所选村民的特性，命中的高亮显示（自动换行）
            // 「当前已是最优」的行统一不显示特性，保持整列口径一致
            GUI.Label(R(attrX, ry, ColAttr, height), SelectedAttrText(slot), _attrStyle);

            // 结果列只保留派工/换帽两个符号，完整说明在悬停提示里
            var resultText = CompactMark(slot.WorkMark, "派") + " " + CompactMark(slot.HatMark, "帽");
            var resultLabel = slot.InternalOccupied && string.IsNullOrEmpty(slot.WorkMark)
                ? "内占"
                : (string.IsNullOrEmpty(slot.WorkMark) ? "-" : resultText);
            GUI.Label(R(resultX, ry, ColResult, RowHeight), resultLabel, _labelStyle);

            // 分配按钮：有推荐就直接用推荐，不再要求手动选择
            var actionX = cx + cw - ColAction;
            var target = slot.Target;
            var actionLabel = target != null ? "分配" : (slot.Locked || slot.RecommendedOccupied ? "手选" : "无");

            // 游戏侧有工人但本地找不到占用者：提供行内“解雇”，只改运行时对象
            var needDismiss = slot.GameWorkerNum > 0 && slot.Current.Count == 0;

            // 操作列拆成“岗位锁”与动作两部分；锁按钮只锁这一个岗位实例
            var lockW = 24f;
            var lockX = actionX;
            var actionBtnX = actionX + lockW + 2f;
            var actionBtnW = ColAction - lockW - 2f;

            // 鼠标在下拉范围内时，本行按钮不参与事件，避免抢走下拉点击
            if (dropBlocked)
            {
                GUI.Label(R(lockX, ry, lockW, RowHeight), slot.Locked ? "解" : "锁", _buttonStyle);
                GUI.Label(R(actionBtnX, ry, actionBtnW, RowHeight), slot.Locked ? "锁定" : actionLabel, _buttonStyle);
            }
            else
            {
                if (GUI.Button(R(lockX, ry, lockW, RowHeight), slot.Locked ? "解" : "锁", _buttonStyle))
                {
                    ToggleWorkplaceLock(slot);
                }

                if (slot.InternalOccupied)
                {
                    // 游戏内部残留登记占用：插件无法清除，提示用户拆除重建
                    GUI.Label(R(actionBtnX, ry, actionBtnW, RowHeight), "需重建", _smallStyle);
                }
                else if (needDismiss)
                {
                    if (GUI.Button(R(actionBtnX, ry, actionBtnW, RowHeight), "解雇", _buttonStyle))
                    {
                        DismissSlot(slot);
                    }
                }
                else if (GUI.Button(R(actionBtnX, ry, actionBtnW, RowHeight), actionLabel, _buttonStyle))
                {
                    ApplySlot(slot, target);
                }
            }

            // 悬停说明
            if (R(cx, ry, cw, height).Contains(Event.current.mousePosition))
            {
                _hoverTip = BuildRowTip(slot, config);
            }
        }

        // 按特性列换行后的实际高度计算行高
        float MeasureRowHeight(JobSlot slot)
        {
            var height = RowHeight;

            if (_attrStyle != null)
            {
                var curWidth = R(0f, 0f, ColCurAttr, 0f).width;
                var selWidth = R(0f, 0f, ColAttr, 0f).width;
                var curText = CurrentAttributeText(slot);
                var selText = SelectedAttrText(slot);
                height = Mathf.Max(height, _attrStyle.CalcHeight(new GUIContent(curText), curWidth));
                height = Mathf.Max(height, _attrStyle.CalcHeight(new GUIContent(selText), selWidth));

                // CalcHeight 对无空格中文偶尔偏小，按纯文本字符数兜底；
                // 必须去掉 <color> 等富文本标签，否则标签长度会把行数放大数倍
                var fontSize = Mathf.Max(1, _attrStyle.fontSize);
                var curChars = Mathf.Max(1, Mathf.FloorToInt(curWidth / (fontSize * 1.05f)));
                var selChars = Mathf.Max(1, Mathf.FloorToInt(selWidth / (fontSize * 1.05f)));
                var curLines = Mathf.CeilToInt(PlainLength(curText) / (float)curChars);
                var selLines = Mathf.CeilToInt(PlainLength(selText) / (float)selChars);
                height = Mathf.Max(height, curLines * fontSize * 1.25f + 6f);
                height = Mathf.Max(height, selLines * fontSize * 1.25f + 6f);
            }

            return Mathf.Ceil(height + 4f);
        }

        // 通用：按设计宽度测量自动换行后的文本高度（返回设计像素）
        float MeasureWrappedHeight(string text, float designWidth, GUIStyle style)
        {
            if (style == null)
            {
                return 34f;
            }

            // 转成实际像素宽度，CalcHeight 只认物理像素
            var pixelWidth = R(0f, 0f, Mathf.Max(1f, designWidth - 6f), 0f).width;
            var height = style.CalcHeight(new GUIContent(text ?? ""), pixelWidth) / Mathf.Max(0.01f, _uiScale);

            // CalcHeight 对无空格中文偶尔偏小，再按字符数兜底
            var fontSize = Mathf.Max(1, style.fontSize);
            var charsPerLine = Mathf.Max(1, Mathf.FloorToInt(pixelWidth / (fontSize * 1.05f)));
            var lines = Mathf.Max(1, Mathf.CeilToInt(PlainLength(text) / (float)charsPerLine));
            var fallback = lines * fontSize * 1.25f / Mathf.Max(0.01f, _uiScale);

            return Mathf.Max(height, fallback);
        }

        // 通用：在指定设计矩形内绘制自动换行文本
        void DrawWrappedCell(float x, float y, float w, float h, string text, GUIStyle style)
        {
            GUI.Label(R(x, y, w, h), text ?? "", style ?? _cellWrapStyle);
        }

        // 所选特性列的显示文本：「当前已是最优」统一留空，其余沿用 AttributeText
        string SelectedAttrText(JobSlot slot)
        {
            return slot != null && slot.RecommendedInPlace ? "" : AttributeText(slot);
        }

        // 计算去掉富文本标签后的可见字符数（<color=…> 等标签不占显示宽度）
        static int PlainLength(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            var count = 0;
            var inTag = false;
            foreach (var ch in text)
            {
                if (ch == '<')
                {
                    inTag = true;
                    continue;
                }

                if (ch == '>')
                {
                    inTag = false;
                    continue;
                }

                if (!inTag)
                {
                    count++;
                }
            }

            return count;
        }

        // 下拉展开且鼠标位于下拉矩形内：此时下层控件必须让出事件
        bool DropBlocksMouse()
        {
            return _openRow >= 0
                && _dropRectGui.width > 0f
                && _dropRectGui.Contains(Event.current.mousePosition);
        }

        // 村民帽子页：战斗向帽子推荐 + 锁定管理
        void DrawVillagerPage(float cx, float cy, float cw, float py, float ph)
        {
            // 装备缺口每 2 秒重算一次即可，避免每帧反射游戏数据
            if (Event.current.type == EventType.Layout && Time.realtimeSinceStartup >= _equipNextCalc)
            {
                _equipNextCalc = Time.realtimeSinceStartup + 2f;
                _equipPlan = EquipmentPlanner.Compute(_board, Plugin.Settings);
            }

            // 列宽按面板宽度百分比分配，六列正好铺满；推荐列吃掉剩余宽度
            var colVillagerName = cw * 0.11f;
            var colVillagerWork = cw * 0.12f;
            var colVillagerHat = cw * 0.08f;
            var colVillagerAttr = cw * 0.20f;
            var colVillagerHatSet = cw * 0.15f;
            var colVillagerRecommend = Mathf.Max(0f,
                cw - colVillagerName - colVillagerWork - colVillagerHat - colVillagerAttr - colVillagerHatSet);

            var workX = cx + colVillagerName;
            var hatX = workX + colVillagerWork;
            var attrX = hatX + colVillagerHat;
            var recommendX = attrX + colVillagerAttr;
            var hatSetX = recommendX + colVillagerRecommend;

            var headerY = cy;
            var headerHeight = 28f;

            // 表头全部可点击排序：升序/降序切换，与岗位页一致
            DrawVillagerSortHeader(cx, headerY, colVillagerName, headerHeight, "村民", 0);
            DrawVillagerSortHeader(workX, headerY, colVillagerWork, headerHeight, "当前岗位", 1);
            DrawVillagerSortHeader(hatX, headerY, colVillagerHat, headerHeight, "当前帽子", 2);
            DrawVillagerSortHeader(attrX, headerY, colVillagerAttr, headerHeight, "特性（前 3 项）", 3);
            DrawVillagerSortHeader(recommendX, headerY, colVillagerRecommend, headerHeight, "推荐帽子（攻/防/魔：分数）", 4);
            DrawVillagerSortHeader(hatSetX, headerY, colVillagerHatSet, headerHeight, "切换帽子", 5);

            // 表头与数据区起点都用设计坐标，R() 内部统一乘缩放
            cy += headerHeight + 8f;

            // 底部同样按设计坐标预留操作条高度，避免最后一行压住按钮
            var listBottom = py + ph - 62f;
            var rowHeight = 36f;
            var visibleRows = Mathf.Max(1, Mathf.FloorToInt((listBottom - cy) / rowHeight));
            var totalRows = _board.Villagers.Count;
            var maxScroll = Mathf.Max(0f, (totalRows - visibleRows) * rowHeight);

            if (Event.current.type == EventType.ScrollWheel)
            {
                var listRect = R(cx, cy, cw, visibleRows * rowHeight);
                if (listRect.Contains(Event.current.mousePosition))
                {
                    _villagerScroll.y = Mathf.Clamp(_villagerScroll.y + Event.current.delta.y * rowHeight, 0f, maxScroll);
                    Event.current.Use();
                }
            }

            _villagerScroll.y = Mathf.Clamp(_villagerScroll.y, 0f, maxScroll);

            // 有下拉打开时，行内按钮退化成文字，避免抢走下拉的点击
            var dropOpen = _vHatRow >= 0 || _vJobRow >= 0;

            var startRow = Mathf.FloorToInt(_villagerScroll.y / rowHeight);
            var endRow = Mathf.Min(startRow + visibleRows + 1, totalRows);

            for (var i = startRow; i < endRow; i++)
            {
                var villager = _board.Villagers[i];
                var ry = cy + (i - startRow) * rowHeight;
                if (ry + rowHeight > listBottom)
                {
                    break;
                }

                GUI.Label(R(cx, ry, colVillagerName, rowHeight), villager.Name, _labelStyle);
                GUI.Label(R(workX, ry, colVillagerWork, rowHeight), WorkText(villager), _labelStyle);
                GUI.Label(R(hatX, ry, colVillagerHat, rowHeight),
                    string.IsNullOrEmpty(villager.CurrentHatName) ? Text(villager.CurrentHatKey) : villager.CurrentHatName, _labelStyle);

                // 特性只显示前 3 项，避免撑爆列宽；正负特性按权重分色
                var attributes = FormatAttributes(villager, villager.Effective, villager.Attributes.Take(3).ToList(), false, true);
                GUI.Label(R(attrX, ry, colVillagerAttr, rowHeight), attributes, _attrInlineStyle);

                // 战斗向帽子推荐：多顶按分数排序，括号里是类别和命中特性
                GUI.Label(R(recommendX, ry, colVillagerRecommend, rowHeight), RecommendationText(villager), _labelStyle);

                // 直接换帽：点开可选帽型，选中立即应用
                var hatButtonRect = R(hatSetX, ry + 2f, colVillagerHatSet - 6f, rowHeight - 4f);
                if (dropOpen)
                {
                    GUI.Label(hatButtonRect, "换帽 ▾", _buttonStyle);
                }
                else if (GUI.Button(hatButtonRect, "换帽 ▾", _buttonStyle))
                {
                    _vHatRow = i;
                    _vJobRow = -1;
                    _vDropScroll = 0f;
                    _vHatRectGui = hatButtonRect;
                }

                if (R(cx, ry, cw, rowHeight).Contains(Event.current.mousePosition))
                {
                    _hoverTip = villager.Name + " | 当前岗位 " + WorkText(villager)
                        + " | 特性 " + attributes
                        + " | " + RecommendationDetail(villager);
                }
            }

            if (totalRows == 0)
            {
                GUI.Label(R(cx, cy, cw, 34f), "未读到村民数据", _labelStyle);
            }
        }

        // 装备清单页：按帽型列出库存、需求、缺口、属性说明与制作建议
        void DrawEquipPage(float cx, float cy, float cw, float py, float ph)
        {
            // 缺口数据每 2 秒重算一次，避免每帧反射游戏数据
            if (Event.current.type == EventType.Layout && Time.realtimeSinceStartup >= _equipNextCalc)
            {
                _equipNextCalc = Time.realtimeSinceStartup + 2f;
                _equipPlan = EquipmentPlanner.Compute(_board, Plugin.Settings);
            }

            // 列宽：缺口拆分背包 / 回收 / 全图，与执行计划同源
            const float ColEquipName = 180f;
            const float ColEquipCat = 54f;
            const float ColEquipAttr = 250f;
            const float ColEquipNeed = 50f;
            const float ColEquipBag = 50f;
            const float ColEquipReclaim = 50f;
            const float ColEquipAll = 54f;
            const float ColEquipMiss = 50f;
            const float ColEquipState = 130f;

            var catX = cx + ColEquipName;
            var attrX = catX + ColEquipCat;
            var needX = attrX + ColEquipAttr;
            var bagX = needX + ColEquipNeed;
            var reclaimX = bagX + ColEquipBag;
            var allX = reclaimX + ColEquipReclaim;
            var missX = allX + ColEquipAll;
            var stateX = missX + ColEquipMiss;
            var adviceX = stateX + ColEquipState;
            var adviceWidth = Mathf.Max(120f, cx + cw - adviceX);

            var headerY = cy;
            var headerHeight = 28f;
            GUI.Label(R(cx, headerY, ColEquipName, headerHeight), "帽子", _labelStyle);
            GUI.Label(R(catX, headerY, ColEquipCat, headerHeight), "类别", _labelStyle);
            GUI.Label(R(attrX, headerY, ColEquipAttr, headerHeight), "属性 / 说明", _labelStyle);
            GUI.Label(R(needX, headerY, ColEquipNeed, headerHeight), "需求", _labelStyle);
            GUI.Label(R(bagX, headerY, ColEquipBag, headerHeight), "背包", _labelStyle);
            GUI.Label(R(reclaimX, headerY, ColEquipReclaim, headerHeight), "回收", _labelStyle);
            GUI.Label(R(allX, headerY, ColEquipAll, headerHeight), "全图", _labelStyle);
            GUI.Label(R(missX, headerY, ColEquipMiss, headerHeight), "缺口", _labelStyle);
            GUI.Label(R(stateX, headerY, ColEquipState, headerHeight), "计划状态", _labelStyle);
            GUI.Label(R(adviceX, headerY, adviceWidth, headerHeight), "制作建议", _labelStyle);

            cy += headerHeight + 8f;

            var listBottom = py + ph - 62f;
            var rowHeight = 34f;
            var entries = _equipPlan == null ? new List<GearShortage>() : _equipPlan.Entries;
            var visibleRows = Mathf.Max(1, Mathf.FloorToInt((listBottom - cy) / rowHeight));
            var maxScroll = Mathf.Max(0f, (entries.Count - visibleRows) * rowHeight);

            if (Event.current.type == EventType.ScrollWheel)
            {
                var listRect = R(cx, cy, cw, visibleRows * rowHeight);
                if (listRect.Contains(Event.current.mousePosition))
                {
                    _equipScroll = Mathf.Clamp(_equipScroll + Event.current.delta.y * rowHeight, 0f, maxScroll);
                    Event.current.Use();
                }
            }

            _equipScroll = Mathf.Clamp(_equipScroll, 0f, maxScroll);

            var startRow = Mathf.FloorToInt(_equipScroll / rowHeight);
            var endRow = Mathf.Min(startRow + visibleRows + 1, entries.Count);

            for (var i = startRow; i < endRow; i++)
            {
                var entry = entries[i];
                var ry = cy + (i - startRow) * rowHeight;
                if (ry + rowHeight > listBottom)
                {
                    break;
                }

                GUI.Label(R(cx, ry, ColEquipName, rowHeight), entry.HatLabel, _labelStyle);
                GUI.Label(R(catX, ry, ColEquipCat, rowHeight), string.IsNullOrEmpty(entry.Category) ? "工作" : entry.Category, _labelStyle);
                GUI.Label(R(attrX, ry, ColEquipAttr, rowHeight),
                    string.IsNullOrEmpty(entry.Description) ? "—" : entry.Description, _labelStyle);
                GUI.Label(R(needX, ry, ColEquipNeed, rowHeight), entry.Need.ToString(), _labelStyle);
                GUI.Label(R(bagX, ry, ColEquipBag, rowHeight), entry.OwnedBackpack.ToString(), _labelStyle);
                GUI.Label(R(reclaimX, ry, ColEquipReclaim, rowHeight), entry.Reclaimable.ToString(), _labelStyle);
                GUI.Label(R(allX, ry, ColEquipAll, rowHeight), entry.OwnedAll.ToString(), _labelStyle);

                // 缺口大于 0 用红字强调
                GUI.Label(R(missX, ry, ColEquipMiss, rowHeight), entry.Missing.ToString(),
                    entry.Missing > 0 ? _warnStyle : _labelStyle);

                // 计划状态：缺货/锁定缺货用红字，其余正常
                var badState = entry.Missing > 0 || (!string.IsNullOrEmpty(entry.PlanState) && entry.PlanState.Contains("缺"));
                GUI.Label(R(stateX, ry, ColEquipState, rowHeight), entry.PlanState ?? "", badState ? _warnStyle : _labelStyle);
                GUI.Label(R(adviceX, ry, adviceWidth, rowHeight), entry.Advice ?? "", _labelStyle);

                if (R(cx, ry, cw, rowHeight).Contains(Event.current.mousePosition))
                {
                    var names = entry.Villagers.Count == 0 ? "无" : string.Join("、", entry.Villagers.Take(8));
                    var affected = entry.AffectedVillagers.Count == 0 ? "无" : string.Join("、", entry.AffectedVillagers.Take(6));
                    _hoverTip = entry.HatLabel + " | 帽型 " + entry.HatType + " | itemId " + entry.ItemId
                        + " | 来源 " + (entry.Sources ?? "—")
                        + " | 可靠性 " + (entry.Reliability ?? "—")
                        + " | 需要：" + names
                        + " | 影响：" + affected
                        + (entry.MaterialNotes.Count > 0 ? " | 缺料：" + string.Join("、", entry.MaterialNotes) : "");
                }
            }

            if (entries.Count == 0)
            {
                GUI.Label(R(cx, cy, cw, 34f), "还没有需要工作帽的在岗村民", _labelStyle);
            }
        }

        // 切换页签：清空所有下拉与滚动，进入装备页时按需读取
        void SwitchTab(int tab)
        {
            if (_tab == tab)
            {
                return;
            }

            _tab = tab;
            _openRow = -1;
            _vHatRow = -1;
            _vJobRow = -1;
            _hoverTip = null;
            _showHatInventory = false;
            _villagerScroll = Vector2.zero;
            _wardrobeScroll = Vector2.zero;

            // 装备页首次进入时补一次读取，避免每次切页都反射扫描
            if (tab == 2 && (_wardrobes == null || _wardrobes.Count == 0) && _board != null)
            {
                _wardrobes = WardrobeScanner.Scan(_board.Villagers);
            }

            // 进入装备页时重算一次服装推荐，保证推荐列与当前库存一致
            if (tab == 2)
            {
                _wardrobePlan = null;
                _wardrobePendingPlan = null;
                _wardrobeArmUntil = 0f;
            }
        }

        // 村民装备页：展示穿前 5 槽 + 推荐服装 + 属性变化，推荐只算不写
        void DrawWardrobePage(float cx, float cy, float cw, float py, float ph)
        {
            // 推荐计算放在 Layout 事件，避免每帧重复读背包
            if (Event.current.type == EventType.Layout && _wardrobePlan == null && _board != null
                && _wardrobes != null && _wardrobes.Count > 0)
            {
                _wardrobePlan = WardrobePlanner.Compute(_board, _wardrobes);
            }

            var summary = "未读取";
            if (_wardrobePlan != null)
            {
                summary = _wardrobePlan.Summary;
            }
            else if (_wardrobes != null && _wardrobes.Count > 0)
            {
                summary = WardrobeScanner.BuildSummary(_wardrobes, out _, out _, out _);
            }

            // 摘要也走通用换行，避免长文本横向溢出
            var summaryHeight = MeasureWrappedHeight(summary, cw, _cellWrapStyle);
            DrawWrappedCell(cx, cy, cw, summaryHeight, summary, _cellWrapStyle);
            cy += summaryHeight + 6f;

            // 列：村民 / 上衣 / 裤子 / 鞋 / 护符 / 推荐服装 / 属性变化（饰品无属性，不展示）
            var titles = new[] { "村民", "上衣", "裤子", "鞋", "护符", "推荐服装", "属性变化" };
            var widths = new float[titles.Length];
            var xs = new float[titles.Length];

            widths[0] = 100f;
            widths[1] = 210f;
            widths[2] = 190f;
            widths[3] = 140f;
            widths[4] = 230f;
            widths[5] = 300f;
            widths[6] = Mathf.Max(140f, cx + cw - (100f + 210f + 190f + 140f + 230f + 300f));

            // 累加列起点
            var cursorX = cx;
            for (var c = 0; c < widths.Length; c++)
            {
                xs[c] = cursorX;
                cursorX += widths[c];
            }

            var headerHeight = 28f;
            for (var c = 0; c < titles.Length; c++)
            {
                GUI.Label(R(xs[c], cy, widths[c], headerHeight), titles[c], _labelStyle);
            }

            cy += headerHeight + 8f;

            // 底部预留提示条高度
            var listBottom = py + ph - 62f;
            var listHeight = Mathf.Max(34f, listBottom - cy);
            var totalRows = _wardrobes == null ? 0 : _wardrobes.Count;

            // 逐行计算换行后的实际高度，行高随内容自适应
            var rowHeights = new float[totalRows];
            var totalHeight = 0f;
            for (var i = 0; i < totalRows; i++)
            {
                rowHeights[i] = Mathf.Max(34f, MeasureWardrobeRowHeight(i, widths));
                totalHeight += rowHeights[i];
            }

            var maxScroll = Mathf.Max(0f, totalHeight - listHeight);
            var listRect = R(cx, cy, cw, listHeight);

            // 滚轮只在列表区域内生效
            if (Event.current.type == EventType.ScrollWheel && listRect.Contains(Event.current.mousePosition))
            {
                _wardrobeScroll.y = Mathf.Clamp(_wardrobeScroll.y + Event.current.delta.y * 34f, 0f, maxScroll);
                Event.current.Use();
            }

            _wardrobeScroll.y = Mathf.Clamp(_wardrobeScroll.y, 0f, maxScroll);

            // 找到滚动位置对应的首行，并保留其被截掉的偏移
            var consumed = 0f;
            var startRow = 0;
            while (startRow < totalRows && consumed + rowHeights[startRow] <= _wardrobeScroll.y)
            {
                consumed += rowHeights[startRow];
                startRow++;
            }

            var ry = cy - (_wardrobeScroll.y - consumed);
            for (var i = startRow; i < totalRows; i++)
            {
                var rowHeight = rowHeights[i];
                if (ry > listBottom)
                {
                    break;
                }

                var wardrobe = _wardrobes[i];
                var entry = _wardrobePlan != null && _wardrobePlan.Entries.Count == _wardrobes.Count
                    ? _wardrobePlan.Entries[i]
                    : null;

                var deltaText = entry == null ? "—" : entry.DeltaText;
                var hasGain = entry != null && (entry.DeltaAtk > 0 || entry.DeltaMag > 0 || entry.DeltaDef > 0 || entry.DeltaLife > 0);

                var cells = new[]
                {
                    wardrobe.Villager.Name,
                    SlotText(wardrobe.Body),
                    SlotText(wardrobe.Leg),
                    SlotText(wardrobe.Shoes),
                    SlotText(wardrobe.Charm),
                    entry == null ? "—" : entry.RecommendText,
                    deltaText
                };

                // 逐列绘制：全部使用自动换行，属性变化有提升时用琥珀色小字
                for (var c = 0; c < cells.Length; c++)
                {
                    var style = c == 6 && hasGain ? _cellWrapSmallStyle : _cellWrapStyle;
                    DrawWrappedCell(xs[c], ry, widths[c], rowHeight, cells[c], style);
                }

                if (R(cx, ry, cw, rowHeight).Contains(Event.current.mousePosition))
                {
                    _hoverTip = wardrobe.Villager.Name
                        + " | 上衣：" + SlotDetail(wardrobe.Body)
                        + " | 裤子：" + SlotDetail(wardrobe.Leg)
                        + " | 鞋：" + SlotDetail(wardrobe.Shoes)
                        + " | 护符：" + SlotDetail(wardrobe.Charm)
                        + (entry == null ? "" : " | 推荐：" + entry.RecommendText + " | 变化：" + entry.DeltaText
                            + (string.IsNullOrEmpty(entry.Note) ? "" : " | " + entry.Note));
                }

                ry += rowHeight;
            }

            if (totalRows == 0)
            {
                GUI.Label(R(cx, cy, cw, 34f), "未读到装备数据，按 F5 重新扫描", _labelStyle);
            }
        }

        // 单个服装行的换行高度：取各列中最高的一格
        float MeasureWardrobeRowHeight(int rowIndex, float[] widths)
        {
            var wardrobe = _wardrobes[rowIndex];
            var entry = _wardrobePlan != null && _wardrobePlan.Entries.Count == _wardrobes.Count
                ? _wardrobePlan.Entries[rowIndex]
                : null;

            var texts = new[]
            {
                wardrobe.Villager.Name,
                SlotText(wardrobe.Body),
                SlotText(wardrobe.Leg),
                SlotText(wardrobe.Shoes),
                SlotText(wardrobe.Charm),
                entry == null ? "—" : entry.RecommendText,
                entry == null ? "—" : entry.DeltaText
            };

            var height = 34f;
            for (var c = 0; c < texts.Length; c++)
            {
                // 与绘制使用同一套字号/列宽，保证测量与显示一致
                var style = c == 6 ? _cellWrapSmallStyle : _cellWrapStyle;
                height = Mathf.Max(height, MeasureWrappedHeight(texts[c], widths[c], style));
            }

            return Mathf.Ceil(height + 4f);
        }

        // 装备槽短文本：名字 + 属性摘要
        string SlotText(WardrobeSlotInfo slot)
        {
            if (slot == null || slot.ItemId <= 0)
            {
                return "—";
            }

            var text = slot.ItemName;

            // 只显示合理的强化等级，避免异常大数被当成编号
            if (slot.Rank > 0 && slot.Rank < 100)
            {
                text += " +" + slot.Rank;
            }

            var stats = StatsText(slot);
            if (!string.IsNullOrEmpty(stats))
            {
                text += "（" + stats + "）";
            }

            return text;
        }

        // 装备槽详细文本：用于悬停提示（不显示物品编号等内部数值）
        string SlotDetail(WardrobeSlotInfo slot)
        {
            if (slot == null || slot.ItemId <= 0)
            {
                return "空";
            }

            var stats = StatsText(slot);
            return slot.ItemName
                + (string.IsNullOrEmpty(stats) ? "" : " " + stats)
                + (slot.IsCombined ? "（连体）" : "")
                + (string.IsNullOrEmpty(slot.EffectText) ? "" : " 效果：" + slot.EffectText);
        }

        // 属性摘要
        string StatsText(WardrobeSlotInfo slot)
        {
            var parts = new List<string>();
            if (slot.Atk != 0) { parts.Add("攻" + SignedStat(slot.Atk)); }
            if (slot.Mag != 0) { parts.Add("魔" + SignedStat(slot.Mag)); }
            if (slot.Def != 0) { parts.Add("防" + SignedStat(slot.Def)); }
            if (slot.Life != 0) { parts.Add("体" + SignedStat(slot.Life)); }
            return string.Join(" ", parts);
        }

        // 属性数值：正数补 +，负数保留 -
        static string SignedStat(int value)
        {
            return value > 0 ? "+" + value : value.ToString();
        }

        // 村民页表头排序按钮：点一次升序，再点同列切降序
        void DrawVillagerSortHeader(float x, float y, float w, float h, string title, int column)
        {
            var label = title;
            if (_vSortColumn == column)
            {
                label += _vSortDesc ? " ▼" : " ▲";
            }

            if (GUI.Button(R(x, y, w, h), label, _headerStyle))
            {
                if (_vSortColumn == column)
                {
                    // 同一列再点一次：升序/降序互换
                    _vSortDesc = !_vSortDesc;
                }
                else
                {
                    // 换列：默认升序
                    _vSortColumn = column;
                    _vSortDesc = false;
                }

                // 重排后行号全变，收起下拉并回到顶部
                _vHatRow = -1;
                _vJobRow = -1;
                _villagerScroll = Vector2.zero;
                ApplyVillagerSort();
            }
        }

        // 按当前排序列重排村民页；同值用名字兜底，保证顺序稳定
        void ApplyVillagerSort()
        {
            if (_board == null || _vSortColumn < 0)
            {
                return;
            }

            _board.Villagers.Sort((a, b) =>
            {
                var result = CompareSortText(VillagerSortText(a, _vSortColumn), VillagerSortText(b, _vSortColumn));
                if (result == 0)
                {
                    result = string.Compare(a.Name, b.Name, StringComparison.Ordinal);
                }

                return _vSortDesc ? -result : result;
            });
        }

        // 取村民页某一列的排序文本
        string VillagerSortText(VillagerSnapshot villager, int column)
        {
            switch (column)
            {
                case 0:
                    return villager.Name ?? "";
                case 1:
                    return WorkText(villager);
                case 2:
                case 5:
                    return string.IsNullOrEmpty(villager.CurrentHatName) ? Text(villager.CurrentHatKey) : villager.CurrentHatName;
                case 3:
                    return string.Join("、", villager.Attributes.Take(3).Select(Plugin.Settings.AttributeLabel));
                case 4:
                    return PlainText(RecommendationText(villager));
                case 6:
                    return WorkText(villager);
                default:
                    return "";
            }
        }

        // 村民页换帽可选的帽型（写 HatTypes 枚举名，ApplyJobHat 会自行换算物品 id）
        static readonly string[] VillagerHatTypeOptions =
        {
            "Warrior", "Hunter", "Mage", "Farmer", "Lumberjack", "DairyFarmer", "Carpenter",
            "Chef", "Blacksmith", "Tailor", "Merchant", "Brawler", "Knight", "HeavyKnight",
            "Ingenuity", "Mastersmith", "None"
        };

        // 村民页下拉：换帽或换岗，最后绘制保证盖在行内容上
        void DrawVillagerDropdown(float rightBound, float panelTop, float panelBottom)
        {
            if (_vHatRow < 0 && _vJobRow < 0)
            {
                return;
            }

            // 行号失效（刷新后人数变化）时直接收起
            if (_vHatRow >= _board.Villagers.Count)
            {
                _vHatRow = -1;
            }

            if (_vJobRow >= _board.Villagers.Count)
            {
                _vJobRow = -1;
            }

            var hatMode = _vHatRow >= 0;
            var anchor = hatMode ? _vHatRectGui : _vJobRectGui;
            if (anchor.width <= 0f)
            {
                _vHatRow = -1;
                _vJobRow = -1;
                return;
            }

            // 组装选项：换岗列出全部岗位，换帽列出帽型
            var options = new List<string>();
            if (hatMode)
            {
                options.AddRange(VillagerHatTypeOptions);
            }
            else
            {
                foreach (var slot in _board.Slots)
                {
                    options.Add(slot.Display);
                }
            }

            if (options.Count == 0)
            {
                _vJobRow = -1;
                return;
            }

            var rowH = 30f * _uiScale;
            var maxRows = 9;

            // 面板内容区的上下边界（设计坐标换算成像素），底部留出操作栏
            var visibleTop = (panelTop + 6f) * _uiScale;
            var visibleBottom = (panelBottom - 6f) * _uiScale;

            var viewRows = Mathf.Min(options.Count, maxRows);
            var panelW = Mathf.Max(anchor.width, 210f * _uiScale);
            var panelH = viewRows * rowH + 8f;
            var maxX = Mathf.Max(8f, rightBound * _uiScale - panelW - 8f);
            var x = Mathf.Clamp(anchor.x, 8f, maxX);
            var y = anchor.y + anchor.height + 2f;

            // 上下空间都不够时减少可见行数，至少保留 3 行，其余靠滚轮
            var spaceBelow = visibleBottom - y;
            var spaceAbove = anchor.y - visibleTop;
            var maxSpace = Mathf.Max(spaceBelow, spaceAbove);
            if (panelH > maxSpace)
            {
                viewRows = Mathf.Clamp(Mathf.FloorToInt((maxSpace - 8f) / rowH), 3, options.Count);
                viewRows = Mathf.Min(viewRows, maxRows);
                panelH = viewRows * rowH + 8f;
            }

            // 下方放不下且上方足够时改为向上展开
            if (y + panelH > visibleBottom && spaceAbove >= panelH)
            {
                y = anchor.y - panelH - 2f;
            }

            // 最终夹在面板可视区域内，避免被操作栏或面板边缘裁掉
            y = Mathf.Clamp(y, visibleTop, Mathf.Max(visibleTop, visibleBottom - panelH));

            _vDropRectGui = new Rect(x, y, panelW, panelH);

            // 处理滚轮滚动
            if (Event.current.type == EventType.ScrollWheel && _vDropRectGui.Contains(Event.current.mousePosition))
            {
                _vDropScroll = Mathf.Clamp(_vDropScroll + Event.current.delta.y, 0f, Mathf.Max(0, options.Count - viewRows));
                Event.current.Use();
            }

            var maxStart = Mathf.Max(0, options.Count - viewRows);
            _vDropScroll = Mathf.Clamp(_vDropScroll, 0f, maxStart);
            var start = Mathf.FloorToInt(_vDropScroll);

            // 底板与边框：IL2CPP 剥离了 GUIContent.none，必须用字符串重载
            GUI.DrawTexture(_vDropRectGui, _menuBg);
            GUI.Box(_vDropRectGui, "");

            for (var j = 0; j < viewRows; j++)
            {
                var index = start + j;
                if (index >= options.Count)
                {
                    break;
                }

                var itemRect = new Rect(x + 4f, y + 4f + j * rowH, panelW - 8f, rowH - 2f);
                var label = hatMode ? AssignService.HatLabel(options[index]) : options[index];
                if (GUI.Button(itemRect, label, _dropItemStyle))
                {
                    if (hatMode)
                    {
                        ApplyVillagerHat(_board.Villagers[_vHatRow], options[index]);
                    }
                    else
                    {
                        ApplyVillagerJob(_board.Villagers[_vJobRow], _board.Slots[index]);
                    }

                    Event.current.Use();
                    return;
                }
            }

            // 点击下拉与两个按钮之外的区域：收起
            if (Event.current.type == EventType.MouseDown)
            {
                var mouse = Event.current.mousePosition;
                if (!_vDropRectGui.Contains(mouse) && !_vHatRectGui.Contains(mouse) && !_vJobRectGui.Contains(mouse))
                {
                    _vHatRow = -1;
                    _vJobRow = -1;
                    Event.current.Use();
                }
            }
        }

        // 直接给村民换帽：复用岗位页的换帽实现，失败只提示不改配置
        void ApplyVillagerHat(VillagerSnapshot villager, string hatType)
        {
            _vHatRow = -1;

            if (villager == null || villager.Instance == null)
            {
                return;
            }

            var result = AssignService.ApplyJobHat(villager.Instance, hatType, Plugin.Settings, villager);
            _status = "换帽 " + villager.Name + " → " + AssignService.HatLabel(hatType) + "：" + result.Message;
            Plugin.Logger?.LogInfo("[villager] 换帽 " + villager.Name + " → " + hatType
                + " | Ok=" + result.Ok + " | " + result.Message);

            // 成功时只重算该村民帽子与本页仲裁，避免整表重扫闪动；失败才回读真实状态
            if (result.Ok)
            {
                _board?.ApplyLocalHat(villager, hatType);
            }
            else
            {
                _scanAtFrame = Time.frameCount + 1;
            }
        }

        // 直接给村民换岗：复用岗位页的派工实现
        void ApplyVillagerJob(VillagerSnapshot villager, JobSlot slot)
        {
            _vJobRow = -1;

            if (villager == null || slot == null)
            {
                return;
            }

            var result = AssignService.ApplyJob(villager, slot);
            _status = "换岗 " + villager.Name + " → " + slot.Display + "：" + result.Message;
            Plugin.Logger?.LogInfo("[villager] 换岗 " + villager.Name + " → " + slot.Display
                + " | Ok=" + result.Ok + " | " + result.Message);

            // 成功时只同步该村民与岗位占用并重算推荐，不重扫建筑与特性
            if (result.Ok)
            {
                _board?.ApplyLocalMove(villager, slot, result.Displaced);
            }
            else
            {
                _scanAtFrame = Time.frameCount + 1;
            }
        }

        // 推荐帽子的短文本：多顶用分号分隔，按分数降序
        string RecommendationText(VillagerSnapshot villager)
        {
            var recommendations = villager.HatRecommendations;
            if (recommendations == null || recommendations.Count == 0)
            {
                return "无（未命中战斗特性）";
            }

            var parts = new List<string>();
            foreach (var recommendation in recommendations.Take(3))
            {
                var attributes = string.Join("、", recommendation.Matched.Select(Plugin.Settings.AttributeLabel));
                parts.Add(recommendation.Rule.DisplayName + "帽 " + recommendation.Score + "分("
                    + recommendation.CategoryLabel + ":" + attributes + ")");
            }

            return string.Join("；", parts) + (HasJobHatConflict(villager) ? "；与岗位绑定冲突" : "");
        }

        // 村民手动指定了与当前岗位不同的帽子：下次岗位分配可能被覆盖
        bool HasJobHatConflict(VillagerSnapshot villager)
        {
            if (string.IsNullOrEmpty(villager.HatPreference))
            {
                return false;
            }

            foreach (var slot in _board.Slots)
            {
                if (slot.Rule == null || string.IsNullOrEmpty(slot.Rule.Hat) || !slot.Current.Contains(villager))
                {
                    continue;
                }

                return !string.Equals(villager.HatPreference, slot.Rule.Hat, StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }

        // 推荐帽子的完整说明（悬停）：帽型物品名 + 命中特性
        string RecommendationDetail(VillagerSnapshot villager)
        {
            var recommendations = villager.HatRecommendations;
            if (recommendations == null || recommendations.Count == 0)
            {
                return "推荐：无（需要弓术/魔法/剑术天赋或防御类特性）";
            }

            var parts = new List<string>();
            foreach (var recommendation in recommendations)
            {
                var attributes = string.Join("、", recommendation.Matched.Select(Plugin.Settings.AttributeLabel));
                parts.Add(recommendation.Rule.DisplayName + "帽[" + recommendation.HatLabel + "] "
                    + recommendation.Score + "分（" + recommendation.CategoryLabel + " " + attributes + "）");
            }

            return "推荐：" + string.Join("；", parts)
                + (HasJobHatConflict(villager) ? "；与岗位绑定冲突，下次岗位分配可能覆盖" : "");
        }

        // 村民当前岗位文本
        string WorkText(VillagerSnapshot villager)
        {
            if (string.IsNullOrEmpty(villager.CurrentWorkLayer) || villager.CurrentWorkAddr <= 0)
            {
                return "未分配";
            }

            var key = villager.CurrentWorkLayer + ":" + villager.CurrentWorkAddr;
            foreach (var slot in _board.Slots)
            {
                if (string.Equals(slot.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    return slot.Display;
                }
            }

            return key;
        }

        // 当前村民列文本：多人时最多列两个
        string CurrentText(JobSlot slot)
        {
            // WorkerNum 是存档里的历史累加计数，可能含已离岗的残留，不能当作真实人数显示
            // 只打一个 ⚠ 标记，缺口明细见日志 [scan] 占用差异
            var hidden = slot.HiddenOccupants > 0 ? " ⚠" : string.Empty;

            if (slot.Current.Count == 0)
            {
                return "空闲" + hidden;
            }

            var parts = new List<string>();
            foreach (var villager in slot.Current.Take(2))
            {
                parts.Add(villager.Name + " " + _board.ScoreOf(villager, slot) + " 分");
            }

            var text = string.Join("、", parts);
            if (slot.Current.Count > 2)
            {
                text += " +" + (slot.Current.Count - 2);
            }

            return text + hidden;
        }

        // 选择按钮文案：手动选择优先，其次显示推荐
        string PickLabel(JobSlot slot)
        {
            // 锁定岗位不参与推荐；下拉仍可用，方便单人手动换人
            if (slot.Locked && slot.Picked == null)
            {
                return "已锁定（手动可换）";
            }

            if (slot.Picked != null)
            {
                var other = FindOtherSlot(slot, slot.Picked);
                return slot.Picked.Name + " " + _board.ScoreOf(slot.Picked, slot) + " 分"
                    + (other == null ? "" : "·从" + other.Display + "调来");
            }

            // 来源岗位：本岗的人被抽走时，明确写出“被调走”和补位人选（含分数）
            if (_board.SlotPlaceholders.TryGetValue(slot, out var placeholder) && placeholder != null)
            {
                var moved = slot.Current.Count > 0 ? slot.Current[0].Name : "当前人选";
                return moved + " 被调走 · 补位 " + placeholder.Name + " "
                    + _board.ScoreOf(placeholder, slot) + " 分";
            }

            // 在岗者分数最高：明确写“保持”，不推低分空闲人
            if (slot.RecommendedInPlace)
            {
                // 0 分在岗属于“没人更合适”，不能写成“最优”
                return slot.RecommendedScore > 0
                    ? "当前已是最优（" + slot.RecommendedScore + " 分）"
                    : "保持不变（0 分，无更优候选）";
            }

            if (slot.Recommended != null)
            {
                var suffix = slot.RecommendedOccupied
                    ? "·从" + slot.RecommendedCurrentDisplay + "调来"
                    : "·推荐";

                // 相对当前在岗者的分差，方便判断换人是否值得
                if (!slot.RecommendedOccupied && slot.RecommendedDelta > 0)
                {
                    suffix += " 高当前+" + slot.RecommendedDelta;
                }

                return slot.Recommended.Name + " " + slot.RecommendedScore + " 分" + suffix;
            }

            // 没有分配规则的固定岗位（厕所、商店等）：保持现状，不硬推人选
            if (slot.Rule == null)
            {
                return slot.Current.Count > 0 ? "保持不变（固定岗位）" : "无规则（不推荐）";
            }

            return "选择村民";
        }

        // 单行悬停说明
        string BuildRowTip(JobSlot slot, RuleConfig config)
        {
            var lines = new List<string>();
            lines.Add(slot.Display + (slot.Rule == null ? "（未匹配分配规则）" : " → " + config.WorkLabel(slot.Rule.Work)));

            if (slot.InternalOccupied)
            {
                lines.Add("游戏内部残留登记占用：WorkerNum=" + slot.GameWorkerNum
                    + "，本地与 CharaList/ActiveCharaList 均无占用者，插件无法清除");
                lines.Add("建议：在游戏内拆除该建筑后重建，新建筑即可正常分配");
            }

            if (slot.Current.Count > 0)
            {
                var names = new List<string>();
                foreach (var villager in slot.Current)
                {
                    names.Add(villager.Name + " " + _board.ScoreOf(villager, slot) + " 分");
                }

                lines.Add("当前：" + string.Join("、", names));

                // 悬停里给出当前在岗者的完整特性，表格里只放前几项
                var currentTraits = slot.Current[0].Attributes;
                if (currentTraits != null && currentTraits.Count > 0)
                {
                    lines.Add("当前特性：" + string.Join("、", currentTraits.Select(config.AttributeLabel)));
                }
            }

            if (slot.RecommendedInPlace)
            {
                // 兜底标记“保持”时 Recommended 可能为空，用当前在岗者姓名
                var keptName = slot.Recommended != null
                    ? slot.Recommended.Name
                    : (slot.Current.Count > 0 ? slot.Current[0].Name : "当前人选");
                lines.Add("推荐：保持 " + keptName + "（" + slot.RecommendedScore + " 分，已是本岗位最高分）");
            }
            else if (slot.Recommended != null)
            {
                var detail = ScoreDetail(slot.Recommended, slot, config);
                if (slot.RecommendedOccupied)
                {
                    detail += "（该村民当前在 " + slot.RecommendedCurrentDisplay + "，选中后会从原岗位撤下）";
                }
                else if (slot.RecommendedDelta > 0)
                {
                    detail += "（高于当前在岗者 " + slot.RecommendedDelta + " 分）";
                }

                lines.Add(detail);
            }

            // 来源岗位：展示补位者的分数与完整特性
            if (_board.SlotPlaceholders.TryGetValue(slot, out var placeholder) && placeholder != null)
            {
                lines.Add("补位：" + placeholder.Name + " " + _board.ScoreOf(placeholder, slot) + " 分");
                if (placeholder.Attributes != null && placeholder.Attributes.Count > 0)
                {
                    lines.Add("补位特性：" + string.Join("、", placeholder.Attributes.Select(config.AttributeLabel)));
                }
            }

            if (slot.CapacityAssumed)
            {
                lines.Add("容量未读到，按 " + slot.Capacity + " 假设（不是游戏真实上限）");
            }

            if (slot.HatUnreliable && slot.Rule != null)
            {
                lines.Add("未绑定可靠帽型，换帽将跳过");
            }

            if (slot.Hat != null)
            {
                lines.Add("仲裁：" + slot.Hat.Note);
            }

            if (!string.IsNullOrEmpty(slot.LastMessage))
            {
                lines.Add("上次结果：" + slot.LastMessage);
            }

            return string.Join("　|　", lines);
        }

        // 匹配依据：命中的特性与得分
        string ScoreDetail(VillagerSnapshot villager, JobSlot slot, RuleConfig config)
        {
            if (villager == null || slot.Rule == null)
            {
                return "无匹配依据";
            }

            var matched = RuleEngine.MatchedAttributes(villager, slot.Rule);
            var names = matched.Select(config.AttributeLabel).ToList();
            var text = names.Count == 0 ? "未命中特性" : string.Join("、", names);
            return villager.Name + " 匹配度 " + _board.ScoreOf(villager, slot) + " 分（" + text + "）";
        }

        // 批量按钮文案：第一次是预检，3 秒内第二次才执行
        string BatchButtonLabel()
        {
            if (_batchPlan != null && Time.realtimeSinceStartup < _batchArmedUntil)
            {
                var count = _batchPlan.Items.Count(item => item.State == BatchItemState.Ready);
                return "确认执行（" + count + "）3秒内再点";
            }

            return "按推荐批量应用";
        }

        // 一键穿帽子按钮文案：第一次预览，3 秒内第二次才执行
        string EquipButtonLabel()
        {
            if (_equipPendingPlan != null && Time.realtimeSinceStartup < _equipArmUntil)
            {
                return "确认穿帽子（" + _equipPendingPlan.Assignments.Count + "）";
            }

            return "一键穿帽子";
        }

        // 一键穿装备点击：与批量派工一致的两段式交互
        void OnEquipButton()
        {
            if (_board == null)
            {
                return;
            }

            // 第二段：执行 3 秒内预检保存的同一份计划
            if (_equipPendingPlan != null && Time.realtimeSinceStartup < _equipArmUntil)
            {
                RunAutoEquip();
                _equipArmUntil = 0f;
                return;
            }

            // 第一段：先做一次规划，把“将穿/将摘/缺口”展示出来
            var plan = EquipmentPlanner.Compute(_board, Plugin.Settings);
            _status = plan.PreviewText() + (plan.Assignments.Count == 0
                ? "；无需执行"
                : "；3 秒内再点一次执行");
            if (plan.Assignments.Count > 0)
            {
                _equipPendingPlan = plan;
                _equipArmUntil = Time.realtimeSinceStartup + 3f;
            }
            else
            {
                _equipPendingPlan = null;
                _equipArmUntil = 0f;
            }
        }

        // 一键穿服装按钮文案：第一次预览，3 秒内第二次才执行
        string WardrobeButtonLabel()
        {
            if (_wardrobePendingPlan != null && Time.realtimeSinceStartup < _wardrobeArmUntil)
            {
                return "确认穿服装（" + _wardrobePendingPlan.SlotChangeCount + "）";
            }

            return "一键穿服装";
        }

        // 一键穿服装点击：与一键穿帽子一致的两段式交互
        void OnWardrobeButton()
        {
            if (_board == null)
            {
                return;
            }

            // 第二段：执行 3 秒内预检保存的同一份计划
            if (_wardrobePendingPlan != null && Time.realtimeSinceStartup < _wardrobeArmUntil)
            {
                RunWardrobeEquip();
                _wardrobeArmUntil = 0f;
                return;
            }

            // 第一段：只算不写，展示推荐与属性变化
            var plan = WardrobePlanner.Compute(_board, _wardrobes);
            _wardrobePlan = plan;
            _status = plan.PreviewText() + (plan.ChangeCount == 0
                ? "；无需执行"
                : "；3 秒内再点一次执行");

            if (plan.ChangeCount > 0)
            {
                _wardrobePendingPlan = plan;
                _wardrobeArmUntil = Time.realtimeSinceStartup + 3f;
            }
            else
            {
                _wardrobePendingPlan = null;
                _wardrobeArmUntil = 0f;
            }
        }

        // 执行服装计划：逐条回读校验，失败由服务层回滚
        void RunWardrobeEquip()
        {
            if (_board == null)
            {
                return;
            }

            // 计划为空时兜底重算，正常路径用二次确认前保存的那一份
            var plan = _wardrobePendingPlan ?? WardrobePlanner.Compute(_board, _wardrobes);
            var summary = WardrobeService.Execute(_board, plan, out var ok, out var skip, out var fail);
            _status = summary;

            // 装备已变，重新扫描并重算推荐
            _wardrobePlan = null;
            _wardrobePendingPlan = null;
            _wardrobeArmUntil = 0f;
            _wardrobes = WardrobeScanner.Scan(_board.Villagers);
            _wardrobePlan = WardrobePlanner.Compute(_board, _wardrobes);
            Plugin.Logger?.LogInfo("[wardrobe] " + summary);
        }

        // 批量按钮点击：两段式
        void OnBatchButton()
        {
            if (_batchPlan == null || Time.realtimeSinceStartup >= _batchArmedUntil)
            {
                // 第一段：只读预检，不改任何游戏状态
                _batchPlan = BatchPlanner.Build(_board, Plugin.Settings);

                // 预检明细写日志：后续定位“成功0”时能直接看到各类计数与可执行项
                Plugin.Logger?.LogInfo("[batch] 预检：" + _batchPlan.Summary);
                foreach (var item in _batchPlan.Items)
                {
                    if (item.State != BatchItemState.Ready)
                    {
                        continue;
                    }

                    Plugin.Logger?.LogInfo("[batch] 可执行：" + item.Slot.Display + " ← "
                        + (item.Villager == null ? "无" : item.Villager.Name)
                        + "（当前 " + item.Slot.Current.Count + "/" + item.Slot.Capacity + "）");
                }

                _batchArmedUntil = Time.realtimeSinceStartup + 3f;
                _status = "预检：" + _batchPlan.Summary + "；3 秒内再点一次确认执行";
                return;
            }

            // 第二段：真正执行
            ExecuteBatch(_batchPlan);
        }

        // 执行批量计划：跳过预检不通过的项，不中断
        void ExecuteBatch(BatchPlan plan)
        {
            var success = 0;
            var skipped = 0;
            var reasons = new List<string>();

            // 计划生成时的来源占位关系，后续重算推荐不会影响本批剩余占位
            var placeholderMap = new Dictionary<string, VillagerSnapshot>();
            foreach (var pair in _board.SlotPlaceholders)
            {
                if (pair.Key != null && pair.Value != null)
                {
                    placeholderMap[pair.Key.Key] = pair.Value;
                }
            }

            foreach (var item in plan.Items)
            {
                if (item.State == BatchItemState.Ready || item.State == BatchItemState.LockConflict)
                {
                    var slot = item.Slot;

                    // 该村民已在目标岗位（多由上一项“来源补位”顺带完成）：不重复写，按成功计
                    if (item.Villager != null && item.Villager.Instance != null
                        && string.Equals(VillagerScanner.ReadWorkplaceKey(item.Villager.Instance), slot.Key, StringComparison.OrdinalIgnoreCase))
                    {
                        success++;
                        Plugin.Logger?.LogInfo("[batch] 跳过重复执行：" + item.Villager.Name + " 已在 " + slot.Display);
                        continue;
                    }

                    // 计划阶段已经校验过“满员时只有更高分才顶替”，
                    // 这里不能再按满员一刀切跳过，否则所有升级项都会在执行时被丢弃（成功恒为 0）

                    // 组合操作：先记录来源岗位与计划时的占位者
                    JobSlot source = null;
                    foreach (var candidate in _board.Slots)
                    {
                        if (candidate.Current.Contains(item.Villager))
                        {
                            source = candidate;
                            break;
                        }
                    }

                    VillagerSnapshot placeholder = null;
                    if (source != null)
                    {
                        placeholderMap.TryGetValue(source.Key, out placeholder);
                    }

                    var result = AssignService.ApplyJobOnly(item.Villager, slot);

                    // 游戏偶尔返回 false 但地址已写入：以回读为准，避免“旧岗位还留着人”
                    if (!result.WorkOk && item.Villager.Instance != null)
                    {
                        var keyNow = VillagerScanner.ReadWorkplaceKey(item.Villager.Instance);
                        if (string.Equals(keyNow, slot.Key, StringComparison.OrdinalIgnoreCase))
                        {
                            result.WorkOk = true;
                            result.WorkMessage = "回读确认已在该岗位";
                        }
                    }

                    // 逐条记录执行结果，失败时能直接看到游戏返回与回读情况
                    Plugin.Logger?.LogInfo("[batch] 执行 " + slot.Display + " ← " + item.Villager.Name
                        + " | Ok=" + result.Ok
                        + " | 回读=" + (VillagerScanner.ReadWorkplaceKey(item.Villager.Instance) ?? "无")
                        + " | " + result.WorkMessage);

                    if (result.Ok)
                    {
                        success++;
                    }
                    else
                    {
                        skipped++;
                        reasons.Add(slot.Display + "：" + result.Message);
                    }

                    // 先同步目标岗位，来源 Current 移除该村民后再补位，避免误清刚派好的地址
                    // 岗位精简版不换帽，本地同步时 hatKey 传空
                    _board.ApplyLocal(slot, item.Villager, result, null);
                    _board.BuildRecommendations();
                    _board.RefreshDecisions();

                    // 来源补位：主派工成功且来源会被抽空时，立刻补占位者；失败则回滚
                    if (result.Ok && source != null && placeholder != null)
                    {
                        var phResult = AssignService.ApplyToWorkplace(placeholder, source, Plugin.Settings);
                        if (phResult.Ok)
                        {
                            _board.ApplyLocal(source, placeholder, phResult, null);
                            _board.BuildRecommendations();
                            _board.RefreshDecisions();
                        }
                        else
                        {
                            AssignService.ApplyToWorkplace(item.Villager, source, Plugin.Settings);
                            skipped++;
                            reasons.Add(source.Display + "：占位失败（" + phResult.Message + "），已回滚");
                            _board.BuildRecommendations();
                            _board.RefreshDecisions();
                        }
                    }
                }
                else
                {
                    skipped++;
                    reasons.Add(item.Slot.Display + "：" + item.Reason);
                }
            }

            // 批量结束统一重算推荐与决策并打脏；深层游戏状态仍建议 F5 全量核对
            _board.BuildRecommendations();
            _board.RefreshDecisions();
            _board.Dirty = true;
            VillagerScanner.InvalidateCaches();
            _batchPlan = null;
            _batchArmedUntil = 0f;

            var detail = reasons.Count == 0 ? "" : "（" + string.Join("；", reasons.Take(3)) + (reasons.Count > 3 ? "…" : "") + "）";
            _status = "批量完成：成功 " + success + " / 跳过 " + skipped + detail + " | 数据已变，F5 可全量刷新";
            Plugin.Logger?.LogInfo("[batch] " + _status);
        }

        // 岗位下拉：按匹配度排序，可滚轮查看更多
        void DrawCandidateDropdown(JobSlot slot, Rect anchorRect, float maxRight, float panelTop, float panelBottom)
        {
            var config = Plugin.Settings;
            var itemHeight = 34f;
            var maxVisible = 10;
            var baseX = anchorRect.x / _uiScale;
            var baseY = (anchorRect.y + anchorRect.height) / _uiScale;

            // 下拉至少 560 宽，能同时放下名字、分数和特性
            var width = Mathf.Max(anchorRect.width / _uiScale, 560f);

            // 不能超出面板右边界
            if (baseX + width > maxRight)
            {
                baseX = Mathf.Max(8f, maxRight - width);
            }

            var candidates = _board.RankCandidates(slot);
            var itemCount = candidates.Count + 1;

            // 可用区域限制在面板内容区内，底部留出操作栏高度
            var availableBottom = panelBottom - 6f;
            var spaceBelow = availableBottom - (baseY + 4f);
            var spaceAbove = baseY - panelTop - 6f;
            var maxSpace = Mathf.Max(spaceBelow, spaceAbove);

            var visibleCount = Mathf.Min(itemCount, maxVisible);
            var listHeight = visibleCount * itemHeight + 8f;

            // 空间不足时减少可见行数，至少保留 3 行，其余靠滚轮滚动
            if (listHeight > maxSpace)
            {
                visibleCount = Mathf.Clamp(Mathf.FloorToInt((maxSpace - 8f) / itemHeight), 3, itemCount);
                listHeight = visibleCount * itemHeight + 8f;
            }

            var dy = baseY + 4f;

            // 下方放不下且上方空间足够时改为向上展开
            if (dy + listHeight > availableBottom && spaceAbove >= listHeight)
            {
                dy = baseY - listHeight - 4f;
            }

            // 仍然超出面板时夹在可视区域内，避免被操作栏或面板边缘裁掉
            dy = Mathf.Clamp(dy, panelTop + 6f, Mathf.Max(panelTop + 6f, availableBottom - listHeight));

            var dropRect = R(baseX, dy, width, listHeight);
            GUI.DrawTexture(dropRect, _menuBg);
            GUI.Box(dropRect, "");
            _dropRectGui = dropRect;

            // 滚轮在展开的下拉内部滚动
            var maxStart = Mathf.Max(0, itemCount - visibleCount);
            if (Event.current.type == EventType.ScrollWheel && dropRect.Contains(Event.current.mousePosition))
            {
                _dropScroll = Mathf.Clamp(_dropScroll + Event.current.delta.y, 0f, maxStart);
                Event.current.Use();
            }

            _dropScroll = Mathf.Clamp(_dropScroll, 0f, maxStart);
            var start = Mathf.FloorToInt(_dropScroll);
            dy += 4f;

            // 已画出的条目数
            var drawn = 0;

            // 第一项：恢复按推荐
            if (start == 0)
            {
                var autoRect = R(baseX + 4f, dy, width - 8f, itemHeight);

                // 悬停时先铺一层更亮的不透明底板，保证条目边界清晰
                GUI.DrawTexture(autoRect, autoRect.Contains(Event.current.mousePosition) ? _hoverBg : _menuBg);

                if (GUI.Button(autoRect, "自动（按推荐）", _dropItemStyle))
                {
                    slot.Picked = null;
                    // 目标变了，重新仲裁该岗位的最终帽子
                    _board.RefreshDecisions();
                    _openRow = -1;
                    return;
                }

                dy += itemHeight;
                drawn++;
            }

            for (var i = Mathf.Max(start, 1); i < itemCount; i++)
            {
                if (drawn >= visibleCount)
                {
                    break;
                }

                var villager = candidates[i - 1];
                var scoreText = slot.Rule == null ? "" : _board.ScoreOf(villager, slot) + " 分  ";

                // 已在别的岗位的人也可选；标注“将从 X 撤下”，执行时先派新岗再撤旧岗
                var otherSlot = FindOtherSlot(slot, villager);

                var label = villager.Name + "  " + scoreText
                    + (otherSlot != null ? "·将从" + otherSlot.Display + "撤下" : CandidateSuffix(slot, villager))
                    + "  ｜ " + TraitsBrief(villager, slot);
                var itemRect = R(baseX + 4f, dy, width - 8f, itemHeight);

                // 逐行画不透明底板，悬停行更亮，避免文字与背景糊在一起
                GUI.DrawTexture(itemRect, itemRect.Contains(Event.current.mousePosition) ? _hoverBg : _menuBg);

                // 临时诊断：点击落在某一条时打印鼠标坐标、命中矩形与来源岗位
                if ((Event.current.type == EventType.MouseDown || Event.current.type == EventType.MouseUp)
                    && itemRect.Contains(Event.current.mousePosition))
                {
                    Plugin.Logger?.LogInfo("[drop] " + Event.current.type
                        + " mouse=" + Event.current.mousePosition
                        + " rect=" + itemRect
                        + " item=" + villager.Name
                        + " from=" + (otherSlot == null ? "无" : otherSlot.Display));
                }

                if (GUI.Button(itemRect, label, _dropItemStyle))
                {
                    slot.Picked = villager;

                    // 只持久化手动选择，不保存自动推荐
                    Plugin.Settings.ManualPicks[_board.FieldId + "|" + slot.Key] = villager.Name;
                    RuleConfig.Save(Plugin.Settings);

                    // 目标变了，重新仲裁该岗位的最终帽子；同时清掉跨岗确认
                    _confirmKey = null;
                    _confirmUntil = 0f;
                    _board.RefreshDecisions();
                    _openRow = -1;
                    Plugin.Logger?.LogInfo("[drop] 已选中 " + villager.Name
                        + (otherSlot == null ? "" : "（将从 " + otherSlot.Display + " 撤下）")
                        + " → " + slot.Display);
                    return;
                }

                dy += itemHeight;
                drawn++;
            }

            if (dropRect.Contains(Event.current.mousePosition))
            {
                _hoverTip = BuildRowTip(slot, config);
            }
        }

        // 候选人后缀：当前已经在哪个岗位
        string CandidateSuffix(JobSlot slot, VillagerSnapshot villager)
        {
            if (slot.Current.Contains(villager))
            {
                return "  ·当前";
            }

            var other = FindOtherSlot(slot, villager);
            return other == null ? "" : "  ·在" + other.Display;
        }

        // 找该村民当前所在的其他岗位，没有返回 null
        // 用村民自己的岗位地址判定，不能拿岗位的占用列表反推
        JobSlot FindOtherSlot(JobSlot slot, VillagerSnapshot villager)
        {
            if (villager == null || string.IsNullOrEmpty(villager.CurrentWorkLayer) || villager.CurrentWorkAddr <= 0)
            {
                return null;
            }

            var key = villager.CurrentWorkLayer + ":" + villager.CurrentWorkAddr;

            // 就在本岗位，不算“已在别处”
            if (string.Equals(key, slot.Key, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            foreach (var other in _board.Slots)
            {
                if (string.Equals(other.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    return other;
                }
            }

            return null;
        }

        // 行内解雇：只处理运行时对象，成功回读 WorkerNum=0 后可直接再分配
        void DismissSlot(JobSlot slot)
        {
            string message;
            var ok = DismissService.TryDismiss(slot, out message);
            slot.GameWorkerNum = VillagerScanner.ReadGameWorkerNumOf(slot.ObjectData);
            _status = slot.Display + "：" + message;
            slot.LastMessage = message;

            if (!ok)
            {
                return;
            }

            // 解雇成功且已有明确目标时，顺带验证一次派工链路
            var target = slot.Target;
            if (target != null && FindOtherSlot(slot, target) == null)
            {
                Plugin.Logger?.LogInfo("[dismiss] 解雇成功，自动尝试派工验证：" + slot.Display + " ← " + target.Name);
                ApplySlot(slot, target);
            }

            // 复查：WorkerNum 可能被游戏立刻重算回 1，不能只看瞬时值
            slot.GameWorkerNum = VillagerScanner.ReadGameWorkerNumOf(slot.ObjectData);
            if (slot.GameWorkerNum > 0)
            {
                _status = slot.Display + "：WorkerNum 又回到 " + slot.GameWorkerNum + "，解雇未生效";
                Plugin.Logger?.LogWarning("[dismiss] 回读复查失败：" + slot.Display
                    + " | WorkerNum=" + slot.GameWorkerNum + "（被游戏重算，解雇未生效）");
            }
        }

        // 切换岗位锁定：锁在岗位实例 key（楼层:地址），状态写入 rules.json
        void ToggleWorkplaceLock(JobSlot slot)
        {
            if (slot == null)
            {
                return;
            }

            var locked = !slot.Locked;
            Plugin.Settings.SetWorkplaceLocked(slot.Key, locked);
            slot.Locked = locked;

            if (locked)
            {
                // 锁定只清推荐，不清手动选择；手动换人依然可用
                slot.Recommended = null;
                slot.RecommendedOccupied = false;
                slot.RecommendedCurrentDisplay = null;
            }

            _board.RefreshDecisions();
            _status = (locked ? "已锁定岗位：" : "已解锁岗位：") + slot.Display
                + (locked ? "（不推荐、批量跳过）" : "");
            Plugin.Logger?.LogInfo("[lock] " + _status + " | key=" + slot.Key);

            // 下一帧重扫，解锁后立即恢复推荐
            _scanAtFrame = Time.frameCount + 1;
        }

        void ApplySlot(JobSlot slot, VillagerSnapshot target)
        {
            if (target == null)
            {
                // 跨岗推荐没有默认目标：明确告诉玩家是谁、在哪个岗位，需要从下拉里手选确认
                if (slot.RecommendedOccupied && slot.Recommended != null)
                {
                    _status = "推荐 " + slot.Recommended.Name + " 当前在 " + slot.RecommendedCurrentDisplay
                        + "，批量不会自动挖人；请从下拉里选中它确认调动";
                }
                else
                {
                    _status = slot.Display + "：没有可分配的村民，请先从下拉里选人";
                }

                return;
            }

            // 跨岗调动需要二次确认，文案具体到“把 X 从 A 调到 B”
            var from = FindOtherSlot(slot, target);
            if (from != null)
            {
                var key = _board.FieldId + "|" + slot.Key + "|" + target.Name;
                if (!string.Equals(_confirmKey, key, StringComparison.Ordinal) || Time.realtimeSinceStartup > _confirmUntil)
                {
                    _confirmKey = key;
                    _confirmUntil = Time.realtimeSinceStartup + 5f;
                    _status = "把 " + target.Name + " 从 " + from.Display + " 调到 " + slot.Display
                        + "：5 秒内再点一次「分配」确认";
                    return;
                }

                _confirmKey = null;
                _confirmUntil = 0f;
            }

            var result = AssignService.ApplyJobOnly(target, slot);
            _openRow = -1;

            // 跨岗调人：明确写出从哪个岗位撤下
            var moveNote = from == null ? "" : "（从 " + from.Display + " 撤下）";

            // 写回后更新库存缓存，再局部更新快照
            VillagerScanner.InvalidateCaches();
            _board.Inventory = VillagerScanner.GetInventory();

            // 游戏偶尔返回 false 但地址已经写进去：以回读为准，避免“旧岗位还留着人”
            if (!result.WorkOk && target.Instance != null)
            {
                var keyNow = VillagerScanner.ReadWorkplaceKey(target.Instance);
                if (string.Equals(keyNow, slot.Key, StringComparison.OrdinalIgnoreCase))
                {
                    result.WorkOk = true;
                    result.WorkMessage = "回读确认已在该岗位";
                }
            }

            _board.ApplyLocal(slot, target, result, null);

            // 局部更新后重算推荐即可，不再整表重扫，避免列表闪动
            _board.BuildRecommendations();
            _board.RefreshDecisions();

            // 成功才登记只读复核，用于采集日志，不再据此撤销
            if (result.Ok)
            {
                QueueVerification(slot, target);
            }

            _status = slot.Display + " ← " + target.Name + moveNote + "：" + result.Message + " | 数据已变，F5 可全量刷新"
                + (slot.Locked ? "（该岗位已锁定，手动分配可用）" : "");
            Plugin.Logger?.LogInfo("[apply] " + _status);
        }

        // 底部按钮与悬停提示
        void DrawFooter(float py, float ph, float cx, float cw)
        {
            // 操作条位置用设计坐标，R() 内部统一乘缩放
            var btnY = py + ph - 50f;

            // 先铺一条不透明底色，盖住可能溢出的最后一行，避免文字互相压住
            GUI.DrawTexture(R(cx - 8f, py + ph - 62f, cw + 16f, 62f), _menuBg);

            if (GUI.Button(R(cx, btnY, 110f, 36f), "关闭", _buttonStyle))
            {
                Toggle();
            }

            // 提示区起点
            var tipX = cx + 120f;
            var tipWidth = cw - 120f;

            var tip = _hoverTip;

            // 村民帽子页优先显示帽子缺口；村民装备页显示服装推荐摘要
            if (string.IsNullOrEmpty(tip) && _tab == 1 && _equipPlan != null)
            {
                tip = _equipPlan.Summary;
            }

            if (string.IsNullOrEmpty(tip) && _tab == 2 && _wardrobePlan != null)
            {
                tip = _wardrobePlan.Summary;
            }

            if (string.IsNullOrEmpty(tip) && _board != null && _board.Dirty)
            {
                tip = "数据已变，F5 可全量刷新";
            }

            if (string.IsNullOrEmpty(tip))
            {
                tip = "写回可信度：派工 " + AssignService.ConfidenceLabel(AssignService.WorkConfidence)
                    + " / 换帽 " + AssignService.ConfidenceLabel(AssignService.HatConfidence)
                    + "（批量只允许可信项，先单行执行一次完成验证）";
            }

            // 底部提示允许换行，长文本不再被截断
            var tipStyle = _wrapStyle;
            tipStyle.fontSize = Mathf.RoundToInt(14f * _uiScale);
            GUI.Label(R(tipX, btnY - 6f, tipWidth, 46f), tip, tipStyle);
        }

        // 一键穿装备：只执行预检时保存的计划，执行后重算推荐与缺口
        void RunAutoEquip()
        {
            if (_board == null)
            {
                return;
            }

            // 计划为空时兜底重算，正常路径用二次确认前保存的那一份
            var plan = _equipPendingPlan ?? EquipmentPlanner.Compute(_board, Plugin.Settings);
            var summary = EquipmentPlanner.Execute(_board, plan, out var ok, out var skip, out var fail);

            // 换帽完成后推荐与占用可能变化，重新计算
            _board.BuildRecommendations();
            _board.RefreshDecisions();

            // 立刻刷新缺口摘要，不必等节流
            _equipPlan = EquipmentPlanner.Compute(_board, Plugin.Settings);
            _equipNextCalc = Time.realtimeSinceStartup + 2f;
            _equipPendingPlan = null;

            _status = summary;
            Plugin.Logger?.LogInfo("[equip] " + summary);
        }

        // 下拉条目里的特性摘要，命中岗位规则的前面加星号
        string TraitsBrief(VillagerSnapshot villager, JobSlot slot)
        {
            if (villager == null || villager.Attributes == null || villager.Attributes.Count == 0)
            {
                return "无特性";
            }

            var matched = slot.Rule == null ? new List<string>() : RuleEngine.MatchedAttributes(villager, slot.Rule);
            var parts = new List<string>();
            foreach (var key in villager.Attributes.Take(4))
            {
                var label = Plugin.Settings.AttributeLabel(key);
                parts.Add(matched.Contains(key) ? "★" + label : label);
            }

            return string.Join("、", parts);
        }

        // 特性权重 -> 颜色：正面由浅到深绿，负面由浅到深红，中性返回空（保持白色）
        static string AttributeColor(int weight)
        {
            if (weight >= 3)
            {
                return "#00FF7F";
            }

            if (weight == 2)
            {
                return "#5CE65C";
            }

            if (weight == 1)
            {
                return "#9BE89B";
            }

            if (weight == -1)
            {
                return "#FFB3B3";
            }

            if (weight == -2)
            {
                return "#FF6B6B";
            }

            if (weight <= -3)
            {
                return "#FF2D2D";
            }

            return null;
        }

        // 取规则里的特性权重：正面为正、负面为负，未列出的为 0
        static int AttributeWeight(AssignRule rule, string key)
        {
            if (rule == null || string.IsNullOrEmpty(key))
            {
                return 0;
            }

            // 键归一化，兼容 Idylic / Idyllic 两种拼写
            var normalized = GameReflect.NormalizeAttributeKey(key);
            if (rule.AttributeWeights != null && rule.AttributeWeights.TryGetValue(normalized, out var positive))
            {
                return positive;
            }

            if (rule.NegativeAttributes != null && rule.NegativeAttributes.TryGetValue(normalized, out var negative))
            {
                return -negative;
            }

            return 0;
        }

        // 全局权重：任意规则里出现的最大正面/负面权重，用于村民页无岗位上下文时的着色
        static int GlobalAttributeWeight(string key)
        {
            var normalized = GameReflect.NormalizeAttributeKey(key);
            var best = 0;
            var rules = Plugin.Settings == null ? null : Plugin.Settings.Rules;
            if (rules == null)
            {
                return 0;
            }

            foreach (var rule in rules)
            {
                var weight = AttributeWeight(rule, normalized);
                if (Math.Abs(weight) > Math.Abs(best))
                {
                    best = weight;
                }
            }

            return best;
        }

        // 渲染特性列表：正负按权重分色，withStar 时给命中项加 ★
        string FormatAttributes(VillagerSnapshot villager, AssignRule rule, List<string> keys, bool withStar, bool useGlobalFallback = false)
        {
            if (keys == null || keys.Count == 0)
            {
                return "（无特性）";
            }

            var matched = rule == null
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(RuleEngine.MatchedAttributes(villager, rule), StringComparer.OrdinalIgnoreCase);

            var parts = new List<string>();
            foreach (var key in keys)
            {
                var label = Plugin.Settings.AttributeLabel(key);
                var text = withStar && matched.Contains(GameReflect.NormalizeAttributeKey(key)) ? "★" + label : label;
                var weight = AttributeWeight(rule, key);

                // 村民页没有具体岗位时，用全局最大权重给特性定色
                if (weight == 0 && useGlobalFallback)
                {
                    weight = GlobalAttributeWeight(key);
                }

                var color = AttributeColor(weight);
                if (color != null)
                {
                    // 3 级及以上加粗，进一步拉开权重差异
                    text = Math.Abs(weight) >= 3
                        ? "<color=" + color + "><b>" + text + "</b></color>"
                        : "<color=" + color + ">" + text + "</color>";
                }

                parts.Add(text);
            }

            return string.Join("、", parts);
        }

        // 当前在岗村民的特性列，命中岗位规则的加 ★，正负特性按权重分色
        string CurrentAttributeText(JobSlot slot)
        {
            if (slot.Current.Count == 0)
            {
                return "-";
            }

            // 多人岗位只展示第一位在岗者的特性
            var villager = slot.Current[0];
            if (villager.Attributes == null || villager.Attributes.Count == 0)
            {
                return "（无特性）";
            }

            return FormatAttributes(villager, slot.Rule, villager.Attributes.ToList(), true);
        }

        // 所选村民的特性列，正负特性按权重分色
        string AttributeText(JobSlot slot)
        {
            // Target 会排除“跨岗次选”，但界面仍要展示被推荐/被补位的人是谁、有什么特性
            var target = slot.Target;
            if (target == null)
            {
                target = slot.Picked ?? slot.Recommended;
            }

            // 来源岗位被抽人时，展示补位者的特性
            if (target == null && _board.SlotPlaceholders.TryGetValue(slot, out var placeholder))
            {
                target = placeholder;
            }

            if (target == null)
            {
                return "-";
            }

            if (target.Attributes == null || target.Attributes.Count == 0)
            {
                return "（无特性）";
            }

            // 无规则岗位（商店/厕所补位）用全局权重定色，否则特性全是白色
            return FormatAttributes(target, slot.Rule, target.Attributes.ToList(), false, slot.Rule == null);
        }

        // 结果压缩成“派✓ / 帽✗”，完整原因看悬停提示
        static string CompactMark(string mark, string prefix)
        {
            if (string.IsNullOrEmpty(mark))
            {
                return prefix + "-";
            }

            if (mark.IndexOf('✓') >= 0)
            {
                return prefix + "✓";
            }

            return mark.IndexOf('-') >= 0 ? prefix + "-" : prefix + "✗";
        }

        // 规则帽子文案：优先用物品表里的具体名称
        string HatText(RuleConfig config, AssignRule rule)
        {
            var resolved = VillagerScanner.ResolveHatTypeItemName(rule.Hat);
            return string.IsNullOrEmpty(resolved) ? config.HatLabel(rule.Hat) : resolved;
        }

        // 空值显示成短横线
        static string Text(string value)
        {
            return string.IsNullOrEmpty(value) ? "-" : value;
        }

        // 面板打开时每帧兜底：游戏可能在同一帧把鼠标重新隐藏/锁定
        void LateUpdate()
        {
            CursorGuard.Enforce();
        }

        // 面板销毁时恢复鼠标
        void OnDestroy()
        {
            CursorGuard.AutoPanelVisible = false;

            if (_cursorSaved)
            {
                Cursor.visible = _prevCursorVisible;
                Cursor.lockState = _prevCursorLock;
            }
        }
    }
}
