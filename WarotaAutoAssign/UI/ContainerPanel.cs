using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using WarotaAutoAssign.Core;

namespace WarotaAutoAssign.UI
{
    // 容器快速存取面板（F9）
    // 模式一：随身背包 <-> 选中容器的双向移动
    // 模式二：按物品聚合全图数量，可归拢到指定容器或取到背包
    // 本插件唯一会写物品数据的地方：单件直接执行，整堆/集中先预检再二次确认，执行后回读校验
    // 注意：Unity 6000 IL2CPP 剥离了几乎所有 GUILayout，这里只用 GUI.Label/GUI.Button + 手动 Rect
    public class ContainerPanel : MonoBehaviour
    {
        // 列表列状态（搜索、排序、滚动）
        sealed class ColumnState
        {
            public string Search = string.Empty;

            // 0 = 名称，1 = 数量降序，2 = 数量升序
            public int Sort = 1;

            public float Scroll;
        }

        // 聚合行里的一个位置
        sealed class AggLocation
        {
            public ContainerRef Container;
            public int Num;
        }

        // 聚合行：一种物品在全图的总量与分布
        sealed class AggRow
        {
            public string Key;
            public int Id;
            public int Rank;
            public string Name;
            public int Total;
            public readonly List<AggLocation> Locations = new List<AggLocation>();
        }

        // 批量执行中的单个来源
        sealed class PendingStep
        {
            public ContainerRef Source;
            public int Count;
        }

        // 待确认的移动（整堆或跨容器集中）
        sealed class PendingTransfer
        {
            public ContainerRef Target;
            public int ItemId;
            public int Rank;
            public string ItemName;
            public int Total;
            public string BlockReason;
            public readonly List<PendingStep> Steps = new List<PendingStep>();

            // 预检阶段被跳过的来源说明
            public readonly List<string> Skipped = new List<string>();
        }

        // 面板是否可见
        bool _visible;

        // 当前模式：0 = 背包<->容器，1 = 跨容器集中
        int _mode;

        // 容器列表（含随身背包）
        List<ContainerRef> _containers = new List<ContainerRef>();

        // 容器键 -> 读取快照
        readonly Dictionary<string, ContainerSnapshot> _snapshots = new Dictionary<string, ContainerSnapshot>(StringComparer.OrdinalIgnoreCase);

        // 聚合结果
        List<AggRow> _aggRows = new List<AggRow>();

        // 扫描提示
        List<string> _notes = new List<string>();

        // 当前选中/归拢的目标容器键
        string _selectedKey;

        // 聚合行展开状态
        readonly HashSet<string> _expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 三处列表状态
        readonly ColumnState _colInv = new ColumnState();
        readonly ColumnState _colBox = new ColumnState();
        readonly ColumnState _colAgg = new ColumnState();

        // 待确认操作
        PendingTransfer _pending;

        // 最近一次操作结果
        string _status = string.Empty;

        // 结果是否为失败/异常（红色显示）
        bool _statusError;

        // 解析后的快捷键
        KeyCode _hotkey = KeyCode.F9;

        // 样式
        GUIStyle _labelStyle;
        GUIStyle _buttonStyle;
        GUIStyle _boxStyle;
        GUIStyle _fieldStyle;
        GUIStyle _warnStyle;
        GUIStyle _wrapStyle;

        // 界面整体缩放系数
        float _uiScale = 1.25f;

        // 鼠标状态保存
        bool _cursorSaved;
        bool _prevCursorVisible;
        CursorLockMode _prevCursorLock;

        // 挂载日志
        void Awake()
        {
            Plugin.Logger?.LogInfo("[ui] ContainerPanel 已挂载");
        }

        // 初始化快捷键
        void Start()
        {
            var configured = Plugin.Settings.ContainerHotkey;

            // 解析失败时保留配置并由面板红字提示
            if (!Enum.TryParse(configured, true, out _hotkey))
            {
                _hotkey = KeyCode.F9;
                Plugin.Logger?.LogWarning("[ui] 容器面板快捷键解析失败，临时使用 F9（请修改 rules.json）");
            }
        }

        // 上一帧 ESC 是否处于按下状态：GetKeyDown 已被 GameEscapePatch 屏蔽，改用 GetKey 做边沿检测
        bool _escHeldLastFrame;

