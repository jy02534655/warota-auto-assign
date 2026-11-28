using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace WarotaAutoAssign.Core
{
    // 写回 API 的可信度等级
    internal enum WriteConfidence
    {
        // 纯猜测：只允许在诊断里尝试
        Guess = 0,
        // 路径已确认：只允许单行执行
        PathOnly = 1,
        // 原生路径 + 回读一致：允许批量执行
        Verified = 2
    }

    // 单个写回单元（派工或换帽）的结果
    internal sealed class WriteResult
    {
        // 是否成功且回读一致
        public bool Ok;

        // 调用成功但回读不一致，视为部分成功
        public bool Partial;

        // 本次调用后的可信度
        public WriteConfidence Confidence;

        // 展示说明
        public string Message;

        // 帽子三项回读
        public bool HatTypeOk;
        public bool ItemIdOk;
        public bool InventoryOk;
        public int InventoryDelta;

        // 派工腾位时被游戏侧清掉的旧占用者（供 ApplyLocal 同步本地快照、清零其地址）
        public List<VillagerSnapshot> Displaced;
    }

    // 一次岗位分配的结果：派工与换帽分开
    internal sealed class ApplyResult
    {
        public bool WorkOk;
        public string WorkMessage;

        // 换帽是否按规则跳过（锁帽、岗位无帽）
        public bool HatSkipped;
        public bool HatOk;
        public string HatMessage;

        // 派工腾位时被清掉的旧占用者，ApplyLocal 据此维护本地占用不变量
        public List<VillagerSnapshot> Displaced;

        // 两个单元都成功（跳过的换帽视为通过）
        public bool Ok { get { return WorkOk && (HatSkipped || HatOk); } }

        // 行内展示：派工 ✓ / 换帽 ✗ 库存不足
        public string Message
        {
            get
            {
                var work = "派工 " + (WorkOk ? "✓" : "✗ " + (string.IsNullOrEmpty(WorkMessage) ? "失败" : WorkMessage));
                var hat = HatSkipped
                    ? "换帽 - " + (string.IsNullOrEmpty(HatMessage) ? "已跳过" : HatMessage)
                    : "换帽 " + (HatOk ? "✓" : "✗ " + (string.IsNullOrEmpty(HatMessage) ? "失败" : HatMessage));
                return work + " / " + hat;
            }
        }
    }

    // 执行层：只调用游戏自己的入口方法，不直接写字段
    internal static class AssignService
    {
        // 派工候选方法名：Field.SetWorkPlace(Chara, ObjectData) 是游戏自己的派工入口
        static readonly string[] WorkMethodNames = { "SetWorkPlace", "SetWorkplace" };

        // 解绑候选方法名：Field.ClearWorkPlace(Chara)
        static readonly string[] ClearMethodNames = { "ClearWorkPlace", "ClearWorkplace" };

        // 换帽候选方法名（都是游戏自己的公开方法，按参数自动匹配）
        static readonly string[] HatMethodNames =
        {
            "AutoChangeHat", "ChangeEquipHat", "SetEquipHatItemId", "ChangeHat", "EquipHatOnVillager", "SetVillagerEquipHat", "ActVillagerEquipHat"
        };

        // 会话内可信度：验证通过后提升，批量应用据此放行
        // 派工与换帽的方法路径都已通过元数据确认，因此初始为“仅路径确认”（允许单行）
        public static WriteConfidence WorkConfidence { get; private set; } = WriteConfidence.PathOnly;
        public static WriteConfidence HatConfidence { get; private set; } = WriteConfidence.PathOnly;

        // 可信度中文名，便于状态栏展示
        public static string ConfidenceLabel(WriteConfidence confidence)
        {
            switch (confidence)
            {
                case WriteConfidence.Verified: return "可信";
                case WriteConfidence.PathOnly: return "仅路径";
                default: return "未验证";
            }
        }

        // 派工：Field.SetWorkPlace + 回读岗位地址
        public static WriteResult ApplyJob(VillagerSnapshot snap, JobSlot slot)
        {
            var result = new WriteResult { Confidence = WorkConfidence };

            if (snap == null || snap.Instance == null)
            {
                result.Message = "村民实例无效";
                return result;
            }

            if (slot == null || slot.ObjectData == null)
            {
                result.Message = "岗位实例无效";
                return result;
            }

            var field = VillagerScanner.CurrentField();
            if (field == null)
            {
                result.Message = "未读到当前场景 Field";
                return result;
            }

            // 写前岗位地址，供撤销与回读比较
            var beforeKey = VillagerScanner.ReadWorkplaceKey(snap.Instance);
            // 写前游戏侧工人数，用于确认派工后目标真的登记了工人
            var workerNumBefore = VillagerScanner.ReadGameWorkerNumOf(slot.ObjectData);
            // 写前 workType：游戏是否把该村民当作“在岗”，不只看地址
            var workTypeBefore = VillagerScanner.ReadWorkType(snap.Instance);

            // 已经在目标岗位上：游戏对“无变化”的派工会返回 false，这里直接算成功；
            // 但必须回读 WorkerNum>0，否则地址对了、游戏没登记工人会漏判（评估点4）
            if (string.Equals(beforeKey, slot.Key, StringComparison.OrdinalIgnoreCase))
            {
                var workerNumNow = VillagerScanner.ReadGameWorkerNumOf(slot.ObjectData);
                if (workerNumNow > 0)
                {
                    result.Ok = true;
                    result.Confidence = WorkConfidence;
                    result.Message = "已在目标岗位，无需派工";
                    WorkConfidence = WriteConfidence.Verified;
                    return result;
                }

                // 地址已指向目标但 WorkerNum=0：游戏未登记工人，先离岗再重新派工
                Plugin.Logger?.LogWarning("[apply] 地址已在目标岗但 WorkerNum=0，先离岗再重新登记："
                    + snap.Name + " @ " + slot.Display);
                TryClearVillager(field, snap, out _);
            }

            // 派工前先释放原岗位：确保原建筑 WorkerNum 递减，避免一人两岗登记残留。
            // 原来只在失败重试时先离岗，这里提前到派工前，ownCleared 仍供失败回滚使用。
            var ownCleared = false;
            if (!string.IsNullOrEmpty(beforeKey)
                && !string.Equals(beforeKey, slot.Key, StringComparison.OrdinalIgnoreCase))
            {
                ownCleared = TryClearVillager(field, snap, out var clearErr);
                if (!ownCleared)
                {
                    Plugin.Logger?.LogWarning("[apply] 派工前释放原岗位失败：" + snap.Name
                        + " 原岗=" + beforeKey + "：" + (clearErr ?? "未知"));
                }
            }

            // 目标岗位满员时先腾一个座位：游戏会直接拒绝满员岗位的派工
            var displaced = new List<VillagerSnapshot>();
            var overflow = slot.Current.Count - slot.Capacity + 1;
            foreach (var old in slot.Current)
            {
                if (overflow <= 0)
                {
                    break;
                }

                if (old == snap || ReferenceEquals(old.Instance, snap.Instance))
                {
                    continue;
                }

                if (TryClearVillager(field, old, out var clearError))
                {
                    displaced.Add(old);
                    overflow--;
                }
                else
                {
                    Plugin.Logger?.LogWarning("[apply] 腾位失败: " + old.Name + " @ " + slot.Display + "：" + clearError);
                }
            }

            // 第一次派工（原岗位已在上面释放，失败不再重复离岗，直接走下方回滚）
            var verified = TryAssignOnce(field, snap, slot.ObjectData, slot.Key, out var invoked, out var error, out var afterKey);

            // 失败：把腾掉的人放回原岗位，把自己的旧岗位恢复，避免留下烂摊子
            if (!verified)
            {
                var restored = 0;
                foreach (var old in displaced)
                {
                    if (TryAssignOnce(field, old, slot.ObjectData, slot.Key, out _, out _, out _))
                    {
                        restored++;
                    }
                }

                if (ownCleared && !string.IsNullOrEmpty(beforeKey))
                {
                    TryRestoreToKey(field, snap, beforeKey);
                }

                result.Ok = false;
                result.Partial = invoked;
                result.Message = BuildWorkFailure(error, invoked, afterKey, displaced.Count, restored, ownCleared);
                // 游戏侧工人数大于本地占用时，大概率是隐藏占用，补进结论
                if (slot.GameWorkerNum > slot.Current.Count)
                {
                    result.Message += "；游戏侧工人=" + slot.GameWorkerNum + "，本地扫描 " + slot.Current.Count + "，疑似隐藏占用";
                }
                Plugin.Logger?.LogWarning("[apply] 派工失败 " + snap.Name + " → " + slot.Display
                    + " | 原岗位=" + (beforeKey ?? "无")
                    + " | 接口返回=" + (invoked ? "true" : "false")
                    + " | 接口说明=" + (error ?? "无")
                    + " | 回读=" + (afterKey ?? "无")
                    + " | " + result.Message);
                LogAssignDiagnostics(slot, snap, displaced.Count, restored, ownCleared);
                return result;
            }

            // 成功：容量超出的老占用者继续清理（腾位阶段失败留下的）
            var cleared = displaced.Select(v => v.Name).ToList();
            var stillOverflow = slot.Current.Count - displaced.Count - slot.Capacity + 1;
            foreach (var old in slot.Current)
            {
                if (stillOverflow <= 0)
                {
                    break;
                }

                if (old == snap || displaced.Contains(old))
                {
                    continue;
                }

                if (TryClearVillager(field, old, out _))
                {
                    cleared.Add(old.Name);
                    displaced.Add(old);
                    stillOverflow--;
                }
            }

            // 派工后目标 WorkerNum：读得到且仍为 0，说明游戏只记住了地址、没登记工人
            var workerNumAfter = VillagerScanner.ReadGameWorkerNumOf(slot.ObjectData);
            if (workerNumAfter == 0)
            {
                result.Ok = false;
                result.Partial = true;
                result.Message = "回读地址正确但目标 WorkerNum=0，游戏未登记工人（判为未生效）";
                Plugin.Logger?.LogWarning("[apply] 派工未生效 " + snap.Name + " → " + slot.Display
                    + " | 回读=" + (afterKey ?? "无") + " | WorkerNum " + workerNumBefore + "→" + workerNumAfter
                    + " | 目标 key=" + slot.Key);
                return result;
            }

            result.Ok = true;
            result.Partial = false;

            // 回读一致，提升为可信，允许后续批量
            WorkConfidence = WriteConfidence.Verified;
            result.Confidence = WorkConfidence;
            result.Message = "成功" + (cleared.Count > 0 ? "（顶替 " + string.Join("、", cleared) + "）" : "");

            // 派工成功但 workType 仍为 0：游戏不认为该村民在岗，按规则补写工作类型
            var workTypeFix = EnsureWorkType(slot, snap);

            // 记录地址与 WorkerNum 的前后值，供延迟复核对照
            var workTypeAfter = VillagerScanner.ReadWorkType(snap.Instance);
            Plugin.Logger?.LogInfo("[apply] 派工回读通过 " + snap.Name + " → " + slot.Display
                + " | 目标 key=" + slot.Key + " | WorkerNum " + workerNumBefore + "→" + workerNumAfter
                + " | workType " + workTypeBefore + "→" + workTypeAfter
                + (workTypeFix == null ? string.Empty : "（" + workTypeFix + "）"));

            // 透传被腾位清掉的旧占用者，供 ApplyLocal 同步本地快照
            result.Displaced = displaced;

            // 记录撤销：只记录插件真正写成功的操作
            UndoService.PushJob(snap, slot, beforeKey, slot.Key);

            return result;
        }

        // 补写工作类型：只在派工成功且 workType 仍为 None(0) 时，按规则里的 Work 枚举写入
        // 返回 null 表示无需补写，否则返回给日志使用的结果说明
        static string EnsureWorkType(JobSlot slot, VillagerSnapshot snap)
        {
            if (snap == null || snap.Instance == null)
            {
                return null;
            }

            // 已有工作类型（游戏自己算过）就不动
            if (VillagerScanner.ReadWorkType(snap.Instance) > 0)
            {
                return null;
            }

            var workName = slot == null || slot.Rule == null ? null : slot.Rule.Work;
            if (string.IsNullOrEmpty(workName))
            {
                Plugin.Logger?.LogWarning("[apply] workType=0，但岗位无规则工作类型，未补写：" + (snap.Name ?? "?"));
                return null;
            }

            // workType 在 CharaVillager 本体上，先定位成员及其真实枚举类型
            object owner;
            Type enumType;
            if (!TryFindWorkTypeMember(snap.Instance, out owner, out enumType) || enumType == null)
            {
                Plugin.Logger?.LogWarning("[apply] 找不到 workType 成员，未补写：" + (snap.Name ?? "?"));
                return "未找到 workType 成员";
            }

            object value;
            if (!TryParseWorkEnum(enumType, workName, out value))
            {
                Plugin.Logger?.LogWarning("[apply] 工作类型枚举里没有 " + workName + "，未补写：" + (snap.Name ?? "?"));
                return "枚举缺少 " + workName;
            }

            var ok = GameReflect.Write(owner, value, "workType", "WorkType");
            var after = VillagerScanner.ReadWorkType(snap.Instance);
            Plugin.Logger?.LogInfo("[apply] 补写 workType " + (snap.Name ?? "?")
                + " | 规则=" + workName + " | 写入=" + ok + " | 回读=" + after);
            return ok ? "补写 workType→" + after : "补写 workType 失败";
        }

        // 在实例与 Status 上找 workType 成员，返回持有对象与成员类型
        static bool TryFindWorkTypeMember(object chara, out object owner, out Type memberType)
        {
            owner = null;
            memberType = null;

            for (var type = chara.GetType(); type != null; type = type.BaseType)
            {
                var field = type.GetField("workType", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (field != null)
                {
                    owner = chara;
                    memberType = field.FieldType;
                    return true;
                }

                var property = type.GetProperty("workType", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (property != null && property.CanWrite)
                {
                    owner = chara;
                    memberType = property.PropertyType;
                    return true;
                }
            }

            // 兜底：workType 也可能挂在 Status 上
            var status = VillagerScanner.ReadStatusPublic(chara);
            if (status == null)
            {
                return false;
            }

            foreach (var name in new[] { "workType", "WorkType" })
            {
                var field = status.GetType().GetField(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (field != null)
                {
                    owner = status;
                    memberType = field.FieldType;
                    return true;
                }
            }

            return false;
        }

        // 按名字解析工作类型枚举，兼容去掉 WorkType 前缀与包含匹配
        static bool TryParseWorkEnum(Type enumType, string name, out object value)
        {
            value = null;

            if (enumType == null || !enumType.IsEnum || string.IsNullOrEmpty(name))
            {
                return false;
            }

            var names = Enum.GetNames(enumType);
            var shortName = name.StartsWith("WorkType", StringComparison.OrdinalIgnoreCase)
                ? name.Substring("WorkType".Length)
                : name;

            foreach (var candidate in names)
            {
                if (string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(candidate, shortName, StringComparison.OrdinalIgnoreCase))
                {
                    value = Enum.Parse(enumType, candidate);
                    return true;
                }
            }

            foreach (var candidate in names)
            {
                if (candidate.IndexOf(shortName, StringComparison.OrdinalIgnoreCase) >= 0
                    || shortName.IndexOf(candidate, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    value = Enum.Parse(enumType, candidate);
                    return true;
                }
            }

            return false;
        }

        // 派工一次并回读：objectData 为目标岗位对象，targetKey 为期望的岗位键
        static bool TryAssignOnce(object field, VillagerSnapshot snap, object objectData, string targetKey, out bool invoked, out string error, out string afterKey)
        {
            invoked = GameReflect.TryInvoke(
                field,
                "派工",
                WorkMethodNames,
                new[] { new object[] { snap.Instance, objectData } },
                out var value,
                out error);

            // 游戏返回 false 表示这次派工被拒绝（满员、条件不满足等）
            if (invoked && value is bool accepted && !accepted)
            {
                invoked = false;
                error = "游戏拒绝派工（SetWorkPlace 返回 false）";
            }

            // 无论调用是否成功都回读一次，便于失败说明
            afterKey = VillagerScanner.ReadWorkplaceKey(snap.Instance);

            // 只有调用成功且岗位地址真的指向目标才算通过
            return invoked && string.Equals(afterKey, targetKey, StringComparison.OrdinalIgnoreCase);
        }

        // 解除某个村民的岗位，并回读确认真的解除
        static bool TryClearVillager(object field, VillagerSnapshot snap, out string error)
        {
            var invoked = GameReflect.TryInvoke(
                field,
                "解除岗位",
                ClearMethodNames,
                new[] { new object[] { snap.Instance } },
                out _,
                out error);

            return invoked && string.IsNullOrEmpty(VillagerScanner.ReadWorkplaceKey(snap.Instance));
        }

        // 按岗位键把村民恢复到原岗位（跨场景时读不到则放弃）
        static bool TryRestoreToKey(object field, VillagerSnapshot snap, string key)
        {
            foreach (var candidate in VillagerScanner.ReadWorkplaceSlots())
            {
                if (!string.Equals(candidate.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return TryAssignOnce(field, snap, candidate.ObjectData, candidate.Key, out _, out _, out _);
            }

            Plugin.Logger?.LogWarning("[apply] 原岗位不在当前场景，无法恢复: " + snap.Name + " @ " + key);
            return false;
        }

        // 派工失败时的目标详情：区分本地快照满员、游戏侧隐藏占用、与接口不可用
        static void LogAssignDiagnostics(JobSlot slot, VillagerSnapshot snap, int displaced, int restored, bool ownCleared)
        {
            var pos = slot.HasPos
                ? "(" + slot.PosX + "," + slot.PosY + "," + slot.PosZ + ")"
                : "未知";
            Plugin.Logger?.LogWarning("[apply] 目标详情 " + slot.Display + " | key=" + slot.Key
                + " | base=" + slot.BaseIdx + " | 坐标=" + pos
                + " | 容量=" + slot.Capacity + (slot.CapacityAssumed ? "(假设)" : "")
                + " | 本地占用=" + slot.Current.Count
                + " | 游戏侧工人=" + (slot.GameWorkerNum < 0 ? "未读到" : slot.GameWorkerNum.ToString())
                + " | 生活设施=" + slot.WeakFacility + " | 有工作点说明=" + slot.HasComment
                + " | 腾位=" + displaced + " | 恢复=" + restored + " | 本人离岗=" + ownCleared);

            // 游戏对象自带的工人字段（如果有）能揭示“本地没扫到但游戏侧已满”
            Plugin.Logger?.LogWarning("[apply] 目标对象 Worker 相关成员：" + GameReflect.DescribeMembers(slot.ObjectData, "Worker"));
            // 工作点类型字段：能区分“是真岗位”还是“只有 WorkerMax 的生活设施”
            Plugin.Logger?.LogWarning("[apply] 目标对象 Work 相关成员：" + GameReflect.DescribeMembers(slot.ObjectData, "Work"));
            Plugin.Logger?.LogWarning("[apply] 目标 ModelData Work 相关成员："
                + GameReflect.DescribeMembers(GameReflect.Read(slot.ObjectData, "ModelData", "modelData"), "Work"));
            Plugin.Logger?.LogWarning("[apply] 目标 Data Work 相关成员："
                + GameReflect.DescribeMembers(GameReflect.Read(slot.ObjectData, "Data", "data"), "Work"));
            // 村民对象上所有含 Work 的方法，便于确认是否存在替代派工接口
            Plugin.Logger?.LogWarning("[apply] 村民 Work 相关方法：" + GameReflect.DescribeMethods(snap.Instance, "Work"));
        }

        // 生成可读的派工失败说明
        static string BuildWorkFailure(string error, bool invoked, string afterKey, int displaced, int restored, bool ownCleared)
        {
            if (invoked)
            {
                return "调用成功但岗位地址未变化（当前 " + (afterKey ?? "无") + "）";
            }

            // 接口层面不可用（方法缺失/参数不匹配）与游戏规则拒绝要分开说明
            if (!string.IsNullOrEmpty(error) && (error.Contains("不存在方法") || error.Contains("参数无法匹配")))
            {
                return "派工接口不可用：" + error;
            }

            string reason;
            if (displaced > 0)
            {
                reason = "游戏拒绝：目标满员，腾位后仍被拒";
            }
            else if (ownCleared)
            {
                reason = "游戏拒绝：该村民离岗后仍不可派工";
            }
            else
            {
                // 不再笼统写“满员/距离/状态”：快照已排除满员与自身占岗，剩余门槛游戏未暴露
                reason = "游戏拒绝：SetWorkPlace 返回 false（快照未满员、本人无原岗位，具体门槛见诊断行）";
            }

            if (displaced > 0)
            {
                reason += "；腾位 " + displaced + " 人，" + (restored == displaced ? "已全部恢复" : "仅恢复 " + restored + " 人");
            }

            return reason;
        }

        // 换帽：按最终帽子键执行，三项回读校验
        public static WriteResult ApplyJobHat(object villager, string hatKey, RuleConfig config, VillagerSnapshot snapshotForSideEffects)
        {
            var result = new WriteResult { Confidence = HatConfidence };

            if (villager == null)
            {
                result.Message = "村民实例无效";
                return result;
            }

            if (string.IsNullOrEmpty(hatKey))
            {
                result.Message = "没有可换的帽子";
                return result;
            }

            // 目标帽型：Clear/None 表示摘帽
            var targetType = RuleConfig.HatTypeOf(hatKey);
            if (string.IsNullOrEmpty(targetType))
            {
                targetType = hatKey;
            }

            var isClearTarget = IsClearHat(targetType);

            // 写前快照：帽型、装备物品、库存、特性
            var before = VillagerScanner.ReadHatState(villager);
            var expectedItemId = VillagerScanner.ResolveHatItemId(hatKey);
            var inventoryBefore = VillagerScanner.SnapshotInventory();
            var attributesBefore = snapshotForSideEffects == null ? null : new HashSet<string>(snapshotForSideEffects.Attributes, StringComparer.OrdinalIgnoreCase);

            // 已经到位就不重复调用
            if (TypeMatches(before.TypeName, targetType) || (isClearTarget && !before.HasHat))
            {
                result.Ok = true;
                result.HatTypeOk = true;
                result.ItemIdOk = expectedItemId <= 0 || HasItem(before.ItemIds, expectedItemId);
                result.InventoryOk = true;
                result.Message = isClearTarget ? "本来就未戴帽" : "已戴 " + HatLabel(hatKey);
                result.Confidence = HatConfidence;
                return result;
            }

            // 参数变体：优先帽型名，再试布尔重载，最后试 itemId
            var variants = new List<object[]>
            {
                new object[] { targetType },
                new object[] { targetType, false },
                new object[] { targetType, true },
                new object[] { hatKey }
            };

            if (expectedItemId > 0)
            {
                variants.Add(new object[] { expectedItemId });
            }

            // 尝试目标：状态对象优先，其次角色本体，最后帽子相关子组件
            var targets = new List<object>();
            var status = VillagerScanner.ReadStatusOf(villager);
            if (status != null)
            {
                targets.Add(status);
            }

            targets.Add(villager);

            foreach (var name in new[] { "charaHat", "hat", "CharaHat", "hatData", "charaAct", "charaAI" })
            {
                var component = GameReflect.Read(villager, name);
                if (component != null && !ReferenceEquals(component, villager))
                {
                    targets.Add(component);
                }
            }

            string lastError = null;
            var invokedAny = false;
            var reached = false;
            var equipOk = false;
            var usedFallback = false;
            var attemptLog = new List<string>();

            // 装备槽索引：游戏按这个槽位识别当前帽型
            var hatIdx = status == null
                ? 0
                : ToInt(GameReflect.Read(status, "EquipHatItemIdArrayIdx", "equipHatItemIdArrayIdx"), 0);

            // 第一步：先写装备槽。
            // AutoChangeHat 会检查目标帽型是否已在装备数组里，顺序反了会一直返回 false（旧日志就是这样）
            if (status != null)
            {
                if (isClearTarget)
                {
                    if (GameReflect.TryInvoke(status, "清除帽子物品", new[] { "ClearEquipHatItemId" }, new[] { new object[] { hatIdx } }, out var clearValue, out var clearError))
                    {
                        invokedAny = true;
                        equipOk = true;
                        attemptLog.Add("ClearEquipHatItemId(" + hatIdx + ")=" + DescribeValue(clearValue));
                    }
                    else if (clearError != null)
                    {
                        lastError = clearError;
                    }
                }
                else if (expectedItemId > 0)
                {
                    if (GameReflect.TryInvoke(status, "设置帽子物品", new[] { "SetEquipHatItemId" }, new[] { new object[] { hatIdx, expectedItemId, 1 } }, out var setIdValue, out var setIdError))
                    {
                        invokedAny = true;
                        equipOk = true;
                        attemptLog.Add("SetEquipHatItemId(" + hatIdx + "," + expectedItemId + ",1)=" + DescribeValue(setIdValue));
                        GameReflect.TryInvoke(status, "设置帽子等级", new[] { "SetEquipHatItemRank" }, new[] { new object[] { hatIdx, 1 } }, out _, out _);
                    }
                    else if (setIdError != null)
                    {
                        lastError = setIdError;
                    }
                }
            }

            // 第二步：装备槽就绪后调用游戏换帽主流程
            foreach (var target in targets)
            {
                foreach (var args in variants)
                {
                    var targetName = target == status ? "Status" : (target == villager ? "Chara" : target.GetType().Name);
                    if (!GameReflect.TryInvoke(target, "换帽", HatMethodNames, new[] { args }, out var attemptValue, out var error))
                    {
                        lastError = error ?? lastError;
                        continue;
                    }

                    invokedAny = true;
                    var okReturn = !(attemptValue is bool flag) || flag;
                    attemptLog.Add(targetName + "(" + string.Join(",", args) + ")=" + (okReturn ? "True" : "False"));

                    // 返回 true 或 void 后再回读确认，避免停在无效重载上
                    if (okReturn && HatReached(villager, targetType, isClearTarget))
                    {
                        reached = true;
                        break;
                    }
                }

                if (reached)
                {
                    break;
                }
            }

            // 第三步：帽型对了但外观没刷新时，让角色重建设置模型
            if (!reached)
            {
                var refreshVariants = new[]
                {
                    new object[] { true, true, true },
                    new object[] { true, false, false }
                };

                foreach (var target in targets)
                {
                    foreach (var args in refreshVariants)
                    {
                        if (!GameReflect.TryInvoke(target, "刷新帽子", new[] { "ChangeHat", "ChangeEquipHat", "SetupEquipHatPartsModelArray" }, new[] { args }, out _, out var refreshError))
                        {
                            lastError = refreshError ?? lastError;
                            continue;
                        }

                        invokedAny = true;
                        attemptLog.Add(target.GetType().Name + "(refresh" + args.Length + ")");

                        if (HatReached(villager, targetType, isClearTarget))
                        {
                            reached = true;
                            break;
                        }
                    }

                    if (reached)
                    {
                        break;
                    }
                }
            }

            // 第四步：兜底直接写 HatType。
            // 只有「游戏换帽 API 全部失败 + 装备槽已等于目标帽 + 帽型仍停在旧值」才允许，
            // 否则宁可不写，避免绕过游戏流程造成帽型与装备槽不一致
            if (!reached && status != null)
            {
                var beforeFallback = VillagerScanner.ReadHatState(villager);
                var slotMatches = isClearTarget || expectedItemId <= 0 || HasItem(beforeFallback.ItemIds, expectedItemId);
                var typeStale = isClearTarget ? beforeFallback.HasHat : !TypeMatches(beforeFallback.TypeName, targetType);

                if (!equipOk || !slotMatches || !typeStale)
                {
                    attemptLog.Add("跳过兜底:equipOk=" + equipOk + " slot=" + slotMatches + " typeStale=" + typeStale);
                }
                else
                {
                    var hatTypeName = isClearTarget ? "None" : targetType;
                    if (TryWriteHatType(status, hatTypeName, out var hatTypeError))
                    {
                        invokedAny = true;
                        usedFallback = true;
                        attemptLog.Add("兜底:写HatType=" + hatTypeName);

                        // 依据：元数据确认 CharaStatus 有可写的 HatType 属性，且装备槽已按目标帽子写好
                        // 风险：绕过游戏自己的换帽流程，外观模型可能延迟到下次刷新才更新
                        Plugin.Logger?.LogWarning("[hat] 直接写 Status.HatType=" + hatTypeName
                            + "（依据：CharaStatus.set_HatType 可写；风险：外观可能未刷新）");

                        GameReflect.TryInvoke(villager, "刷新帽子", new[] { "ChangeHat" }, new[] { new object[] { true, true, true } }, out _, out _);
                    }
                    else if (hatTypeError != null)
                    {
                        lastError = hatTypeError;
                    }
                }
            }

            // 记录真实尝试路径，下一份日志就能看出哪个方法无效
            if (attemptLog.Count > 0)
            {
                Plugin.Logger?.LogInfo("[hat] " + HatLabel(hatKey) + " 尝试：" + string.Join(" | ", attemptLog));
            }

            if (!invokedAny)
            {
                result.Confidence = HatConfidence;
                result.Message = lastError ?? "未找到可用的换帽方法";
                return result;
            }

            // 三项回读
            var after = VillagerScanner.ReadHatState(villager);
            result.HatTypeOk = isClearTarget ? !after.HasHat : TypeMatches(after.TypeName, targetType);
            result.ItemIdOk = expectedItemId <= 0 || HasItem(after.ItemIds, expectedItemId);

            var inventoryAfter = VillagerScanner.SnapshotInventory();
            inventoryBefore.TryGetValue(expectedItemId, out var numBefore);
            inventoryAfter.TryGetValue(expectedItemId, out var numAfter);
            result.InventoryDelta = numBefore - numAfter;
            result.InventoryOk = expectedItemId <= 0 || numAfter <= numBefore;

            result.Ok = result.HatTypeOk && result.ItemIdOk && result.InventoryOk;
            result.Partial = !result.Ok;
            result.Confidence = result.Ok ? WriteConfidence.Verified : WriteConfidence.PathOnly;

            // 回读一致才提升可信度，批量应用据此放行
            if (result.Ok)
            {
                HatConfidence = WriteConfidence.Verified;
            }
            else
            {
                HatConfidence = WriteConfidence.PathOnly;
            }

            result.Confidence = HatConfidence;

            // 三级置信度日志：API 成功 / 装备槽成功但帽型未变 / 直接写 HatType 兜底
            if (result.Ok && !usedFallback)
            {
                Plugin.Logger?.LogInfo("[hat] 结果=API成功 " + HatLabel(hatKey) + " 帽型=" + (after.TypeName ?? "无"));
            }
            else if (result.Ok)
            {
                Plugin.Logger?.LogWarning("[hat] 结果=直接写HatType兜底（外观可能未刷新） " + HatLabel(hatKey)
                    + " 帽型=" + (after.TypeName ?? "无") + "；下次进游戏仍会优先尝试游戏 API");
            }
            else if (equipOk)
            {
                Plugin.Logger?.LogWarning("[hat] 结果=装备槽成功但帽型未变 " + HatLabel(hatKey)
                    + " 装备id=" + (after.ItemIds ?? "空") + " 帽型=" + (after.TypeName ?? "未知"));
            }
            else
            {
                Plugin.Logger?.LogWarning("[hat] 结果=失败：装备槽与帽型都未生效 " + HatLabel(hatKey)
                    + " 原因=" + (lastError ?? "未知"));
            }
            var parts = new List<string>();
            parts.Add("帽型" + (result.HatTypeOk ? "✓" : "✗ 仍为 " + (after.TypeName ?? "未知")));
            if (expectedItemId > 0)
            {
                parts.Add("装备id" + (result.ItemIdOk ? "✓" : "✗ 数组为 " + (after.ItemIds ?? "空")));
            }

            parts.Add("库存 " + (result.InventoryDelta == 0 ? "未变" : "变化 " + result.InventoryDelta));

            // 帽型没变就是失败，不能写成“部分成功”让人误以为生效
            result.Message = (result.Ok ? "成功：" : "换帽失败：") + string.Join("，", parts)
                + (result.Ok ? "" : "（装备槽已写但不生效，下次进游戏会重试主流程）");

            // 未知副作用检测
            ReportSideEffects(inventoryBefore, inventoryAfter, expectedItemId, attributesBefore, snapshotForSideEffects, villager);

            // 记录撤销：写前帽型作为恢复目标
            if (result.HatTypeOk && snapshotForSideEffects != null)
            {
                UndoService.PushHat(snapshotForSideEffects, before.HasHat ? before.TypeName : "Clear", targetType);
            }

            return result;
        }

        // 岗位精简版：只派工，不处理帽子
        public static ApplyResult ApplyJobOnly(VillagerSnapshot snap, JobSlot slot)
        {
            var work = ApplyJob(snap, slot);
            return new ApplyResult
            {
                WorkOk = work.Ok,
                WorkMessage = work.Message,
                Displaced = work.Displaced,
                HatSkipped = true,
                HatMessage = "仅岗位模式，不换帽"
            };
        }

        // 一次岗位分配：派工与换帽各自独立成败
        public static ApplyResult ApplyToWorkplace(VillagerSnapshot snap, JobSlot slot, RuleConfig config)
        {
            var result = new ApplyResult();

            var work = ApplyJob(snap, slot);
            result.WorkOk = work.Ok;
            result.WorkMessage = work.Message;
            result.Displaced = work.Displaced;

            // 仲裁决定最终帽子与来源
            var decision = AllocationArbiter.Decide(snap, slot, config, VillagerScanner.GetInventory());

            // 手动锁定的村民：派工照做，换帽跳过
            if (decision.Source == HatSource.ManualLock)
            {
                result.HatSkipped = true;
                result.HatMessage = "帽子已锁定（" + HatLabel(decision.HatKey) + "）";
                return result;
            }

            if (string.IsNullOrEmpty(decision.HatKey))
            {
                result.HatSkipped = true;
                result.HatMessage = "岗位未绑定帽子";
                return result;
            }

            // 岗位绑定的帽型不可靠（渔业无映射、巡逻复用伐木帽）：不冒险换帽
            if (decision.Source == HatSource.JobBinding && RuleConfig.IsUnreliableHat(slot.Rule))
            {
                result.HatSkipped = true;
                result.HatMessage = "未绑定可靠帽型，换帽将跳过";
                return result;
            }

            if (!decision.Available)
            {
                result.HatOk = false;
                result.HatMessage = decision.InventoryKnown ? "库存不足（" + HatLabel(decision.HatKey) + "）" : "库存未知";
                return result;
            }

            var hat = ApplyJobHat(snap.Instance, decision.HatKey, config, snap);
            result.HatOk = hat.Ok;
            result.HatMessage = hat.Message;
            return result;
        }

        // 撤销用：把村民恢复到指定岗位
        public static WriteResult RestoreJob(object villager, string slotKey)
        {
            var result = new WriteResult { Confidence = WorkConfidence };
            var field = VillagerScanner.CurrentField();
            if (field == null)
            {
                result.Message = "未读到当前场景 Field";
                return result;
            }

            // 重新查找岗位实例，保证对象仍然有效
            WorkplaceSlot target = null;
            foreach (var candidate in VillagerScanner.ReadWorkplaceSlots())
            {
                if (string.Equals(candidate.Key, slotKey, StringComparison.OrdinalIgnoreCase))
                {
                    target = candidate;
                    break;
                }
            }

            if (target == null)
            {
                result.Message = "原岗位已不存在";
                return result;
            }

            var invoked = GameReflect.TryInvoke(
                field,
                "恢复岗位",
                WorkMethodNames,
                new[] { new object[] { villager, target.ObjectData } },
                out var value,
                out var error);

            if (invoked && value is bool accepted && !accepted)
            {
                invoked = false;
                error = "游戏拒绝派工";
            }

            var afterKey = invoked ? VillagerScanner.ReadWorkplaceKey(villager) : null;
            result.Ok = invoked && string.Equals(afterKey, slotKey, StringComparison.OrdinalIgnoreCase);
            result.Message = result.Ok ? "已恢复岗位 " + target.Display : (error ?? "岗位地址未恢复");
            return result;
        }

        // 撤销用：解除村民岗位
        public static WriteResult ClearJob(object villager)
        {
            var result = new WriteResult { Confidence = WorkConfidence };
            var field = VillagerScanner.CurrentField();
            if (field == null)
            {
                result.Message = "未读到当前场景 Field";
                return result;
            }

            var invoked = GameReflect.TryInvoke(field, "解除岗位", ClearMethodNames, new[] { new object[] { villager } }, out _, out var error);
            var afterKey = invoked ? VillagerScanner.ReadWorkplaceKey(villager) : null;
            result.Ok = invoked && string.IsNullOrEmpty(afterKey);
            result.Message = result.Ok ? "已解除岗位" : (error ?? "岗位地址仍为 " + (afterKey ?? "空"));
            return result;
        }

        // 帽子展示名
        public static string HatLabel(string hatKey)
        {
            if (string.IsNullOrEmpty(hatKey))
            {
                return "无";
            }

            if (IsClearHat(hatKey))
            {
                return "不戴帽子";
            }

            var resolved = VillagerScanner.ResolveHatTypeItemName(hatKey);
            return string.IsNullOrEmpty(resolved) ? hatKey : resolved;
        }

        // 是否是“摘帽”目标
        public static bool IsClearHat(string hatType)
        {
            return string.Equals(hatType, "Clear", StringComparison.OrdinalIgnoreCase)
                || string.Equals(hatType, "None", StringComparison.OrdinalIgnoreCase);
        }

        // 帽型比较，Clear/None 视为同一种“无帽”
        static bool TypeMatches(string actual, string expected)
        {
            if (IsClearHat(actual) && IsClearHat(expected))
            {
                return true;
            }

            return string.Equals(actual ?? "", expected ?? "", StringComparison.OrdinalIgnoreCase);
        }

        // 回读判断是否已经到达目标帽型
        static bool HatReached(object villager, string targetType, bool isClearTarget)
        {
            var state = VillagerScanner.ReadHatState(villager);
            return isClearTarget ? !state.HasHat : TypeMatches(state.TypeName, targetType);
        }

        // 直接写 Status.HatType（最后手段，仅在游戏换帽流程都无效时使用）
        static bool TryWriteHatType(object status, string typeName, out string error)
        {
            error = null;

            try
            {
                var prop = status.GetType().GetProperty("HatType", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (prop == null || !prop.CanWrite)
                {
                    error = "Status.HatType 不可写";
                    return false;
                }

                object value;
                if (prop.PropertyType.IsEnum)
                {
                    if (!TryParseHatEnum(prop.PropertyType, typeName, out value))
                    {
                        error = "帽型枚举没有 " + typeName;
                        return false;
                    }
                }
                else
                {
                    value = typeName;
                }

                prop.SetValue(status, value, null);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // 帽型枚举按名字解析，允许 Farmer/HatTypes.Farmer 这类差异
        static bool TryParseHatEnum(Type enumType, string typeName, out object value)
        {
            value = null;

            if (string.IsNullOrEmpty(typeName))
            {
                return false;
            }

            foreach (var name in Enum.GetNames(enumType))
            {
                if (string.Equals(name, typeName, StringComparison.OrdinalIgnoreCase))
                {
                    value = Enum.Parse(enumType, name);
                    return true;
                }
            }

            foreach (var name in Enum.GetNames(enumType))
            {
                if (name.IndexOf(typeName, StringComparison.OrdinalIgnoreCase) >= 0
                    || typeName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    value = Enum.Parse(enumType, name);
                    return true;
                }
            }

            return false;
        }

        // 尝试日志里的返回值描述
        static string DescribeValue(object value)
        {
            return value == null ? "void" : value.ToString();
        }

        // 反射读出来的整数统一转换
        static int ToInt(object raw, int fallback)
        {
            try
            {
                return raw == null ? fallback : Convert.ToInt32(raw);
            }
            catch
            {
                return fallback;
            }
        }

        // 装备数组里是否包含指定 itemId
        static bool HasItem(string itemIds, int itemId)
        {
            if (itemId <= 0)
            {
                return true;
            }

            if (string.IsNullOrEmpty(itemIds))
            {
                return false;
            }

            return ("," + itemIds + ",").IndexOf("," + itemId + ",", StringComparison.Ordinal) >= 0;
        }

        // 白名单外的变化记为未知副作用
        static void ReportSideEffects(
            Dictionary<int, int> inventoryBefore,
            Dictionary<int, int> inventoryAfter,
            int expectedItemId,
            HashSet<string> attributesBefore,
            VillagerSnapshot snapshot,
            object villager)
        {
            try
            {
                var keys = new HashSet<int>(inventoryBefore.Keys);
                foreach (var key in inventoryAfter.Keys)
                {
                    keys.Add(key);
                }

                foreach (var key in keys)
                {
                    inventoryBefore.TryGetValue(key, out var before);
                    inventoryAfter.TryGetValue(key, out var after);
                    if (before == after || key == expectedItemId)
                    {
                        continue;
                    }

                    Plugin.Logger?.LogWarning("[side] 未知副作用：物品 " + key + " 数量 " + before + " -> " + after);
                }

                // 特性变化：白名单里没有特性，因此任何变化都要记录
                if (attributesBefore != null)
                {
                    var afterAttributes = VillagerScanner.ReadAttributeSet(villager);
                    if (afterAttributes != null)
                    {
                        foreach (var key in afterAttributes)
                        {
                            if (!attributesBefore.Contains(key))
                            {
                                Plugin.Logger?.LogWarning("[side] 未知副作用：村民 " + snapshot.Name + " 新增特性 " + key);
                            }
                        }

                        foreach (var key in attributesBefore)
                        {
                            if (!afterAttributes.Contains(key))
                            {
                                Plugin.Logger?.LogWarning("[side] 未知副作用：村民 " + snapshot.Name + " 丢失特性 " + key);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Logger?.LogWarning("[side] 副作用比对失败: " + ex.Message);
            }
        }
    }
}