        // 每帧检测快捷键
        void Update()
        {
            try
            {
                // 先算 ESC 边沿，保证面板打开时能自己收到按键
                var escHeld = Input.GetKey(KeyCode.Escape);
                var escPressed = escHeld && !_escHeldLastFrame;
                _escHeldLastFrame = escHeld;

                if (Input.GetKeyDown(_hotkey))
                {
                    Toggle();
                    return;
                }

                if (!_visible)
                {
                    return;
                }

                // ESC 关闭面板
                if (escPressed)
                {
                    // 同一帧吞掉 ESC，避免触发游戏退出界面
                    CursorGuard.SwallowEscapeFrame = Time.frameCount;
                    Plugin.Logger?.LogInfo("[ui] ESC 关闭容器面板");
                    Toggle();
                    return;
                }

                // F5 刷新
                if (Input.GetKeyDown(KeyCode.F5))
                {
                    Refresh();
                    _status = "已重新扫描全图容器";
                    _statusError = false;
                }

                // F6 诊断
                if (Input.GetKeyDown(KeyCode.F6))
                {
                    ContainerScanner.RunDiagnostics();
                    _status = "诊断已写入日志";
                    _statusError = false;
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[ui] 容器面板读取按键失败: " + ex.Message);
            }
        }

        // 打开/关闭面板
        void Toggle()
        {
            _visible = !_visible;

            // 通知光标守卫当前面板状态
            CursorGuard.ContainerPanelVisible = _visible;

            if (_visible)
            {
                if (!_cursorSaved)
                {
                    _prevCursorVisible = Cursor.visible;
                    _prevCursorLock = Cursor.lockState;
                    _cursorSaved = true;
                }

                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;

                // 每次打开都重新读一遍，避免展示过期数量
                Refresh();
            }
            else
            {
                if (_cursorSaved)
                {
                    Cursor.visible = _prevCursorVisible;
                    Cursor.lockState = _prevCursorLock;
                    _cursorSaved = false;
                }
            }
        }

        // 重新扫描容器与内容
        void Refresh()
        {
            try
            {
                _snapshots.Clear();
                _containers = ContainerInventory.ListContainers(out _notes);

                foreach (var container in _containers)
                {
                    _snapshots[container.Key] = ContainerInventory.Read(container);
                }

                _aggRows = BuildAggregate();
                _pending = null;

                if (_containers.Count == 0 && _notes.Count > 0)
                {
                    _status = string.Join("；", _notes);
                    _statusError = true;
                }
            }
            catch (Exception ex)
            {
                _containers = new List<ContainerRef>();
                _aggRows = new List<AggRow>();
                _status = "扫描失败：" + ex.Message;
                _statusError = true;
                Plugin.Logger?.LogError("[ui] 容器扫描失败: " + ex);
            }
        }

        // 从快照聚合出全图物品总量与分布
        List<AggRow> BuildAggregate()
        {
            var dict = new Dictionary<string, AggRow>(StringComparer.OrdinalIgnoreCase);

            foreach (var snapshot in _snapshots.Values)
            {
                if (snapshot == null || !string.IsNullOrEmpty(snapshot.Error))
                {
                    continue;
                }

                // 同一容器内同 id+rank 的多个堆叠合并成一个位置
                foreach (var group in snapshot.Stacks.GroupBy(s => s.Id + ":" + s.Rank))
                {
                    var first = group.First();

                    if (!dict.TryGetValue(group.Key, out var row))
                    {
                        row = new AggRow { Key = group.Key, Id = first.Id, Rank = first.Rank, Name = first.Name };
                        dict[group.Key] = row;
                    }

                    var num = group.Sum(s => s.Num);
                    row.Locations.Add(new AggLocation { Container = snapshot.Ref, Num = num });
                    row.Total += num;
                }
            }

            return dict.Values
                .OrderByDescending(r => r.Total)
                .ThenBy(r => r.Name, StringComparer.Ordinal)
                .ToList();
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
                _fieldStyle = new GUIStyle(GUI.skin.textField);

                _warnStyle = new GUIStyle(GUI.skin.label);
                _warnStyle.normal.textColor = new Color(1f, 0.32f, 0.28f);
                _warnStyle.wordWrap = true;

                _wrapStyle = new GUIStyle(GUI.skin.label);
                _wrapStyle.normal.textColor = Color.white;
                _wrapStyle.wordWrap = true;
            }

            // 每次按当前缩放系数更新字号
            _labelStyle.fontSize = Mathf.RoundToInt(16f * _uiScale);
            _buttonStyle.fontSize = Mathf.RoundToInt(16f * _uiScale);
            _boxStyle.fontSize = Mathf.RoundToInt(18f * _uiScale);
            _fieldStyle.fontSize = Mathf.RoundToInt(16f * _uiScale);
            _warnStyle.fontSize = Mathf.RoundToInt(15f * _uiScale);
            _wrapStyle.fontSize = Mathf.RoundToInt(15f * _uiScale);
        }

        // 按缩放系数换算矩形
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
                _uiScale = Mathf.Clamp(Screen.height / 1080f, 1.25f, 2.5f);
                EnsureStyles();

                var sw = Screen.width / _uiScale;
                var sh = Screen.height / _uiScale;

                var pw = Mathf.Min(sw - 40f, 1220f);
                var ph = Mathf.Min(sh - 40f, 840f);
                var px = (sw - pw) * 0.5f;
                var py = (sh - ph) * 0.5f;

                GUI.Box(R(px, py, pw, ph), "容器快速存取（F9）", _boxStyle);

                var cx = px + 16f;
                var cy = py + 38f;
                var cw = pw - 32f;

                if (!string.IsNullOrEmpty(Plugin.HotkeyConflictMessage))
                {
                    GUI.Label(R(cx, cy, cw, 30f), "【警告】" + Plugin.HotkeyConflictMessage, _warnStyle);
                    cy += 34f;
                }

                DrawTabs(cx, cy, cw);
                cy += 42f;

                var contentBottom = py + ph - 104f;

                if (_mode == 0)
                {
                    DrawMode1(cx, cy, cw, contentBottom);
                }
                else
                {
                    DrawMode2(cx, cy, cw, contentBottom);
                }

                DrawStatus(cx, py + ph - 96f, cw);

                if (GUI.Button(R(cx, py + ph - 48f, 100f, 36f), "关闭", _buttonStyle))
                {
                    Toggle();
                }

                GUI.Label(R(cx + 110f, py + ph - 48f, cw - 110f, 36f),
                    "单件直接执行；整堆/集中先只读预检并二次确认；每次移动后回读校验", _labelStyle);
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogError("[ui] 容器面板 OnGUI 异常: " + ex);
            }
        }

        // 顶部页签与工具按钮
        void DrawTabs(float cx, float cy, float cw)
        {
            if (GUI.Button(R(cx, cy, 196f, 34f), (_mode == 0 ? "● " : "") + "模式一 背包 ↔ 容器", _buttonStyle))
            {
                _mode = 0;
                _pending = null;
            }

            if (GUI.Button(R(cx + 204f, cy, 196f, 34f), (_mode == 1 ? "● " : "") + "模式二 跨容器集中", _buttonStyle))
            {
                _mode = 1;
                _pending = null;
            }

            if (GUI.Button(R(cx + 412f, cy, 88f, 34f), "刷新(F5)", _buttonStyle))
            {
                Refresh();
                _status = "已重新扫描全图容器";
                _statusError = false;
            }

            if (GUI.Button(R(cx + 506f, cy, 88f, 34f), "诊断(F6)", _buttonStyle))
            {
                ContainerScanner.RunDiagnostics();
                _status = "诊断已写入日志";
                _statusError = false;
            }

            var readable = _containers.Count(c => c.Readable);
            var summary = "容器 " + _containers.Count + " 个（可读 " + readable + "）/ 物品种类 " + _aggRows.Count;
            GUI.Label(R(cx + 604f, cy, cw - 604f, 34f), summary, _labelStyle);
        }

        // 模式一：背包与选中容器双向移动
        void DrawMode1(float cx, float cy, float cw, float contentBottom)
        {
            var boxes = _containers.Where(c => c.Kind == ContainerKind.StorageBox).ToList();
            var box = SelectedBox(boxes);

            // 目标容器选择行
            GUI.Label(R(cx, cy, 80f, 34f), "目标容器", _labelStyle);

            if (GUI.Button(R(cx + 84f, cy, 34f, 34f), "◀", _buttonStyle))
            {
                CycleBox(boxes, -1);
                box = SelectedBox(boxes);
            }

            GUI.Box(R(cx + 124f, cy, 400f, 34f), box == null ? "（没有可用容器）" : box.DisplayName, _boxStyle);

            if (GUI.Button(R(cx + 530f, cy, 34f, 34f), "▶", _buttonStyle))
            {
                CycleBox(boxes, 1);
                box = SelectedBox(boxes);
            }

            if (box != null)
            {
                var info = "场景 " + Display(box.SceneName) + "  位置 " + Display(box.Position);
                if (!box.Readable)
                {
                    GUI.Label(R(cx + 574f, cy, cw - 574f, 34f), "【不可读】" + box.ReadError, _warnStyle);
                }
                else
                {
                    GUI.Label(R(cx + 574f, cy, cw - 574f, 34f), info, _labelStyle);
                }
            }

            cy += 44f;

            var invSnapshot = SnapshotOf(_containers.FirstOrDefault(c => c.IsInventory));
            var boxSnapshot = SnapshotOf(box);
            var colW = 560f;
            var leftX = cx;
            var rightX = cx + 584f;
            var listTop = cy + 66f;

            // 待确认条占用底部空间
            var listBottom = contentBottom;
            if (_pending != null)
            {
                listBottom = contentBottom - 76f;
            }

            var listHeight = Mathf.Max(0f, listBottom - listTop);

            DrawColumnHeader(leftX, cy, colW, "随身背包", invSnapshot, _colInv);
            DrawColumnHeader(rightX, cy, colW, box == null ? "未选择容器" : box.DisplayName, boxSnapshot, _colBox);

            DrawStackHeader(leftX, cy + 34f);
            DrawStackHeader(rightX, cy + 34f);

            DrawStackList(leftX, listTop, colW, listHeight, invSnapshot, _colInv, true, box);
            DrawStackList(rightX, listTop, colW, listHeight, boxSnapshot, _colBox, false, box);

            if (_pending != null)
            {
                DrawPendingBarMode1(cx, contentBottom - 72f, cw);
            }
        }

        // 模式二：跨容器集中
        void DrawMode2(float cx, float cy, float cw, float contentBottom)
        {
            var boxes = _containers.Where(c => c.Kind == ContainerKind.StorageBox).ToList();
            var box = SelectedBox(boxes);

            GUI.Label(R(cx, cy, 80f, 34f), "归拢目标", _labelStyle);

            if (GUI.Button(R(cx + 84f, cy, 34f, 34f), "◀", _buttonStyle))
            {
                CycleBox(boxes, -1);
                box = SelectedBox(boxes);
            }

            GUI.Box(R(cx + 124f, cy, 400f, 34f), box == null ? "（没有可用容器）" : box.DisplayName, _boxStyle);

            if (GUI.Button(R(cx + 530f, cy, 34f, 34f), "▶", _buttonStyle))
            {
                CycleBox(boxes, 1);
                box = SelectedBox(boxes);
            }

            GUI.Label(R(cx + 574f, cy, cw - 574f, 34f),
                "「归拢」收到上面的目标容器，「取背包」收到随身背包", _labelStyle);

            cy += 44f;

            // 表头 + 搜索 + 排序
            var headerY = cy;
            GUI.Label(R(cx, headerY, 320f, 26f), "物品", _labelStyle);
            GUI.Label(R(cx + 330f, headerY, 80f, 26f), "全图总量", _labelStyle);
            GUI.Label(R(cx + 424f, headerY, 70f, 26f), "位置数", _labelStyle);
            GUI.Label(R(cx + 504f, headerY, 200f, 26f), "操作", _labelStyle);

            _colAgg.Search = GUI.TextField(R(cx + cw - 340f, headerY - 2f, 210f, 30f), _colAgg.Search ?? string.Empty, _fieldStyle);

            if (GUI.Button(R(cx + cw - 124f, headerY - 2f, 124f, 30f), SortLabel(_colAgg.Sort), _buttonStyle))
            {
                _colAgg.Sort = (_colAgg.Sort + 1) % 3;
            }

            var listTop = cy + 34f;
            var listBottom = contentBottom;
            if (_pending != null)
            {
                listBottom = contentBottom - 196f;
            }

            DrawAggregateList(cx, listTop, cw, Mathf.Max(0f, listBottom - listTop), box);

            if (_pending != null)
            {
                DrawPendingBarMode2(cx, contentBottom - 192f, cw);
            }
        }

        // 列头部：标题 + 搜索 + 排序
        void DrawColumnHeader(float x, float y, float w, string title, ContainerSnapshot snapshot, ColumnState state)
        {
            var countText = string.Empty;
            if (snapshot != null && string.IsNullOrEmpty(snapshot.Error))
            {
                countText = "  " + snapshot.Stacks.Count + " 堆";
            }

            GUI.Label(R(x, y, 190f, 30f), ShortName(title) + countText, _labelStyle);

            state.Search = GUI.TextField(R(x + 196f, y, 176f, 30f), state.Search ?? string.Empty, _fieldStyle);

            if (GUI.Button(R(x + 380f, y, 100f, 30f), SortLabel(state.Sort), _buttonStyle))
            {
                state.Sort = (state.Sort + 1) % 3;
            }

            if (snapshot != null && !string.IsNullOrEmpty(snapshot.Error))
            {
                GUI.Label(R(x + 488f, y, w - 488f, 30f), "不可读", _warnStyle);
            }
        }

        // 物品列表表头
        void DrawStackHeader(float x, float y)
        {
            GUI.Label(R(x, y, 336f, 26f), "物品", _labelStyle);
            GUI.Label(R(x + 336f, y, 70f, 26f), "数量", _labelStyle);
            GUI.Label(R(x + 406f, y, 154f, 26f), "操作", _labelStyle);
        }

        // 物品列表
        void DrawStackList(float x, float y, float w, float h, ContainerSnapshot snapshot, ColumnState state, bool isLeft, ContainerRef box)
        {
            if (snapshot == null)
            {
                GUI.Label(R(x, y, w, 30f), "未扫描", _labelStyle);
                return;
            }

            if (!string.IsNullOrEmpty(snapshot.Error))
            {
                GUI.Label(R(x, y, w, 60f), "读取失败：" + snapshot.Error + "（本次操作会跳过该容器）", _warnStyle);
                return;
            }

            var rows = SortStacks(snapshot.Stacks, state.Sort, state.Search);
            var rowHeight = 30f;
            var visible = Mathf.FloorToInt(h / rowHeight);

            // 滚轮
            if (Event.current.type == EventType.ScrollWheel && R(x, y, w, h).Contains(Event.current.mousePosition))
            {
                state.Scroll = Mathf.Clamp(
                    state.Scroll + Event.current.delta.y * rowHeight * 1.5f,
                    0f,
                    Mathf.Max(0f, rows.Count * rowHeight - h));
                Event.current.Use();
            }

            var start = Mathf.FloorToInt(state.Scroll / rowHeight);
            var drawY = y;
            var drawn = 0;

            for (var i = start; i < rows.Count && drawn < visible; i++)
            {
                var stack = rows[i];

                GUI.Label(R(x, drawY, 336f, rowHeight), stack.Name, _labelStyle);
                GUI.Label(R(x + 336f, drawY, 70f, rowHeight), stack.Num.ToString(), _labelStyle);

                // 单件直接移动
                if (GUI.Button(R(x + 406f, drawY, 72f, rowHeight - 2f), isLeft ? "存1" : "取1", _buttonStyle))
                {
                    ExecuteStackMove(stack, 1, isLeft, box);
                }

                // 整堆需二次确认
                if (GUI.Button(R(x + 482f, drawY, 72f, rowHeight - 2f), isLeft ? "存全" : "取全", _buttonStyle))
                {
                    PrepareFullStackMove(stack, isLeft, box);
                }

                drawY += rowHeight;
                drawn++;
            }

            if (rows.Count == 0)
            {
                GUI.Label(R(x, y, w, rowHeight),
                    string.IsNullOrEmpty(state.Search) ? "（空）" : "没有匹配的物品", _labelStyle);
            }
        }

        // 聚合列表
        void DrawAggregateList(float cx, float y, float cw, float h, ContainerRef targetBox)
        {
            var rows = FilterAggregate(_colAgg.Search);
            var rowHeight = 30f;
            var lineHeight = 22f;

            // 计算每行高度与偏移
            var offsets = new List<float>(rows.Count);
            var acc = 0f;
            foreach (var row in rows)
            {
                offsets.Add(acc);
                acc += rowHeight;
                if (_expanded.Contains(row.Key))
                {
                    acc += DetailHeight(row, lineHeight);
                }
            }

            var totalHeight = acc;

            // 滚轮
            if (Event.current.type == EventType.ScrollWheel && R(cx, y, cw, h).Contains(Event.current.mousePosition))
            {
                _colAgg.Scroll = Mathf.Clamp(
                    _colAgg.Scroll + Event.current.delta.y * rowHeight * 1.5f,
                    0f,
                    Mathf.Max(0f, totalHeight - h));
                Event.current.Use();
            }

            _colAgg.Scroll = Mathf.Clamp(_colAgg.Scroll, 0f, Mathf.Max(0f, totalHeight - h));

            var drawY = y - _colAgg.Scroll;

            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var expanded = _expanded.Contains(row.Key);
                var height = rowHeight + (expanded ? DetailHeight(row, lineHeight) : 0f);

                // 完全在视口下方时结束
                if (drawY > y + h)
                {
                    break;
                }

                // 完全在视口上方时跳过
                if (drawY + height >= y)
                {
                    var ry = drawY;

                    if (GUI.Button(R(cx, ry, 26f, rowHeight - 2f), expanded ? "▼" : "▶", _buttonStyle))
                    {
                        if (expanded)
                        {
                            _expanded.Remove(row.Key);
                        }
                        else
                        {
                            _expanded.Add(row.Key);
                        }

                        expanded = !expanded;
                    }

                    GUI.Label(R(cx + 32f, ry, 288f, rowHeight), row.Name, _labelStyle);
                    GUI.Label(R(cx + 330f, ry, 80f, rowHeight), row.Total.ToString(), _labelStyle);
                    GUI.Label(R(cx + 424f, ry, 70f, rowHeight), row.Locations.Count.ToString(), _labelStyle);

                    if (GUI.Button(R(cx + 504f, ry, 96f, rowHeight - 2f), "归拢", _buttonStyle))
                    {
                        PrepareGather(row, targetBox);
                    }

                    if (GUI.Button(R(cx + 606f, ry, 110f, rowHeight - 2f), "取背包", _buttonStyle))
                    {
                        PrepareGather(row, _containers.FirstOrDefault(c => c.IsInventory));
                    }

                    drawY += rowHeight;

                    // 展开的位置明细
                    if (expanded)
                    {
                        var detailH = DetailHeight(row, lineHeight);
                        GUI.Box(R(cx + 8f, drawY, cw - 16f, detailH), "");

                        var dy = drawY + 3f;
                        var shown = 0;

                        foreach (var location in row.Locations)
                        {
                            if (shown >= 6)
                            {
                                GUI.Label(R(cx + 16f, dy, 400f, lineHeight), "…… 其余 " + (row.Locations.Count - shown) + " 处未显示", _labelStyle);
                                break;
                            }

                            var label = ShortName(location.Container.DisplayName);
                            GUI.Label(R(cx + 16f, dy, 520f, lineHeight), label, _labelStyle);
                            GUI.Label(R(cx + 520f, dy, 100f, lineHeight), location.Num.ToString(), _labelStyle);

                            dy += lineHeight;
                            shown++;
                        }

                        drawY += detailH;
                    }
                }
                else
                {
                    drawY += height;
                }
            }

            if (rows.Count == 0)
            {
                GUI.Label(R(cx, y, cw, rowHeight),
                    string.IsNullOrEmpty(_colAgg.Search) ? "没有读到任何容器物品，请按 F6 诊断" : "没有匹配的物品", _labelStyle);
            }
        }

        // 展开明细的高度
        float DetailHeight(AggRow row, float lineHeight)
        {
            var lines = Math.Min(row.Locations.Count, 6);
            if (row.Locations.Count > 6)
            {
                lines++;
            }

            return 6f + lines * lineHeight;
        }

        // 模式一的待确认条
        void DrawPendingBarMode1(float cx, float y, float cw)
        {
            GUI.Box(R(cx, y, cw, 68f), "");

            var pending = _pending;
            var source = pending.Steps.Count > 0 ? pending.Steps[0].Source : null;
            var text = "确认把 " + pending.ItemName + " × " + pending.Total
                + " 从 " + (source == null ? "?" : ShortName(source.DisplayName))
                + " 移到 " + ShortName(pending.Target.DisplayName) + "？";

            if (!string.IsNullOrEmpty(pending.BlockReason))
            {
                text += "\n预检未通过：" + pending.BlockReason;
                GUI.Label(R(cx + 8f, y + 4f, cw - 440f, 60f), text, _warnStyle);
            }
            else
            {
                text += "\n预检通过：来源数量与目标容量均已只读核对";
                GUI.Label(R(cx + 8f, y + 4f, cw - 440f, 60f), text, _wrapStyle);
            }

            if (string.IsNullOrEmpty(pending.BlockReason))
            {
                if (GUI.Button(R(cx + cw - 420f, y + 16f, 200f, 36f), "确认执行", _buttonStyle))
                {
                    ExecutePending();
                }
            }

            if (GUI.Button(R(cx + cw - 208f, y + 16f, 200f, 36f), "取消", _buttonStyle))
            {
                _pending = null;
                _status = "已取消本次操作";
                _statusError = false;
            }
        }

        // 模式二的预检与确认条
        void DrawPendingBarMode2(float cx, float y, float cw)
        {
            GUI.Box(R(cx, y, cw, 188f), "");

            var pending = _pending;

            GUI.Label(R(cx + 8f, y + 6f, cw - 16f, 26f),
                "只读预检：将把 " + pending.ItemName + " 合计 " + pending.Total + " 件集中到 " + ShortName(pending.Target.DisplayName), _labelStyle);

            var detail = string.Join("；", pending.Steps.Select(s => ShortName(s.Source.DisplayName) + " " + s.Count + " 件"));
            GUI.Label(R(cx + 8f, y + 34f, cw - 16f, 48f), "来源：" + detail, _wrapStyle);

            // 预检阶段跳过的容器要如实说明原因
            if (pending.Skipped.Count > 0)
            {
                GUI.Label(R(cx + 8f, y + 84f, cw - 16f, 24f), "已跳过：" + string.Join("；", pending.Skipped), _warnStyle);
            }
            else
            {
                GUI.Label(R(cx + 8f, y + 84f, cw - 16f, 24f), "没有不可读来源", _labelStyle);
            }

            if (!string.IsNullOrEmpty(pending.BlockReason))
            {
                GUI.Label(R(cx + 8f, y + 112f, cw - 440f, 26f), "预检未通过：" + pending.BlockReason, _warnStyle);
            }
            else
            {
                GUI.Label(R(cx + 8f, y + 112f, cw - 440f, 26f), "预检通过：确认后才会真正移动，每个来源执行后都会回读校验", _labelStyle);
            }

            if (string.IsNullOrEmpty(pending.BlockReason))
            {
                if (GUI.Button(R(cx + cw - 420f, y + 140f, 200f, 36f), "确认执行", _buttonStyle))
                {
                    ExecutePending();
                }
            }

            if (GUI.Button(R(cx + cw - 208f, y + 140f, 200f, 36f), "取消", _buttonStyle))
            {
                _pending = null;
                _status = "已取消本次操作";
                _statusError = false;
            }
        }

        // 底部状态栏
        void DrawStatus(float cx, float y, float cw)
        {
            GUI.Box(R(cx, y, cw, 40f), "");
            GUI.Label(R(cx + 6f, y + 2f, cw - 12f, 36f), _status, _statusError ? _warnStyle : _wrapStyle);
        }

        // 单件移动：直接执行
        void ExecuteStackMove(ContainerStack stack, int count, bool isLeft, ContainerRef box)
        {
            if (box == null)
            {
                _status = "请先选择目标容器";
                _statusError = true;
                return;
            }

            var inventory = _containers.FirstOrDefault(c => c.IsInventory);
            var source = isLeft ? inventory : box;
            var target = isLeft ? box : inventory;

            if (source == null || target == null)
            {
                _status = "来源或目标容器不存在";
                _statusError = true;
                return;
            }

            var outcome = ContainerTransferService.Move(source, target, stack.Id, stack.Rank, count);

            _status = (outcome.Success ? "✔ " : "✘ ") + stack.Name + " × " + count
                + "：" + outcome.Message + " | " + outcome.Verification;
            _statusError = !outcome.Success;

            // 重新读一遍，界面上的数量必须来自回读而不是本地推算
            Refresh();
        }

        // 整堆移动：只读预检后进入二次确认
        void PrepareFullStackMove(ContainerStack stack, bool isLeft, ContainerRef box)
        {
            if (box == null)
            {
                _status = "请先选择目标容器";
                _statusError = true;
                return;
            }

            var inventory = _containers.FirstOrDefault(c => c.IsInventory);
            var source = isLeft ? inventory : box;
            var target = isLeft ? box : inventory;

            if (source == null || target == null)
            {
                _status = "来源或目标容器不存在";
                _statusError = true;
                return;
            }

            var pending = new PendingTransfer
            {
                Target = target,
                ItemId = stack.Id,
                Rank = stack.Rank,
                ItemName = stack.Name,
                Total = stack.Num
            };

            pending.Steps.Add(new PendingStep { Source = source, Count = stack.Num });

            // 目标容量只读预检
            pending.BlockReason = ContainerTransferService.CheckTargetCapacity(SnapshotOf(target), stack.Id, stack.Rank);

            _pending = pending;

            if (!string.IsNullOrEmpty(pending.BlockReason))
            {
                _status = "预检未通过：" + pending.BlockReason;
                _statusError = true;
            }
            else
            {
                _status = "已生成整堆移动预检，请确认后执行";
                _statusError = false;
            }
        }

        // 跨容器集中：列出各来源与合计后进入二次确认
        void PrepareGather(AggRow row, ContainerRef target)
        {
            if (target == null)
            {
                _status = "请先选择归拢目标容器";
                _statusError = true;
                return;
            }

            var pending = new PendingTransfer
            {
                Target = target,
                ItemId = row.Id,
                Rank = row.Rank,
                ItemName = row.Name
            };

            foreach (var location in row.Locations)
            {
                if (location.Container == null || location.Container.Key == target.Key)
                {
                    continue;
                }

                if (location.Num <= 0)
                {
                    continue;
                }

                // 读不到的容器跳过，但要在预检里说明原因
                if (!location.Container.Readable)
                {
                    pending.Skipped.Add(ShortName(location.Container.DisplayName)
                        + "（" + (string.IsNullOrEmpty(location.Container.ReadError) ? "不可读" : location.Container.ReadError) + "）");
                    continue;
                }

                pending.Steps.Add(new PendingStep { Source = location.Container, Count = location.Num });
                pending.Total += location.Num;
            }

            if (pending.Total <= 0)
            {
                _pending = null;
                _status = "目标容器已包含全部 " + row.Name + "，没有其他来源可归拢";
                _statusError = false;
                return;
            }

            pending.BlockReason = ContainerTransferService.CheckTargetCapacity(SnapshotOf(target), row.Id, row.Rank);

            _pending = pending;
            _status = "已生成集中预检（" + pending.Steps.Count + " 个来源，合计 " + pending.Total + " 件），确认后执行";
            _statusError = !string.IsNullOrEmpty(pending.BlockReason);
        }

        // 执行待确认操作：逐个来源移动，失败只跳过不中断
        void ExecutePending()
        {
            var pending = _pending;
            if (pending == null || !string.IsNullOrEmpty(pending.BlockReason))
            {
                _pending = null;
                return;
            }

            var results = new List<string>();
            var moved = 0;
            var failed = 0;

            foreach (var step in pending.Steps)
            {
                var outcome = ContainerTransferService.Move(step.Source, pending.Target, pending.ItemId, pending.Rank, step.Count);

                if (outcome.Success)
                {
                    moved += outcome.Moved;
                }
                else
                {
                    failed++;
                }

                results.Add((outcome.Success ? "✓ " : "✗ ") + ShortName(step.Source.DisplayName)
                    + " " + outcome.Moved + " 件：" + outcome.Message);
            }

            var detail = string.Join("；", results);
            _status = "集中 " + pending.ItemName + " → " + ShortName(pending.Target.DisplayName)
                + "：共移动 " + moved + " 件"
                + (failed > 0 ? "，失败/异常 " + failed + " 处" : "")
                + "。" + detail;
            _statusError = failed > 0;

            Plugin.Logger?.LogInfo("[transfer] " + _status);

            _pending = null;

            // 回读刷新，界面数量以游戏真实数据为准
            Refresh();
        }

        // 取快照
        ContainerSnapshot SnapshotOf(ContainerRef container)
        {
            if (container == null)
            {
                return null;
            }

            return _snapshots.TryGetValue(container.Key, out var snapshot)
                ? snapshot
                : ContainerInventory.Read(container);
        }

        // 当前选中的储物箱
        ContainerRef SelectedBox(List<ContainerRef> boxes)
        {
            if (boxes == null || boxes.Count == 0)
            {
                _selectedKey = null;
                return null;
            }

            var selected = boxes.FirstOrDefault(c => c.Key == _selectedKey);
            if (selected == null)
            {
                selected = boxes[0];
                _selectedKey = selected.Key;
            }

            return selected;
        }

        // 切换选中的储物箱
        void CycleBox(List<ContainerRef> boxes, int delta)
        {
            if (boxes == null || boxes.Count == 0)
            {
                return;
            }

            var index = boxes.FindIndex(c => c.Key == _selectedKey);
            if (index < 0)
            {
                index = 0;
            }

            index = (index + delta + boxes.Count) % boxes.Count;
            _selectedKey = boxes[index].Key;
            _pending = null;
        }

        // 过滤并排序堆叠
        static List<ContainerStack> SortStacks(IEnumerable<ContainerStack> stacks, int sort, string search)
        {
            IEnumerable<ContainerStack> query = stacks;

            if (!string.IsNullOrEmpty(search))
            {
                query = query.Where(s => s.Name != null && s.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            switch (sort)
            {
                case 0:
                    query = query.OrderBy(s => s.Name, StringComparer.Ordinal).ThenByDescending(s => s.Num);
                    break;
                case 2:
                    query = query.OrderBy(s => s.Num).ThenBy(s => s.Name, StringComparer.Ordinal);
                    break;
                default:
                    query = query.OrderByDescending(s => s.Num).ThenBy(s => s.Name, StringComparer.Ordinal);
                    break;
            }

            return query.ToList();
        }

        // 过滤并排序聚合行
        List<AggRow> FilterAggregate(string search)
        {
            IEnumerable<AggRow> query = _aggRows;

            if (!string.IsNullOrEmpty(search))
            {
                query = query.Where(r => r.Name != null && r.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            switch (_colAgg.Sort)
            {
                case 0:
                    query = query.OrderBy(r => r.Name, StringComparer.Ordinal).ThenByDescending(r => r.Total);
                    break;
                case 2:
                    query = query.OrderBy(r => r.Total).ThenBy(r => r.Name, StringComparer.Ordinal);
                    break;
                default:
                    query = query.OrderByDescending(r => r.Total).ThenBy(r => r.Name, StringComparer.Ordinal);
                    break;
            }

            return query.ToList();
        }

        // 排序按钮文案
        static string SortLabel(int sort)
        {
            switch (sort)
            {
                case 0:
                    return "排序:名称";
                case 2:
                    return "排序:数量↑";
                default:
                    return "排序:数量↓";
            }
        }

        // 容器名去掉场景前缀，避免过长
        static string ShortName(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return "-";
            }

            var index = name.IndexOf('(');
            if (index > 0)
            {
                return name.Substring(0, index);
            }

            return name;
        }

        // 空值显示短横线
        static string Display(string value)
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
            CursorGuard.ContainerPanelVisible = false;

            if (_cursorSaved)
            {
                Cursor.visible = _prevCursorVisible;
                Cursor.lockState = _prevCursorLock;
            }
        }
    }
}
