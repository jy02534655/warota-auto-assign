using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using BepInEx;

namespace WarotaAutoAssign.Core
{
    // 单条分配规则：命中若干特性后，建议某个工作 + 某顶帽子
    public class AssignRule
    {
        // 规则标识，写日志和面板下拉里显示
        public string Id { get; set; }

        // 特性键列表，统一使用 Attribute_* 形式（不依赖枚举序号）
        public List<string> Attributes { get; set; } = new List<string>();

        // 特性权重：键为 Attribute_*，未配置的命中项按 1 计
        public Dictionary<string, int> AttributeWeights { get; set; } = new Dictionary<string, int>();

        // 负面特性扣分：只对这里列出的负面特性生效，未列出的负面特性视为无关（0 分影响）
        public Dictionary<string, int> NegativeAttributes { get; set; } = new Dictionary<string, int>();

        // 匹配方式：any = 命中任一即可；all = 必须全部命中
        public string Match { get; set; } = "any";

        // 建议工作：优先写 WorkType 枚举名，卸载不到时回退到 workType 字段值
        public string Work { get; set; }

        // 建议帽子：写 HatType 枚举名 / 帽子资源名（如 Hat_Job02_Ln_T1）
        public string Hat { get; set; }

        // 权重：命中特性数 × 权重 = 该规则得分
        public int Weight { get; set; } = 10;

        // 展示给玩家的理由前缀（后半段会自动拼接命中的特性名）
        public string Reason { get; set; }

        // 展示名（可选），用于下拉列表可读性
        public string DisplayName { get; set; }
    }

    // 互斥组：同组特性不可共存，K 推导时组内取最大值
    public class ExclusionGroup
    {
        // 组内特性键
        public List<string> Members { get; set; } = new List<string>();

        // Confirmed 参与 K 推导；Pending 只记录提示
        public string Status { get; set; } = "Pending";
    }

    // Combat 数值通道：Atk / Def / Mag 三路
    public class CombatNumericConfig
    {
        // 是否启用数值通道
        public bool Enabled { get; set; }

        // 三路权重
        public Dictionary<string, double> Weights { get; set; } = new Dictionary<string, double>();

        // 三路归一基准，任一 <= 0 时数值通道禁用
        public Dictionary<string, double> Refs { get; set; } = new Dictionary<string, double>();

        // 标定来源说明（只读备注，不参与计算，便于换存档后追溯）
        public string CalibrationNote { get; set; }
    }

    // 维度模型配置（v12 新增，全部可选补缺）
    public class DimensionModelConfig
    {
        // 生产维度集合，Production 是这些维度的别名
        public List<string> ProductionSet { get; set; } = new List<string>();

        // 互斥组
        public List<ExclusionGroup> MutualExclusionGroups { get; set; } = new List<ExclusionGroup>();

        // 特性 -> 维度权重（最多 2 维，权重和约等于 1）
        public Dictionary<string, Dictionary<string, double>> AttributeMap { get; set; } = new Dictionary<string, Dictionary<string, double>>();

        // 全局正向修正（可展开 Production）
        public Dictionary<string, Dictionary<string, double>> GlobalBoosts { get; set; } = new Dictionary<string, Dictionary<string, double>>();

        // 维度内负分
        public Dictionary<string, Dictionary<string, double>> NegativeMap { get; set; } = new Dictionary<string, Dictionary<string, double>>();

        // 全局负修正（可展开 Production）
        public Dictionary<string, Dictionary<string, double>> GlobalPenalties { get; set; } = new Dictionary<string, Dictionary<string, double>>();

        // 岗位 -> 维度权重
        public Dictionary<string, Dictionary<string, double>> JobWeights { get; set; } = new Dictionary<string, Dictionary<string, double>>();

        // 帽子 -> 维度权重（P0 只展示，不参与仲裁）
        public Dictionary<string, Dictionary<string, double>> HatWeights { get; set; } = new Dictionary<string, Dictionary<string, double>>();

        // Combat 数值通道
        public CombatNumericConfig CombatNumeric { get; set; } = new CombatNumericConfig();
    }

    // 只读诊断条目，不参与写回
    public sealed class ConfigDiagnostic
    {
        public string Path { get; set; }
        public string Level { get; set; }
        public string Message { get; set; }
    }

    // 面板与决策所需的全部配置，全部来自 BepInEx/config/warota.autoassign/rules.json
    public class RuleConfig
    {
        // 当前配置版本，旧文件会自动迁移
        public const int CurrentConfigVersion = 18;

        // 评分模式：legacy / compare / affinity（P0 只计算，推荐仍走 legacy）
        public string ScoringMode { get; set; } = "legacy";

        // 维度模型配置
        public DimensionModelConfig DimensionModel { get; set; } = new DimensionModelConfig();

        // 只读诊断：加载后生成，不序列化
        [System.Text.Json.Serialization.JsonIgnore]
        public List<ConfigDiagnostic> Diagnostics { get; private set; } = new List<ConfigDiagnostic>();

        // 配置版本高于插件支持时为只读，禁止写回
        [System.Text.Json.Serialization.JsonIgnore]
        public bool ReadOnlyMode { get; private set; }

        // 打开/关闭面板的快捷键（UnityEngine.KeyCode 名称）
        public string Hotkey { get; set; } = "F10";

        // 全图容器物品总览面板的快捷键（与自动分配面板分开，避免冲突）
        public string ContainerHotkey { get; set; } = "F9";

        // 同一工作最多分配给几个村民，超过即视为“工位冲突”
        public int MaxPerWork { get; set; } = 1;

        // 严格模式：无法校验帽子库存时，默认不勾选（对应“无法安全判定”的要求）
        public bool StrictInventory { get; set; } = true;

        // 是否允许规则表之外的 工作+帽子 组合（默认不允许，组合不在表内会标记为不匹配）
        public bool AllowAnyWorkHatPair { get; set; } = false;

        // 是否只推荐存档里已经建好的工作建筑（默认开启，避免推荐不存在的弩炮等）
        public bool OnlyExistingBuildings { get; set; } = true;

        // 决策规则列表，按得分取最高
        public List<AssignRule> Rules { get; set; } = new List<AssignRule>();

        // 一条特性都没命中时的兜底建议，可以为 null
        public AssignRule Fallback { get; set; }

        // 工作键 -> 中文显示名
        public Dictionary<string, string> WorkAliases { get; set; } = new Dictionary<string, string>();

        // 帽子键 -> 中文显示名
        public Dictionary<string, string> HatAliases { get; set; } = new Dictionary<string, string>();

        // 特性键 -> 中文显示名
        public Dictionary<string, string> AttributeAliases { get; set; } = new Dictionary<string, string>();

        // 帽子键 -> 背包/物品表中的 itemId（有些游戏方法需要 int 而不是枚举）
        public Dictionary<string, string> HatItemIds { get; set; } = new Dictionary<string, string>();

        // 村民名字 -> 锁定的帽子键（锁定后派工照做，但换帽跳过）
        public Dictionary<string, string> LockedHats { get; set; } = new Dictionary<string, string>();

        // 村民名字 -> 帽子偏好（优先于岗位绑定帽，手动锁定优先级更高）
        public Dictionary<string, string> HatPreferences { get; set; } = new Dictionary<string, string>();

        // 锁定的岗位实例 key（楼层:地址）；锁定后不推荐、不参与批量调整
        public List<string> LockedWorkplaces { get; set; } = new List<string>();

        // 村民视角的战斗向帽子偏好规则（只用于推荐展示，不影响岗位帽）
        public List<VillagerHatRule> VillagerHatRules { get; set; } = new List<VillagerHatRule>();

        // 明确维护的“生产类特性”清单（旧字段，保留兼容；实际判定用下面两组）
        public List<string> ProductionAttributes { get; set; } = new List<string>();

        // 强生产特性：直接影响产出，默认用于弓箭手排除
        public List<string> StrongProductionAttributes { get; set; } = new List<string>();

        // 弱通用特性：有用但不专属生产，默认不参与弓箭手排除
        public List<string> WeakProductionAttributes { get; set; } = new List<string>();

        // 玩家手动选择的岗位人选：场景id|楼层:地址 -> 村民名（只持久化手选，不存推荐）
        public Dictionary<string, string> ManualPicks { get; set; } = new Dictionary<string, string>();

        // 即使只靠容量命中也要显示的建筑名（教堂等没有规则的真岗位）
        public List<string> AlwaysShowWorkplaceNames { get; set; } = new List<string>();

        // 同名建筑的坐标合并阈值（游戏单位，约等于 1 格 ≈ 1 米）
        public double WorkplaceMergeDistance { get; set; } = 2.5;

        // 岗位排除名单：名称包含其中任一关键词的建筑不会进入岗位列表（用于营火这类字段误判的对象）
        public List<string> ExcludedWorkplaceNames { get; set; } = new List<string>();

        // 排除名单白名单：名称包含其中任一关键词时，即使命中排除词也保留
        // 例：篝火锅是摊位/工作锅，骷髅篝火才是装饰，两者都含“篝火”
        public List<string> ExcludedWorkplaceWhitelist { get; set; } = new List<string>();

        // 是否启用换帽原生命中链探针（Harmony 补丁 IL2CPP 原生方法有崩溃风险，默认关闭）
        public bool EnableHatProbe { get; set; }

        // 配置结构版本，用于把旧版默认规则迁移到新版
        public int ConfigVersion { get; set; }

        // 配置文件所在目录
        public static string ConfigDirectory
        {
            get { return Path.Combine(Paths.ConfigPath, "warota.autoassign"); }
        }

        // 配置文件完整路径
        public static string ConfigFilePath
        {
            get { return Path.Combine(ConfigDirectory, "rules.json"); }
        }

        // 读取配置；文件不存在时生成默认模板
        public static RuleConfig Load()
        {
            try
            {
                // 目录不存在则创建
                if (!Directory.Exists(ConfigDirectory))
                {
                    Directory.CreateDirectory(ConfigDirectory);
                }

                // 首次运行：写出默认模板，方便玩家直接改
                if (!File.Exists(ConfigFilePath))
                {
                    var template = CreateDefault();
                    File.WriteAllText(ConfigFilePath, ToJson(template));
                    Plugin.Logger.LogInfo("[WarotaAutoAssign] 已生成默认规则表: " + ConfigFilePath);
                    return template;
                }

                // 读取并反序列化
                var json = File.ReadAllText(ConfigFilePath);
                var config = JsonSerializer.Deserialize<RuleConfig>(json, SerializerOptions());

                // 反序列化结果为空时退回默认值，避免空引用
                if (config == null)
                {
                    Plugin.Logger.LogWarning("[WarotaAutoAssign] rules.json 解析为空，使用默认规则");
                    return CreateDefault();
                }

                // 容错：集合字段可能被写成 null
                config.Rules = config.Rules ?? new List<AssignRule>();
                config.WorkAliases = config.WorkAliases ?? new Dictionary<string, string>();
                config.HatAliases = config.HatAliases ?? new Dictionary<string, string>();
                config.AttributeAliases = config.AttributeAliases ?? new Dictionary<string, string>();
                config.HatItemIds = config.HatItemIds ?? new Dictionary<string, string>();
                config.LockedHats = config.LockedHats ?? new Dictionary<string, string>();
                config.HatPreferences = config.HatPreferences ?? new Dictionary<string, string>();
                config.LockedWorkplaces = config.LockedWorkplaces ?? new List<string>();
                config.VillagerHatRules = config.VillagerHatRules ?? new List<VillagerHatRule>();
                config.ProductionAttributes = config.ProductionAttributes ?? new List<string>();
                config.StrongProductionAttributes = config.StrongProductionAttributes ?? new List<string>();
                config.WeakProductionAttributes = config.WeakProductionAttributes ?? new List<string>();
                config.ManualPicks = config.ManualPicks ?? new Dictionary<string, string>();
                config.AlwaysShowWorkplaceNames = config.AlwaysShowWorkplaceNames ?? new List<string>();
                config.ExcludedWorkplaceNames = config.ExcludedWorkplaceNames ?? new List<string>();
                config.ExcludedWorkplaceWhitelist = config.ExcludedWorkplaceWhitelist ?? new List<string>();

                // 规范化特性键，允许玩家写 Workaholic 这种短名
                foreach (var rule in config.Rules)
                {
                    NormalizeRule(rule);
                }

                // 生产类特性清单同样补齐前缀
                for (var i = 0; i < config.ProductionAttributes.Count; i++)
                {
                    config.ProductionAttributes[i] = NormalizeAttributeKey(config.ProductionAttributes[i]);
                }

                for (var i = 0; i < config.StrongProductionAttributes.Count; i++)
                {
                    config.StrongProductionAttributes[i] = NormalizeAttributeKey(config.StrongProductionAttributes[i]);
                }

                for (var i = 0; i < config.WeakProductionAttributes.Count; i++)
                {
                    config.WeakProductionAttributes[i] = NormalizeAttributeKey(config.WeakProductionAttributes[i]);
                }

                // 村民帽偏好规则同样规范化
                foreach (var hatRule in config.VillagerHatRules)
                {
                    NormalizeHatRule(hatRule);
                }

                // 旧配置里没有战斗向帽偏好规则时补入默认值，并写回文件
                if (config.VillagerHatRules.Count == 0)
                {
                    config.VillagerHatRules = CreateDefaultVillagerHatRules();
                    File.WriteAllText(ConfigFilePath, ToJson(config));
                    Plugin.Logger.LogInfo("[WarotaAutoAssign] rules.json 已补入村民帽偏好规则");
                }

                // 兜底规则同样规范化
                if (config.Fallback != null)
                {
                    NormalizeRule(config.Fallback);
                }

                // 排除关键词每次启动都补齐缺省项：
                // 旧配置的版本号已经是最新时不会再走迁移，必须在这里兜住新增关键词（例如“篝火”）
                var exclusionAdded = 0;
                var defaultExclusions = CreateDefault().ExcludedWorkplaceNames;
                foreach (var keyword in defaultExclusions)
                {
                    if (!config.ExcludedWorkplaceNames.Contains(keyword))
                    {
                        config.ExcludedWorkplaceNames.Add(keyword);
                        exclusionAdded++;
                    }
                }

                if (exclusionAdded > 0)
                {
                    File.WriteAllText(ConfigFilePath, ToJson(config));
                    Plugin.Logger.LogInfo("[config] 已补入排除关键词 " + exclusionAdded + " 条：" + string.Join("、", defaultExclusions));
                }

                // v12：评分模式与维度模型（无条件幂等补缺，不覆盖玩家已有值）
                config.ReadOnlyMode = config.ConfigVersion > CurrentConfigVersion;
                if (config.ReadOnlyMode)
                {
                    Plugin.Logger.LogWarning("[config] 配置版本 " + config.ConfigVersion + " 高于插件支持的 "
                        + CurrentConfigVersion + "，已进入只读模式（不会写回）");
                }

                config.ScoringMode = NormalizeScoringMode(config.ScoringMode);
                // 先修正早期 v12 草案映射，再做幂等补缺，避免旧值继续抬 K
                var dimRepaired = RepairDraftDimensionModel(config);
                var dimChanged = EnsureDimensionModel(config) || dimRepaired;
                ValidateDimensionModel(config);

                // 旧版配置迁移：只补内置默认 Id 的缺失项，保留玩家改过的权重/帽子/名称
                if (config.ConfigVersion < CurrentConfigVersion)
                {
                    // 写回前备份原文件
                    BackupConfig(config.ConfigVersion);

                    // v9：巡逻改为战斗向评分；只有仍是旧默认值时才升级，保留玩家自定义
                    if (config.ConfigVersion < 9)
                    {
                        UpgradePatrolRule(config);
                    }

                    // v13：负面特性按游戏内说明改为分维度扣分
                    if (config.ConfigVersion < 13)
                    {
                        UpgradeNegativePenalties(config);
                    }

                    // v14~v18：按新口径重排生产/战斗岗位的正负特性与权重
                    if (config.ConfigVersion < 18)
                    {
                        UpgradeRuleProfiles(config);
                    }

                    // v18：经验值提升只作用于战斗成长，从制作/物流映射移入战斗
                    if (config.ConfigVersion < 18)
                    {
                        UpgradeSmartDimensionMapping(config);
                    }

                    var added = MergeDefaults(config, out var keptCustom, out var addedHatRules);
                    // 合并默认规则后可能新增规则 Id，再补一次维度权重，避免新岗位没有权重
                    EnsureDimensionModel(config);
                    config.ConfigVersion = CurrentConfigVersion;
                    File.WriteAllText(ConfigFilePath, ToJson(config));
                    Plugin.Logger.LogInfo("[WarotaAutoAssign] rules.json 已迁移到版本 " + CurrentConfigVersion
                        + "：已补入 " + added + " 条默认规则，保留 " + keptCustom + " 处自定义"
                        + (addedHatRules > 0 ? "，补入 " + addedHatRules + " 条默认帽规则" : ""));
                }
                else if (dimChanged && !config.ReadOnlyMode)
                {
                    // 整体重建维度模型属于内容替换，写回前先备份
                    if (dimRepaired)
                    {
                        BackupConfig(config.ConfigVersion);
                    }

                    // 版本已是最新，仅当维度模型确实补了缺才写回
                    File.WriteAllText(ConfigFilePath, ToJson(config));
                    Plugin.Logger.LogInfo("[config] 已写回维度模型补缺项");
                }

                return config;
            }
            catch (Exception ex)
            {
                // 配置写坏时不能让游戏崩，退回默认表并报错
                Plugin.Logger.LogError("[WarotaAutoAssign] 读取 rules.json 失败，使用默认规则: " + ex.Message);
                return CreateDefault();
            }
        }

        // 把当前配置写回 rules.json（锁定帽等运行期状态需要持久化）
        public static bool Save(RuleConfig config)
        {
            try
            {
                // 高版本配置只读，禁止写回，避免降级覆盖玩家的新字段
                if (config != null && config.ReadOnlyMode)
                {
                    Plugin.Logger?.LogWarning("[config] 只读模式：拒绝写回 rules.json");
                    return false;
                }

                // 目录缺失时先补建
                if (!Directory.Exists(ConfigDirectory))
                {
                    Directory.CreateDirectory(ConfigDirectory);
                }

                File.WriteAllText(ConfigFilePath, ToJson(config));
                return true;
            }
            catch (Exception ex)
            {
                // 写配置失败不能影响游戏，只记录错误
                Plugin.Logger?.LogError("[WarotaAutoAssign] 保存 rules.json 失败: " + ex.Message);
                return false;
            }
        }

        // 判断建筑名是否在“必须显示”名单里（教堂、巡逻所这类没有规则的真岗位）
        public bool IsAlwaysShownWorkplace(string name)
        {
            if (string.IsNullOrEmpty(name) || AlwaysShowWorkplaceNames == null || AlwaysShowWorkplaceNames.Count == 0)
            {
                return false;
            }

            foreach (var keyword in AlwaysShowWorkplaceNames)
            {
                if (string.IsNullOrWhiteSpace(keyword))
                {
                    continue;
                }

                if (name.IndexOf(keyword.Trim(), StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        // 判断建筑名是否命中岗位排除名单（包含匹配，支持同族变体）
        public bool IsExcludedWorkplace(string name)
        {
            return MatchExcludedKeyword(name) != null;
        }

        // 返回命中的排除关键词，便于日志说明为什么被排除
        public string MatchExcludedKeyword(string name)
        {
            if (string.IsNullOrEmpty(name) || ExcludedWorkplaceNames == null)
            {
                return null;
            }

            // 去掉“家畜小屋(2,3)”这类坐标后缀后再匹配，避免括号内容干扰
            var bareName = name;
            var parenIndex = bareName.IndexOf('(');
            if (parenIndex > 0)
            {
                bareName = bareName.Substring(0, parenIndex);
            }

            // 白名单优先：包含白名单关键词的名称不参与排除匹配
            if (ExcludedWorkplaceWhitelist != null)
            {
                foreach (var keep in ExcludedWorkplaceWhitelist)
                {
                    if (string.IsNullOrWhiteSpace(keep))
                    {
                        continue;
                    }

                    var trimmedKeep = keep.Trim();
                    if (name.IndexOf(trimmedKeep, StringComparison.OrdinalIgnoreCase) >= 0
                        || bareName.IndexOf(trimmedKeep, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return null;
                    }
                }
            }

            foreach (var keyword in ExcludedWorkplaceNames)
            {
                if (string.IsNullOrWhiteSpace(keyword))
                {
                    continue;
                }

                var trimmed = keyword.Trim();
                if (name.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0
                    || bareName.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return trimmed;
                }
            }

            return null;
        }

        // 读取村民锁定的帽子键，没有锁定返回 null
        public string LockedHatOf(string villagerName)
        {
            if (LockedHats == null || string.IsNullOrEmpty(villagerName))
            {
                return null;
            }

            return LockedHats.TryGetValue(villagerName, out var hat) ? hat : null;
        }

        // 设置/清除村民锁定帽，并立即落盘
        public void SetLockedHat(string villagerName, string hatKey)
        {
            if (string.IsNullOrEmpty(villagerName))
            {
                return;
            }

            if (LockedHats == null)
            {
                LockedHats = new Dictionary<string, string>();
            }

            // 空值表示解除锁定
            if (string.IsNullOrEmpty(hatKey))
            {
                LockedHats.Remove(villagerName);
            }
            else
            {
                LockedHats[villagerName] = hatKey;
            }

            Save(this);
        }

        // 判断某个岗位实例是否被锁定（key 形如 FirstFloor:12345）
        public bool IsWorkplaceLocked(string key)
        {
            if (LockedWorkplaces == null || string.IsNullOrEmpty(key))
            {
                return false;
            }

            foreach (var locked in LockedWorkplaces)
            {
                if (string.Equals(locked, key, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        // 设置/清除岗位锁定，并立即落盘
        public void SetWorkplaceLocked(string key, bool locked)
        {
            if (string.IsNullOrEmpty(key))
            {
                return;
            }

            if (LockedWorkplaces == null)
            {
                LockedWorkplaces = new List<string>();
            }

            // 先移除旧值，避免重复
            LockedWorkplaces.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
            if (locked)
            {
                LockedWorkplaces.Add(key);
            }

            Save(this);
        }

        // 把短名特性键补齐为 Attribute_ 前缀
        static void NormalizeRule(AssignRule rule)
        {
            if (rule == null || rule.Attributes == null)
            {
                return;
            }

            for (var i = 0; i < rule.Attributes.Count; i++)
            {
                // 统一补齐前缀并修正历史拼写
                rule.Attributes[i] = NormalizeAttributeKey(rule.Attributes[i]);
            }
        }

        // 村民帽偏好规则的特性键规范化（正面、禁止、权重三处都要补前缀）
        static void NormalizeHatRule(VillagerHatRule rule)
        {
            if (rule == null)
            {
                return;
            }

            rule.Attributes = rule.Attributes ?? new List<string>();
            rule.ForbiddenAttributes = rule.ForbiddenAttributes ?? new List<string>();
            rule.AttributeWeights = rule.AttributeWeights ?? new Dictionary<string, int>();

            for (var i = 0; i < rule.Attributes.Count; i++)
            {
                rule.Attributes[i] = NormalizeAttributeKey(rule.Attributes[i]);
            }

            for (var i = 0; i < rule.ForbiddenAttributes.Count; i++)
            {
                rule.ForbiddenAttributes[i] = NormalizeAttributeKey(rule.ForbiddenAttributes[i]);
            }

            // 权重字典的键也要统一格式
            var normalized = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in rule.AttributeWeights)
            {
                var key = NormalizeAttributeKey(pair.Key);
                if (!string.IsNullOrEmpty(key))
                {
                    normalized[key] = pair.Value;
                }
            }

            rule.AttributeWeights = normalized;
        }

        // 把短名特性键补齐为 Attribute_ 前缀，并修正历史拼写
        static string NormalizeAttributeKey(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return key;
            }

            var full = key.StartsWith("Attribute_", StringComparison.OrdinalIgnoreCase) ? key : "Attribute_" + key;

            // 历史拼写 Attribute_Idyllic（双 l）统一为游戏枚举 Attribute_Idylic（单 l）
            if (string.Equals(full, "Attribute_Idyllic", StringComparison.OrdinalIgnoreCase))
            {
                return "Attribute_Idylic";
            }

            return full;
        }

        // 取帽子对应的 itemId，取不到返回 null
        public int? HatItemIdOf(string hatKey)
        {
            if (string.IsNullOrEmpty(hatKey) || HatItemIds == null)
            {
                return null;
            }

            // 精确匹配优先
            if (HatItemIds.TryGetValue(hatKey, out var raw) && int.TryParse(raw, out var id))
            {
                return id;
            }

            return null;
        }

        // 工作键的中文名
        public string WorkLabel(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return "未设置";
            }

            // 枚举里的 None 表示当前空闲
            if (key == "None")
            {
                return "空闲";
            }

            // CharaVillager.WorkTypes 枚举名翻译
            if (WorkTypeNames.TryGetValue(key, out var workName))
            {
                return workName;
            }

            return WorkAliases.TryGetValue(key, out var label) ? label : key;
        }

        // CharaVillager.WorkTypes 枚举名 -> 中文
        static readonly Dictionary<string, string> WorkTypeNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "CutGrass", "割草" },
            { "SplitStone", "碎石" },
            { "CutWood", "砍树" },
            { "Build", "建造" },
            { "Repair", "修理" },
            { "Craft", "制作" },
            { "ClearFarmGrass", "清理农田杂草" },
            { "ClearFarmStone", "清理农田石块" },
            { "ClearFarmWood", "清理农田木头" },
            { "PlowFarm", "耕地" },
            { "SowFarm", "播种" },
            { "WaterFarm", "浇水" },
            { "FertilizeFarm", "施肥" },
            { "HarvestFarm", "收获" },
            { "PlowFarmNormal", "耕地" },
            { "SowFarmNormal", "播种" },
            { "WaterFarmNormal", "浇水" },
            { "FertilizeFarmNormal", "施肥" },
            { "HarvestFarmNormal", "收获" },
            { "ClearThreat", "清除威胁" },
            { "DesignatedWorkplace", "指定工作地点" },
            { "Clerk", "店员" },
            { "Patrol", "巡逻" },
            { "Waiter", "服务员" },
            { "Training", "训练" },
            { "WTower", "瞭望塔" },
            { "PlanObject", "规划" },
            { "Lumberjack", "伐木" },
            { "Mining", "采矿" },
            { "Toilet", "清洁厕所" },
            { "Ballista", "弩炮" },
            { "Priest", "祭司" },
            { "FeedAnimal", "喂养动物" },
            { "CareAnimal", "照料动物" },
            { "HarvestAnimal", "收获动物" },
            { "FullCourseAnimal", "全套动物照料" },
            { "Fishing", "钓鱼" },
            { "SplitStoneField", "采石场碎石" },
            { "CutWoodField", "林地砍树" },
            { "HarvestField", "田地收获" },
            { "WellWater", "打水" },
            { "LumberjackNoHat", "伐木" },
            { "MiningNoHat", "采矿" }
        };

        // 帽子键的中文名
        public string HatLabel(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return "未设置";
            }

            // 资源名别名优先
            if (HatAliases.TryGetValue(key, out var label))
            {
                return label;
            }

            // HatTypes 枚举名翻译成中文
            if (HatTypeNames.TryGetValue(key, out var hatName))
            {
                return hatName;
            }

            return key;
        }

        // HatTypes 枚举名 -> 中文
        static readonly Dictionary<string, string> HatTypeNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Clear", "无" },
            { "None", "无" },
            { "Lumberjack", "伐木工" },
            { "Farmer", "农夫" },
            { "DairyFarmer", "畜牧工" },
            { "Ingenuity", "巧匠" },
            { "Chef", "厨师" },
            { "Blacksmith", "铁匠" },
            { "Mastersmith", "名匠" },
            { "Tailor", "裁缝" },
            { "Carpenter", "木匠" },
            { "Merchant", "商人" },
            { "Brawler", "格斗家" },
            { "Warrior", "战士" },
            { "Knight", "骑士" },
            { "HeavyKnight", "重装骑士" },
            { "Hero", "英雄" },
            { "Thief", "盗贼" },
            { "Assassin", "刺客" },
            { "Ninja", "忍者" },
            { "Mage", "法师" },
            { "Magician", "魔术师" },
            { "Wizard", "巫师" },
            { "Sage", "贤者" },
            { "Saint", "圣人" },
            { "Hunter", "猎人" },
            { "Ranger", "游侠" },
            { "Sniper", "狙击手" },
            { "PlatinumFan", "白金粉丝" },
            { "IgnisFan", "伊格尼斯粉丝" },
            { "BlizzariaFan", "布莉扎莉亚粉丝" },
            { "LetoFan", "雷托粉丝" },
            { "UniqueHat", "特殊帽子" },
            { "Immortal", "不死者" },
            { "Werewolf", "狼人" },
            { "Elf", "精灵" }
        };

        // 默认规则里的帽子资源名 -> HatTypes 枚举名（只映射有把握的）
        static readonly Dictionary<string, string> HatAssetToType = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Hat_Job02_Ln_T1", "Lumberjack" },
            { "Hat_Job03_Lu_T1", "DairyFarmer" },
            { "Hat_Job04_Fa_T1", "Farmer" },
            { "Hat_Job06_Cm_T1", "Carpenter" },
            { "Hat_Job26_Hu_T1", "Hunter" }
        };

        // 把帽子键转换成 HatTypes 枚举名；无法判断时返回 null
        public static string HatTypeOf(string hatKey)
        {
            if (string.IsNullOrEmpty(hatKey))
            {
                return null;
            }

            if (HatAssetToType.TryGetValue(hatKey, out var mapped))
            {
                return mapped;
            }

            // 配置里也可以直接写枚举名（如 Farmer）
            return hatKey.StartsWith("Hat_", StringComparison.OrdinalIgnoreCase) ? null : hatKey;
        }

        // 判断规则绑定的帽型是否不可靠：没有枚举映射，或复用了别的岗位的帽子
        // 渔业（Hat_Job13_Fi_T1）没有映射；巡逻复用了伐木帽，属于推测绑定
        public static bool IsUnreliableHat(AssignRule rule)
        {
            if (rule == null || string.IsNullOrEmpty(rule.Hat))
            {
                return true;
            }

            if (string.Equals(rule.Id, "patrol", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return HatTypeOf(rule.Hat) == null;
        }

        // v9 迁移：旧默认的巡逻规则升级为战斗向评分；玩家改过的不动
        static void UpgradePatrolRule(RuleConfig config)
        {
            if (config == null || config.Rules == null)
            {
                return;
            }

            AssignRule patrol = null;
            foreach (var rule in config.Rules)
            {
                if (rule != null && string.Equals(rule.Id, "patrol", StringComparison.OrdinalIgnoreCase))
                {
                    patrol = rule;
                    break;
                }
            }

            if (patrol == null)
            {
                return;
            }

            // 旧默认：Defense2 + Brave1 + Strong1
            var oldDefault = patrol.Attributes != null
                && patrol.Attributes.Count == 3
                && patrol.Attributes.Contains("Attribute_Defense")
                && patrol.Attributes.Contains("Attribute_Brave")
                && patrol.Attributes.Contains("Attribute_Strong")
                && WeightOf(patrol, "Attribute_Defense") == 2
                && WeightOf(patrol, "Attribute_Brave") == 1
                && WeightOf(patrol, "Attribute_Strong") == 1;

            if (!oldDefault)
            {
                return;
            }

            AssignRule defaultsPatrol = null;
            foreach (var rule in CreateDefault().Rules)
            {
                if (rule != null && string.Equals(rule.Id, "patrol", StringComparison.OrdinalIgnoreCase))
                {
                    defaultsPatrol = rule;
                    break;
                }
            }

            if (defaultsPatrol == null)
            {
                return;
            }

            patrol.DisplayName = defaultsPatrol.DisplayName;
            patrol.Attributes = new List<string>(defaultsPatrol.Attributes);
            patrol.AttributeWeights = new Dictionary<string, int>(defaultsPatrol.AttributeWeights);
            patrol.NegativeAttributes = new Dictionary<string, int>(defaultsPatrol.NegativeAttributes);
            patrol.Weight = defaultsPatrol.Weight;
            Plugin.Logger.LogInfo("[WarotaAutoAssign] 巡逻规则已升级为战斗向评分（未检测到自定义）");
        }

        // v13：负面特性按游戏内 AttributeComment_* 原文落到对应维度
        // 爱偷懒(Lazy) 工作速度×0.5 → 生产四维；爱抱怨(Stupid) EXP×0.5 → Combat；慢吞吞(Slow) 移速×0.5 → Logistics
        static void UpgradeNegativePenalties(RuleConfig config)
        {
            var model = config == null ? null : config.DimensionModel;
            if (model == null || model.GlobalPenalties == null)
            {
                return;
            }

            model.GlobalPenalties["Attribute_Lazy"] = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
            {
                { "Production", -0.5 }
            };
            model.GlobalPenalties["Attribute_Stupid"] = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
            {
                { "Combat", -0.5 }
            };
            model.GlobalPenalties["Attribute_Slow"] = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
            {
                { "Logistics", -0.4 }
            };
        }

        // v14：按新口径重写生产/战斗岗位的正负特性与权重
        // 只重写内置 Id 的特性与权重，保留玩家改过的显示名、工作与帽子绑定
        static void UpgradeRuleProfiles(RuleConfig config)
        {
            if (config == null || config.Rules == null)
            {
                return;
            }

            // 先修正历史拼写，保证后续匹配都基于游戏枚举
            FixIdylicSpelling(config);

            var defaults = CreateDefault();
            var byId = new Dictionary<string, AssignRule>(StringComparer.OrdinalIgnoreCase);
            foreach (var rule in defaults.Rules)
            {
                if (rule != null && !string.IsNullOrEmpty(rule.Id))
                {
                    byId[rule.Id] = rule;
                }
            }

            var updated = 0;
            foreach (var rule in config.Rules)
            {
                if (rule == null || string.IsNullOrEmpty(rule.Id) || !byId.TryGetValue(rule.Id, out var definition))
                {
                    continue;
                }

                rule.Attributes = new List<string>(definition.Attributes);
                rule.AttributeWeights = new Dictionary<string, int>(definition.AttributeWeights, StringComparer.OrdinalIgnoreCase);
                rule.NegativeAttributes = new Dictionary<string, int>(definition.NegativeAttributes, StringComparer.OrdinalIgnoreCase);
                rule.Weight = definition.Weight;
                updated++;
            }

            Plugin.Logger?.LogInfo("[config] v18 已按新口径重写 " + updated + " 条岗位规则的正负特性与权重");
        }

        // v18：经验值提升只作用于战斗成长，映射从 Crafting/Logistics 移到 Combat
        static void UpgradeSmartDimensionMapping(RuleConfig config)
        {
            const string smart = "Attribute_Smart";
            var model = config == null ? null : config.DimensionModel;
            if (model == null)
            {
                return;
            }

            // 显式覆盖旧映射，避免只补缺导致旧配置仍停留在制作/物流
            model.AttributeMap = model.AttributeMap ?? new Dictionary<string, Dictionary<string, double>>(StringComparer.OrdinalIgnoreCase);
            model.AttributeMap[smart] = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
            {
                { "Combat", 0.5 }
            };

            // 清理其他映射表里可能残留的经验值提升
            model.GlobalBoosts?.Remove(smart);
            model.NegativeMap?.Remove(smart);
            model.GlobalPenalties?.Remove(smart);

            Plugin.Logger?.LogInfo("[config] v18 已将 经验值提升 的六维映射改为 Combat 0.5（默认模型下 Combat K 4.00 → 4.50，Crafting K → 0.35，Logistics K → 0.90）");
        }

        // 把历史拼写 Attribute_Idyllic 统一为游戏枚举 Attribute_Idylic
        static void FixIdylicSpelling(RuleConfig config)
        {
            const string oldKey = "Attribute_Idyllic";
            const string newKey = "Attribute_Idylic";

            // 岗位规则（含兜底）的正面、权重与负面
            foreach (var rule in config.Rules ?? new List<AssignRule>())
            {
                FixRuleSpelling(rule, oldKey, newKey);
            }

            FixRuleSpelling(config.Fallback, oldKey, newKey);

            // 村民帽偏好规则
            foreach (var hatRule in config.VillagerHatRules ?? new List<VillagerHatRule>())
            {
                if (hatRule == null)
                {
                    continue;
                }

                ReplaceAttributeInList(hatRule.Attributes, oldKey, newKey);
                ReplaceAttributeInList(hatRule.ForbiddenAttributes, oldKey, newKey);
                hatRule.AttributeWeights = ReplaceAttributeInWeights(hatRule.AttributeWeights, oldKey, newKey);
            }

            // 生产类特性清单
            ReplaceAttributeInList(config.ProductionAttributes, oldKey, newKey);
            ReplaceAttributeInList(config.StrongProductionAttributes, oldKey, newKey);
            ReplaceAttributeInList(config.WeakProductionAttributes, oldKey, newKey);

            // 维度模型的互斥组与特性映射表
            var model = config.DimensionModel;
            if (model == null)
            {
                return;
            }

            foreach (var group in model.MutualExclusionGroups ?? new List<ExclusionGroup>())
            {
                if (group != null)
                {
                    ReplaceAttributeInList(group.Members, oldKey, newKey);
                }
            }

            model.AttributeMap = ReplaceAttributeInMap(model.AttributeMap, oldKey, newKey);
            model.GlobalBoosts = ReplaceAttributeInMap(model.GlobalBoosts, oldKey, newKey);
            model.NegativeMap = ReplaceAttributeInMap(model.NegativeMap, oldKey, newKey);
            model.GlobalPenalties = ReplaceAttributeInMap(model.GlobalPenalties, oldKey, newKey);
        }

        // 单条规则三处特性键的拼写修正
        static void FixRuleSpelling(AssignRule rule, string oldKey, string newKey)
        {
            if (rule == null)
            {
                return;
            }

            ReplaceAttributeInList(rule.Attributes, oldKey, newKey);
            rule.AttributeWeights = ReplaceAttributeInWeights(rule.AttributeWeights, oldKey, newKey);
            rule.NegativeAttributes = ReplaceAttributeInWeights(rule.NegativeAttributes, oldKey, newKey);
        }

        // 列表中的特性键替换（忽略大小写）
        static void ReplaceAttributeInList(List<string> list, string oldKey, string newKey)
        {
            if (list == null)
            {
                return;
            }

            for (var i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], oldKey, StringComparison.OrdinalIgnoreCase))
                {
                    list[i] = newKey;
                }
            }
        }

        // 权重字典的键替换，保留原有顺序与数值
        static Dictionary<string, int> ReplaceAttributeInWeights(Dictionary<string, int> source, string oldKey, string newKey)
        {
            if (source == null)
            {
                return null;
            }

            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in source)
            {
                var key = string.Equals(pair.Key, oldKey, StringComparison.OrdinalIgnoreCase) ? newKey : pair.Key;
                // 同一键重复时以后出现的值为准，避免抛异常
                result[key] = pair.Value;
            }

            return result;
        }

        // 维度映射表的键替换
        static Dictionary<string, Dictionary<string, double>> ReplaceAttributeInMap(
            Dictionary<string, Dictionary<string, double>> source, string oldKey, string newKey)
        {
            if (source == null)
            {
                return null;
            }

            var result = new Dictionary<string, Dictionary<string, double>>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in source)
            {
                var key = string.Equals(pair.Key, oldKey, StringComparison.OrdinalIgnoreCase) ? newKey : pair.Key;
                result[key] = pair.Value;
            }

            return result;
        }

        // 读特性权重，缺省按 1
        static int WeightOf(AssignRule rule, string key)
        {
            return rule.AttributeWeights != null && rule.AttributeWeights.TryGetValue(key, out var weight) ? weight : 1;
        }

        // 迁移时合并默认配置：只补缺失的默认 Id，不覆盖玩家自定义
        static int MergeDefaults(RuleConfig config, out int keptCustom, out int addedHatRules)
        {
            var defaults = CreateDefault();
            var addedRules = 0;

            // 岗位规则按 Id 合并，只补缺失项
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rule in config.Rules)
            {
                if (rule != null && !string.IsNullOrEmpty(rule.Id))
                {
                    ids.Add(rule.Id);
                }
            }

            foreach (var rule in defaults.Rules)
            {
                if (string.IsNullOrEmpty(rule.Id) || !ids.Add(rule.Id))
                {
                    continue;
                }

                config.Rules.Add(rule);
                addedRules++;
            }

            // 统计自定义：内容与同 Id 默认规则不同，或默认表里没有的自定义规则
            keptCustom = 0;
            foreach (var rule in config.Rules)
            {
                AssignRule match = null;
                foreach (var candidate in defaults.Rules)
                {
                    if (string.Equals(candidate.Id, rule.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        match = candidate;
                        break;
                    }
                }

                if (match == null || !string.Equals(RuleSignature(match), RuleSignature(rule), StringComparison.Ordinal))
                {
                    keptCustom++;
                }
            }

            // 兜底规则只在缺失时补
            if (config.Fallback == null)
            {
                config.Fallback = defaults.Fallback;
            }

            // 村民帽偏好规则同样按 Id 补缺失
            addedHatRules = 0;
            var hatIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rule in config.VillagerHatRules)
            {
                if (rule != null && !string.IsNullOrEmpty(rule.Id))
                {
                    hatIds.Add(rule.Id);
                }
            }

            foreach (var rule in defaults.VillagerHatRules)
            {
                if (string.IsNullOrEmpty(rule.Id) || !hatIds.Add(rule.Id))
                {
                    continue;
                }

                config.VillagerHatRules.Add(rule);
                addedHatRules++;
            }

            // 同名规则已存在时，补齐官方新增的特性与权重（只加不删，保留用户自定义）
            // 说明：warrior 规则后续加入了 Brave/SuperPower，老配置不补就永远只认防御三件套
            foreach (var existing in config.VillagerHatRules)
            {
                if (existing == null || string.IsNullOrEmpty(existing.Id))
                {
                    continue;
                }

                VillagerHatRule definition = null;
                foreach (var candidate in defaults.VillagerHatRules)
                {
                    if (string.Equals(candidate.Id, existing.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        definition = candidate;
                        break;
                    }
                }

                if (definition == null)
                {
                    continue;
                }

                existing.Attributes = existing.Attributes ?? new List<string>();
                existing.AttributeWeights = existing.AttributeWeights ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

                foreach (var attribute in definition.Attributes ?? new List<string>())
                {
                    var found = false;
                    foreach (var current in existing.Attributes)
                    {
                        if (string.Equals(current, attribute, StringComparison.OrdinalIgnoreCase))
                        {
                            found = true;
                            break;
                        }
                    }

                    if (!found)
                    {
                        existing.Attributes.Add(attribute);
                    }
                }

                foreach (var pair in definition.AttributeWeights ?? new Dictionary<string, int>())
                {
                    if (!existing.AttributeWeights.ContainsKey(pair.Key))
                    {
                        existing.AttributeWeights[pair.Key] = pair.Value;
                    }
                }
            }

            // 生产类清单拆两组：旧配置里有单组清单时按已知强/弱特性拆分
            if (config.StrongProductionAttributes.Count == 0 && config.WeakProductionAttributes.Count == 0)
            {
                var strongKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "Attribute_Workaholic", "Attribute_Idylic", "Attribute_Faithful", "Attribute_Satisfied"
                };

                if (config.ProductionAttributes.Count > 0)
                {
                    foreach (var key in config.ProductionAttributes)
                    {
                        if (strongKeys.Contains(key))
                        {
                            config.StrongProductionAttributes.Add(key);
                        }
                        else
                        {
                            config.WeakProductionAttributes.Add(key);
                        }
                    }
                }
                else
                {
                    config.StrongProductionAttributes = defaults.StrongProductionAttributes;
                    config.WeakProductionAttributes = defaults.WeakProductionAttributes;
                }
            }

            // 旧字段同步为并集，保证外部工具与旧界面仍能读到
            config.ProductionAttributes = new List<string>();
            config.ProductionAttributes.AddRange(config.StrongProductionAttributes);
            config.ProductionAttributes.AddRange(config.WeakProductionAttributes);

            // 帽规则的排除口径缺省为强生产
            foreach (var hatRule in config.VillagerHatRules)
            {
                if (string.IsNullOrEmpty(hatRule.ProductionExclude))
                {
                    hatRule.ProductionExclude = "strong";
                }
            }

            // 必须显示的建筑名单：默认项并入
            foreach (var name in defaults.AlwaysShowWorkplaceNames)
            {
                if (!config.AlwaysShowWorkplaceNames.Contains(name))
                {
                    config.AlwaysShowWorkplaceNames.Add(name);
                }
            }

            // 排除名单：默认项并入，不删除玩家自己加的
            foreach (var name in defaults.ExcludedWorkplaceNames)
            {
                if (!config.ExcludedWorkplaceNames.Contains(name))
                {
                    config.ExcludedWorkplaceNames.Add(name);
                }
            }

            // 排除名单白名单：默认项并入（篝火锅等与装饰同名的岗位）
            foreach (var name in defaults.ExcludedWorkplaceWhitelist)
            {
                if (!config.ExcludedWorkplaceWhitelist.Contains(name))
                {
                    config.ExcludedWorkplaceWhitelist.Add(name);
                }
            }

            // 别名只补缺失键，保留玩家改过的译名
            foreach (var pair in defaults.AttributeAliases)
            {
                if (!config.AttributeAliases.ContainsKey(pair.Key))
                {
                    config.AttributeAliases[pair.Key] = pair.Value;
                }
            }

            foreach (var pair in defaults.WorkAliases)
            {
                if (!config.WorkAliases.ContainsKey(pair.Key))
                {
                    config.WorkAliases[pair.Key] = pair.Value;
                }
            }

            foreach (var pair in defaults.HatAliases)
            {
                if (!config.HatAliases.ContainsKey(pair.Key))
                {
                    config.HatAliases[pair.Key] = pair.Value;
                }
            }

            return addedRules;
        }

        // 规则内容签名，用于统计自定义项（不依赖字典顺序的稳定字段）
        static string RuleSignature(AssignRule rule)
        {
            return JsonSerializer.Serialize(new
            {
                rule.Attributes,
                rule.AttributeWeights,
                rule.NegativeAttributes,
                rule.Match,
                rule.Work,
                rule.Hat,
                rule.Weight,
                rule.DisplayName
            });
        }

        // 特性键的中文名
        public string AttributeLabel(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return "未知";
            }

            // 优先使用游戏本地化表的原文，确保与游戏内显示一致
            if (AttributeNames.TryGet(key, out var gameLabel))
            {
                return gameLabel;
            }

            // 游戏表未覆盖的键，退回玩家配置的自定义别名
            if (AttributeAliases.TryGetValue(key, out var label) && !string.IsNullOrEmpty(label))
            {
                return label;
            }

            // 仍然没有就去掉前缀直接显示，避免空白
            return key.StartsWith("Attribute_", StringComparison.OrdinalIgnoreCase) ? key.Substring("Attribute_".Length) : key;
        }

        // 归一化评分模式：null/空串/未知值/大小写差异一律回落到 legacy
        public static string NormalizeScoringMode(string raw)
        {
            var mode = (raw ?? string.Empty).Trim().ToLowerInvariant();

            if (mode == "legacy" || mode == "compare" || mode == "affinity")
            {
                return mode;
            }

            if (string.IsNullOrEmpty(raw))
            {
                Plugin.Logger?.LogInfo("[config] ScoringMode 为空，按 legacy 处理");
            }
            else
            {
                Plugin.Logger?.LogWarning("[config] ScoringMode \"" + raw + "\" 无法识别，按 legacy 处理");
            }

            return "legacy";
        }

        // 维度模型默认值（严格对齐实施方案 v2 §5/§6/§7/§8）
        public static DimensionModelConfig CreateDefaultDimensionModel()
        {
            var model = new DimensionModelConfig
            {
                ProductionSet = new List<string> { "Farming", "Husbandry", "Gathering", "Crafting" },
                MutualExclusionGroups = new List<ExclusionGroup>
                {
                    // 12 组均为枚举确认的负—正配对，负向不进入 K
                    new ExclusionGroup { Status = "Confirmed", Members = new List<string> { "Attribute_Coward", "Attribute_Brave" } },
                    new ExclusionGroup { Status = "Confirmed", Members = new List<string> { "Attribute_Powerless", "Attribute_SuperPower" } },
                    new ExclusionGroup { Status = "Confirmed", Members = new List<string> { "Attribute_Weak", "Attribute_Strong" } },
                    new ExclusionGroup { Status = "Confirmed", Members = new List<string> { "Attribute_Unlucky", "Attribute_Lucky" } },
                    new ExclusionGroup { Status = "Confirmed", Members = new List<string> { "Attribute_Sociable", "Attribute_Idylic" } },
                    new ExclusionGroup { Status = "Confirmed", Members = new List<string> { "Attribute_Timid", "Attribute_Defense" } },
                    new ExclusionGroup { Status = "Confirmed", Members = new List<string> { "Attribute_Lazy", "Attribute_Workaholic" } },
                    new ExclusionGroup { Status = "Confirmed", Members = new List<string> { "Attribute_Hungry", "Attribute_Full" } },
                    new ExclusionGroup { Status = "Confirmed", Members = new List<string> { "Attribute_Greedy", "Attribute_Satisfied" } },
                    new ExclusionGroup { Status = "Confirmed", Members = new List<string> { "Attribute_Slow", "Attribute_Fast" } },
                    new ExclusionGroup { Status = "Confirmed", Members = new List<string> { "Attribute_Stupid", "Attribute_Smart" } },
                    new ExclusionGroup { Status = "Confirmed", Members = new List<string> { "Attribute_Introvert", "Attribute_Faithful" } }
                },
                // §6.1：天赋三键与 Workaholic 不进入 AttributeMap
                AttributeMap = new Dictionary<string, Dictionary<string, double>>
                {
                    { "Attribute_Strong", new Dictionary<string, double> { { "Combat", 1.0 } } },
                    { "Attribute_SuperPower", new Dictionary<string, double> { { "Combat", 1.0 } } },
                    { "Attribute_Defense", new Dictionary<string, double> { { "Combat", 1.0 } } },
                    { "Attribute_Brave", new Dictionary<string, double> { { "Combat", 1.0 } } },
                    { "Attribute_Idylic", new Dictionary<string, double> { { "Farming", 0.3 }, { "Husbandry", 0.7 } } },
                    { "Attribute_Faithful", new Dictionary<string, double> { { "Farming", 0.5 }, { "Husbandry", 0.5 } } },
                    { "Attribute_Satisfied", new Dictionary<string, double> { { "Farming", 0.7 }, { "Husbandry", 0.3 } } },
                    { "Attribute_Lucky", new Dictionary<string, double> { { "Gathering", 0.6 }, { "Logistics", 0.4 } } },
                    // 经验值提升只作用于 EXP 成长，归战斗维度；取 0.5 半权，避免与即时战力等权
                    { "Attribute_Smart", new Dictionary<string, double> { { "Combat", 0.5 } } },
                    { "Attribute_Fast", new Dictionary<string, double> { { "Gathering", 0.5 }, { "Logistics", 0.5 } } }
                },
                // §6.2：专家工匠为超权全局修正，Production 展开后制作再叠加 0.20
                GlobalBoosts = new Dictionary<string, Dictionary<string, double>>
                {
                    { "Attribute_Workaholic", new Dictionary<string, double> { { "Production", 0.15 }, { "Crafting", 0.2 } } }
                },
                // §6.3：维度内负分
                NegativeMap = new Dictionary<string, Dictionary<string, double>>
                {
                    { "Attribute_Powerless", new Dictionary<string, double> { { "Combat", -0.5 } } },
                    { "Attribute_Weak", new Dictionary<string, double> { { "Combat", -0.5 } } },
                    { "Attribute_Coward", new Dictionary<string, double> { { "Combat", -0.8 }, { "Logistics", -0.2 } } },
                    { "Attribute_Timid", new Dictionary<string, double> { { "Combat", -0.5 }, { "Logistics", -0.2 } } }
                },
                // §6.3：全局负修正
                // 依据游戏内 AttributeComment_* 原文：
                //   爱偷懒(Lazy)  工作速度×0.5 → 生产四维（Farming/Husbandry/Gathering/Crafting）
                //   爱抱怨(Stupid) EXP 获取×0.5 → 战斗向（Combat）
                //   慢吞吞(Slow)  移动速度×0.5 → 物流向（Logistics）
                GlobalPenalties = new Dictionary<string, Dictionary<string, double>>
                {
                    { "Attribute_Slow", new Dictionary<string, double> { { "Logistics", -0.4 } } },
                    { "Attribute_Lazy", new Dictionary<string, double> { { "Production", -0.5 } } },
                    { "Attribute_Stupid", new Dictionary<string, double> { { "Combat", -0.5 } } }
                },
                // §7：岗位维度权重
                JobWeights = new Dictionary<string, Dictionary<string, double>>
                {
                    { "lumberjack", new Dictionary<string, double> { { "Gathering", 0.45 }, { "Combat", 0.35 }, { "Logistics", 0.20 } } },
                    { "mining", new Dictionary<string, double> { { "Gathering", 0.5 }, { "Combat", 0.3 }, { "Logistics", 0.2 } } },
                    { "agriculture", new Dictionary<string, double> { { "Farming", 0.7 }, { "Husbandry", 0.2 }, { "Logistics", 0.1 } } },
                    { "livestock", new Dictionary<string, double> { { "Husbandry", 0.7 }, { "Farming", 0.2 }, { "Logistics", 0.1 } } },
                    { "fishing", new Dictionary<string, double> { { "Gathering", 0.6 }, { "Logistics", 0.3 }, { "Farming", 0.1 } } },
                    { "craft", new Dictionary<string, double> { { "Crafting", 0.7 }, { "Logistics", 0.2 }, { "Gathering", 0.1 } } },
                    { "patrol", new Dictionary<string, double> { { "Combat", 0.8 }, { "Logistics", 0.2 } } },
                    { "watchtower", new Dictionary<string, double> { { "Combat", 0.9 }, { "Logistics", 0.1 } } },
                    { "ballista", new Dictionary<string, double> { { "Combat", 0.9 }, { "Logistics", 0.1 } } },
                    { "fallback", new Dictionary<string, double> { { "Gathering", 0.5 }, { "Farming", 0.2 }, { "Husbandry", 0.2 }, { "Logistics", 0.1 } } }
                },
                // §8.2：键为帽子规则 Id，不参与仲裁
                HatWeights = new Dictionary<string, Dictionary<string, double>>
                {
                    { "archer", new Dictionary<string, double> { { "Combat", 0.7 }, { "Gathering", 0.3 } } },
                    { "warrior", new Dictionary<string, double> { { "Combat", 1.0 } } },
                    { "mage", new Dictionary<string, double> { { "Combat", 0.8 }, { "Crafting", 0.2 } } }
                },
                // §5.4：数值通道默认关闭且基准为 0。
                // 标定值属于单个存档的村民分布（P95），不写进代码默认值：
                // 否则新存档会直接套用别的存档分布，破坏跨存档稳定。
                // 当前存档的标定写在 rules.json 的 DimensionModel.CombatNumeric 中，
                // EnsureDimensionModel 只补缺失键，不会把已写入的基准覆盖回 0。
                CombatNumeric = new CombatNumericConfig
                {
                    Enabled = false,
                    Weights = new Dictionary<string, double> { { "Atk", 1.0 / 3.0 }, { "Def", 1.0 / 3.0 }, { "Mag", 1.0 / 3.0 } },
                    Refs = new Dictionary<string, double> { { "Atk", 0 }, { "Def", 0 }, { "Mag", 0 } }
                }
            };

            return model;
        }

        // 早期 v12 草案用错映射（把天赋塞进 AttributeMap、Workaholic 当普通特性）：
        // 仅在检测到该草案特征时整体重建维度模型，其余配置不动
        static bool RepairDraftDimensionModel(RuleConfig config)
        {
            var model = config.DimensionModel;
            if (model == null || model.AttributeMap == null)
            {
                return false;
            }

            var isDraft = model.AttributeMap.ContainsKey("Attribute_SwordTalent")
                || model.AttributeMap.ContainsKey("Attribute_BowTalent")
                || model.AttributeMap.ContainsKey("Attribute_MagicTalent")
                || model.AttributeMap.ContainsKey("Attribute_Workaholic")
                || (model.HatWeights != null && model.HatWeights.ContainsKey("Farmer"));

            if (!isDraft)
            {
                return false;
            }

            // 标定属于当前存档的实测分布，重建映射时必须原样保留
            var calibrated = model.CombatNumeric != null && IsCombatNumericCalibrated(model.CombatNumeric);
            config.DimensionModel = CreateDefaultDimensionModel();
            if (calibrated)
            {
                config.DimensionModel.CombatNumeric = model.CombatNumeric;
            }

            Plugin.Logger?.LogWarning("[config] 检测到早期 v12 草案维度模型（含天赋/专家工匠旧映射），已按方案 v2 重建维度模型"
                + (calibrated ? "（保留 Combat 数值标定）" : ""));
            return true;
        }

        // 数值标定是否有效：已启用且三路基准均大于 0
        static bool IsCombatNumericCalibrated(CombatNumericConfig numeric)
        {
            return numeric != null && numeric.Enabled
                && numeric.Refs != null
                && numeric.Refs.TryGetValue("Atk", out var atk) && atk > 0
                && numeric.Refs.TryGetValue("Def", out var def) && def > 0
                && numeric.Refs.TryGetValue("Mag", out var mag) && mag > 0;
        }

        // 无条件幂等补缺：只加缺失项，不覆盖玩家已有值
        static bool EnsureDimensionModel(RuleConfig config)
        {
            var changed = false;
            var model = config.DimensionModel;
            if (model == null)
            {
                model = new DimensionModelConfig();
                config.DimensionModel = model;
                changed = true;
            }

            var defaults = CreateDefaultDimensionModel();

            if (model.ProductionSet == null || model.ProductionSet.Count == 0)
            {
                model.ProductionSet = defaults.ProductionSet;
                changed = true;
            }

            // 只有缺失（null）才补默认；显式空数组表示玩家主动关闭互斥修正
            if (model.MutualExclusionGroups == null)
            {
                model.MutualExclusionGroups = defaults.MutualExclusionGroups;
                changed = true;
            }

            var attributeMap = model.AttributeMap;
            if (EnsureNestedMap(ref attributeMap, defaults.AttributeMap)) { model.AttributeMap = attributeMap; changed = true; }
            var globalBoosts = model.GlobalBoosts;
            if (EnsureNestedMap(ref globalBoosts, defaults.GlobalBoosts)) { model.GlobalBoosts = globalBoosts; changed = true; }
            var negativeMap = model.NegativeMap;
            if (EnsureNestedMap(ref negativeMap, defaults.NegativeMap)) { model.NegativeMap = negativeMap; changed = true; }
            var globalPenalties = model.GlobalPenalties;
            if (EnsureNestedMap(ref globalPenalties, defaults.GlobalPenalties)) { model.GlobalPenalties = globalPenalties; changed = true; }

            if (model.JobWeights == null)
            {
                model.JobWeights = new Dictionary<string, Dictionary<string, double>>();
                changed = true;
            }

            // 每个岗位规则都要有维度权重；缺失时用默认表或 fallback
            foreach (var rule in config.Rules)
            {
                if (rule == null || string.IsNullOrEmpty(rule.Id) || model.JobWeights.ContainsKey(rule.Id))
                {
                    continue;
                }

                model.JobWeights[rule.Id] = defaults.JobWeights.TryGetValue(rule.Id, out var weight)
                    ? weight
                    : defaults.JobWeights["fallback"];
                changed = true;
            }

            if (!model.JobWeights.ContainsKey("fallback"))
            {
                model.JobWeights["fallback"] = defaults.JobWeights["fallback"];
                changed = true;
            }

            if (model.HatWeights == null)
            {
                model.HatWeights = new Dictionary<string, Dictionary<string, double>>();
                changed = true;
            }

            foreach (var hatRule in config.VillagerHatRules)
            {
                if (hatRule == null || string.IsNullOrEmpty(hatRule.Hat) || model.HatWeights.ContainsKey(hatRule.Hat))
                {
                    continue;
                }

                if (defaults.HatWeights.TryGetValue(hatRule.Hat, out var weight))
                {
                    model.HatWeights[hatRule.Hat] = weight;
                    changed = true;
                }
            }

            if (model.CombatNumeric == null)
            {
                model.CombatNumeric = defaults.CombatNumeric;
                changed = true;
            }
            else
            {
                model.CombatNumeric.Weights = model.CombatNumeric.Weights ?? new Dictionary<string, double>();
                model.CombatNumeric.Refs = model.CombatNumeric.Refs ?? new Dictionary<string, double>();
                foreach (var pair in defaults.CombatNumeric.Weights)
                {
                    if (!model.CombatNumeric.Weights.ContainsKey(pair.Key))
                    {
                        model.CombatNumeric.Weights[pair.Key] = pair.Value;
                        changed = true;
                    }
                }

                foreach (var pair in defaults.CombatNumeric.Refs)
                {
                    if (!model.CombatNumeric.Refs.ContainsKey(pair.Key))
                    {
                        model.CombatNumeric.Refs[pair.Key] = pair.Value;
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                Plugin.Logger?.LogInfo("[config] 维度模型已补缺默认项");
            }

            return changed;
        }

        // 合并嵌套字典：只补外层键与内层维度键，不改已有数值
        static bool EnsureNestedMap(ref Dictionary<string, Dictionary<string, double>> target,
            Dictionary<string, Dictionary<string, double>> defaults)
        {
            var changed = false;
            if (target == null)
            {
                target = new Dictionary<string, Dictionary<string, double>>();
                changed = true;
            }

            foreach (var outer in defaults)
            {
                if (!target.TryGetValue(outer.Key, out var inner))
                {
                    target[outer.Key] = new Dictionary<string, double>(outer.Value);
                    changed = true;
                    continue;
                }

                if (inner == null)
                {
                    target[outer.Key] = new Dictionary<string, double>(outer.Value);
                    changed = true;
                    continue;
                }

                foreach (var pair in outer.Value)
                {
                    if (!inner.ContainsKey(pair.Key))
                    {
                        inner[pair.Key] = pair.Value;
                        changed = true;
                    }
                }
            }

            return changed;
        }

        // 只读诊断：无效条目单条降级，不修改配置本身
        static void ValidateDimensionModel(RuleConfig config)
        {
            config.Diagnostics.Clear();
            var model = config.DimensionModel;
            var validDims = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Farming", "Husbandry", "Gathering", "Crafting", "Combat", "Logistics", "Production"
            };

            // AttributeMap：最多 2 维、权重和接近 1、维度名合法
            foreach (var pair in model.AttributeMap)
            {
                if (pair.Value == null || pair.Value.Count == 0)
                {
                    AddDiagnostic(config, "AttributeMap." + pair.Key, "Error", "没有维度权重，运行时将忽略该特性");
                    continue;
                }

                if (pair.Value.Count > 2)
                {
                    AddDiagnostic(config, "AttributeMap." + pair.Key, "Error", "维度数超过 2，运行时将忽略该特性");
                    continue;
                }

                var sum = 0d;
                foreach (var dim in pair.Value)
                {
                    if (!validDims.Contains(dim.Key))
                    {
                        AddDiagnostic(config, "AttributeMap." + pair.Key + "." + dim.Key, "Error", "未知维度，运行时将忽略该维度");
                    }

                    sum += Math.Abs(dim.Value);
                }

                if (Math.Abs(sum - 1d) > 0.05d)
                {
                    AddDiagnostic(config, "AttributeMap." + pair.Key, "Warning", "维度权重和为 " + Math.Round(sum, 3) + "，建议接近 1");
                }
            }

            // JobWeights：维度合法且权重和大于 0
            foreach (var pair in model.JobWeights)
            {
                if (pair.Value == null || pair.Value.Count == 0)
                {
                    AddDiagnostic(config, "JobWeights." + pair.Key, "Error", "没有维度权重，运行时回落到 fallback");
                    continue;
                }

                var sum = 0d;
                foreach (var dim in pair.Value)
                {
                    if (!validDims.Contains(dim.Key))
                    {
                        AddDiagnostic(config, "JobWeights." + pair.Key + "." + dim.Key, "Error", "未知维度，运行时将忽略该维度");
                    }

                    sum += Math.Abs(dim.Value);
                }

                if (sum <= 0d)
                {
                    AddDiagnostic(config, "JobWeights." + pair.Key, "Error", "权重和非正，运行时回落到 fallback");
                }
            }

            // 互斥组：至少 2 个成员、成员不可跨组重复
            var seenMembers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in model.MutualExclusionGroups)
            {
                if (group == null || group.Members == null || group.Members.Count < 2)
                {
                    AddDiagnostic(config, "MutualExclusionGroups", "Error", "互斥组成员不足 2 个，K 推导将忽略该组");
                    continue;
                }

                foreach (var member in group.Members)
                {
                    if (!seenMembers.Add(member))
                    {
                        AddDiagnostic(config, "MutualExclusionGroups." + member, "Error", "同一特性出现在多个互斥组，K 推导只取第一组");
                    }
                }

                if (!string.Equals(group.Status, "Confirmed", StringComparison.OrdinalIgnoreCase))
                {
                    AddDiagnostic(config, "MutualExclusionGroups", "Warning", "组状态为 " + group.Status + "，不参与 K 推导");
                }
            }

            // Combat 数值通道：Ref 任一 <= 0 时禁用
            var combat = model.CombatNumeric;
            var numericReady = combat != null && combat.Enabled;
            if (numericReady)
            {
                foreach (var key in new[] { "Atk", "Def", "Mag" })
                {
                    if (!combat.Refs.TryGetValue(key, out var reference) || reference <= 0)
                    {
                        numericReady = false;
                        AddDiagnostic(config, "CombatNumeric.Refs." + key, "Warning", "基准值缺失或非正，数值通道将按 0 计算");
                    }
                }
            }

            AddDiagnostic(config, "CombatNumeric", "Info", numericReady ? "数值通道已启用" : "数值通道未启用（K_Combat 按纯特性计算）");

            var errors = 0;
            var warnings = 0;
            foreach (var diagnostic in config.Diagnostics)
            {
                if (diagnostic.Level == "Error") { errors++; }
                else if (diagnostic.Level == "Warning") { warnings++; }
            }

            if (errors + warnings > 0)
            {
                Plugin.Logger?.LogInfo("[config] 维度模型诊断：" + config.Diagnostics.Count + " 条（Error " + errors + " / Warning " + warnings + "）");
            }
        }

        // 追加一条只读诊断
        static void AddDiagnostic(RuleConfig config, string path, string level, string message)
        {
            config.Diagnostics.Add(new ConfigDiagnostic { Path = path, Level = level, Message = message });
        }

        // 写回前备份：rules.json.bak.<旧版本>.<时间戳>
        static void BackupConfig(int previousVersion)
        {
            try
            {
                if (!File.Exists(ConfigFilePath))
                {
                    return;
                }

                var backup = ConfigFilePath + ".bak." + previousVersion + "." + DateTime.Now.ToString("yyyyMMddHHmmss");
                File.Copy(ConfigFilePath, backup, true);
                Plugin.Logger?.LogInfo("[config] 已备份配置：" + backup);
            }
            catch (Exception ex)
            {
                // 备份失败不能阻止迁移，但必须留下痕迹
                Plugin.Logger?.LogWarning("[config] 备份配置失败：" + ex.Message);
            }
        }

        // 序列化为配置文件文本（中文不转义）
        public static string ToJson(RuleConfig config)
        {
            return JsonSerializer.Serialize(config, SerializerOptions());
        }

        // 反序列化选项：忽略大小写、允许注释与尾逗号，方便手改
        static JsonSerializerOptions SerializerOptions()
        {
            return new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
                // 中文不转义，生成的配置文件可以直接手改
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
        }

        // 默认规则表：帽子/工作的对应关系为文件分析推测值，首次使用请用面板里的“诊断”核对
        public static RuleConfig CreateDefault()
        {
            var cfg = new RuleConfig();
            cfg.ConfigVersion = CurrentConfigVersion;
            cfg.ScoringMode = "legacy";
            cfg.DimensionModel = CreateDefaultDimensionModel();

            // 特性中文名（来源：游戏 sharedassets0.assets 本地化表简体中文列）
            cfg.AttributeAliases = new Dictionary<string, string>
            {
                { "Attribute_Coward", "胆小鬼" },
                { "Attribute_Powerless", "软脚虾" },
                { "Attribute_Weak", "纸糊防御力" },
                { "Attribute_Unlucky", "倒霉蛋" },
                { "Attribute_Sociable", "话唠" },
                { "Attribute_Timid", "临阵退缩" },
                { "Attribute_Lazy", "爱偷懒" },
                { "Attribute_Hungry", "贪吃鬼" },
                { "Attribute_Greedy", "贪心鬼" },
                { "Attribute_Slow", "慢吞吞" },
                { "Attribute_Stupid", "爱抱怨" },
                { "Attribute_Introvert", "不懂规矩" },
                { "Attribute_Brave", "勇猛战士" },
                { "Attribute_SuperPower", "力量攻击手" },
                { "Attribute_Strong", "钢铁之躯" },
                { "Attribute_Lucky", "掉落大师" },
                // 游戏内枚举为 Idylic（单 l），旧键 Idyllic 一并保留以兼容历史配置
                { "Attribute_Idylic", "牧场达人" },
                { "Attribute_Idyllic", "牧场达人" },
                { "Attribute_Defense", "堡垒守卫" },
                { "Attribute_Workaholic", "专家工匠" },
                { "Attribute_Full", "小食量" },
                { "Attribute_Satisfied", "能忍耐" },
                { "Attribute_Fast", "疾速奔跑者" },
                { "Attribute_Smart", "经验值提升" },
                { "Attribute_Faithful", "祈祷之心" },
                { "Attribute_BowTalent", "弓术天赋" },
                { "Attribute_MagicTalent", "魔术天赋" },
                { "Attribute_SwordTalent", "剑术天赋" },
                { "Attribute_LikeClean", "爱打扫" }
            };

            // 工作中文名
            cfg.WorkAliases = new Dictionary<string, string>
            {
                { "WorkTypeDesignatedWorkplace_WorkHut_Agriculture", "农业小屋" },
                { "WorkTypeDesignatedWorkplace_WorkHut_FishingHut", "钓鱼小屋" },
                { "WorkTypeDesignatedWorkplace_WorkHut_Livestock", "畜牧小屋" },
                { "WorkTypeDesignatedWorkplace_WorkHut_Lumberjack", "伐木小屋" },
                { "WorkTypeDesignatedWorkplace_WorkHut_Mining", "采矿小屋" },
                { "WorkTypeCraft", "制作" },
                { "WorkTypeBuild", "建造" },
                { "WorkTypeRepair", "修理" },
                { "WorkTypeDesignatedWorkplace_Patrol", "巡逻" },
                { "WorkTypeClearThreat", "清剿威胁" },
                { "WorkTypeCutWood", "伐木" },
                { "WorkTypeMining", "采矿" }
            };

            // 帽子中文名
            cfg.HatAliases = new Dictionary<string, string>
            {
                { "Hat_Job02_Ln_T1", "职业02 帽(Ln)" },
                { "Hat_Job03_Lu_T1", "职业03 帽(Lu/畜牧?)" },
                { "Hat_Job04_Fa_T1", "职业04 帽(Fa/农业?)" },
                { "Hat_Job06_Cm_T1", "职业06 帽(Cm/工匠?)" },
                { "Hat_Job13_Fi_T1", "职业13 帽(Fi/渔业?)" },
                { "Hat_Job26_Hu_T1", "职业26 帽(Hu/采矿?)" }
            };

            // 帽子 itemId 先留空，玩家可按需补齐；为空时只用枚举/字符串方式调用
            cfg.HatItemIds = new Dictionary<string, string>();

            // 规则：每条对应“工作 + 帽子”组合，命中特性越多得分越高
            cfg.Rules = new List<AssignRule>
            {
                new AssignRule
                {
                    Id = "lumberjack",
                    DisplayName = "伐木",
                    // 伐木只保留对产能有直接作用的特性，钢铁之躯对伐木无实际作用故移除
                    Attributes = new List<string> { "Attribute_Workaholic", "Attribute_Fast" },
                    AttributeWeights = new Dictionary<string, int>
                    {
                        { "Attribute_Workaholic", 3 },
                        { "Attribute_Fast", 2 }
                    },
                    // 爱偷懒（工作速度 ×0.5）与慢吞吞（移速 ×0.5）都直接压低产出，均按中度档扣 2
                    NegativeAttributes = new Dictionary<string, int>
                    {
                        { "Attribute_Lazy", 2 },
                        { "Attribute_Slow", 2 }
                    },
                    Work = "WorkTypeDesignatedWorkplace_WorkHut_Lumberjack",
                    Hat = "Hat_Job02_Ln_T1",
                    Weight = 10
                },
                new AssignRule
                {
                    Id = "mining",
                    DisplayName = "采矿",
                    // 与伐木完全一致：只保留与产出链路相关的特性，攻击/防御不参与
                    Attributes = new List<string> { "Attribute_Workaholic", "Attribute_Fast" },
                    AttributeWeights = new Dictionary<string, int>
                    {
                        { "Attribute_Workaholic", 3 },
                        { "Attribute_Fast", 2 }
                    },
                    // 与伐木一致：爱偷懒、慢吞吞各扣 2
                    NegativeAttributes = new Dictionary<string, int>
                    {
                        { "Attribute_Lazy", 2 },
                        { "Attribute_Slow", 2 }
                    },
                    Work = "WorkTypeDesignatedWorkplace_WorkHut_Mining",
                    Hat = "Hat_Job26_Hu_T1",
                    Weight = 10
                },
                new AssignRule
                {
                    Id = "agriculture",
                    DisplayName = "农业",
                    // 游戏枚举为 Attribute_Idylic（单 l），此前双 l 拼写导致主特性匹配不到
                    Attributes = new List<string> { "Attribute_Idylic", "Attribute_Faithful", "Attribute_Satisfied" },
                    AttributeWeights = new Dictionary<string, int>
                    {
                        { "Attribute_Idylic", 3 },
                        { "Attribute_Faithful", 2 },
                        { "Attribute_Satisfied", 2 }
                    },
                    // 与畜牧保持一致：只留生产类负面，行为类负面不进生产岗，均按中度档扣 2
                    NegativeAttributes = new Dictionary<string, int>
                    {
                        { "Attribute_Lazy", 2 },
                        { "Attribute_Slow", 2 }
                    },
                    Work = "WorkTypeDesignatedWorkplace_WorkHut_Agriculture",
                    Hat = "Hat_Job04_Fa_T1",
                    Weight = 10
                },
                new AssignRule
                {
                    Id = "livestock",
                    DisplayName = "畜牧",
                    // 牧场达人权重与农业相同，祈祷之心、能忍耐次之
                    Attributes = new List<string> { "Attribute_Idylic", "Attribute_Faithful", "Attribute_Satisfied" },
                    AttributeWeights = new Dictionary<string, int>
                    {
                        { "Attribute_Idylic", 3 },
                        { "Attribute_Faithful", 2 },
                        { "Attribute_Satisfied", 2 }
                    },
                    // 与农业完全一致，均按中度档扣 2
                    NegativeAttributes = new Dictionary<string, int>
                    {
                        { "Attribute_Lazy", 2 },
                        { "Attribute_Slow", 2 }
                    },
                    Work = "WorkTypeDesignatedWorkplace_WorkHut_Livestock",
                    Hat = "Hat_Job03_Lu_T1",
                    // 与农业统一为 10，只在帽子偏好上保留差异
                    Weight = 10
                },
                new AssignRule
                {
                    Id = "fishing",
                    DisplayName = "渔业",
                    Attributes = new List<string> { "Attribute_Fast", "Attribute_Lucky" },
                    AttributeWeights = new Dictionary<string, int>
                    {
                        { "Attribute_Fast", 2 },
                        { "Attribute_Lucky", 1 }
                    },
                    // 与伐木、采矿一致：爱偷懒、慢吞吞各扣 2
                    NegativeAttributes = new Dictionary<string, int>
                    {
                        { "Attribute_Lazy", 2 },
                        { "Attribute_Slow", 2 }
                    },
                    Work = "WorkTypeDesignatedWorkplace_WorkHut_FishingHut",
                    Hat = "Hat_Job13_Fi_T1",
                    Weight = 8
                },
                new AssignRule
                {
                    Id = "craft",
                    DisplayName = "制作",
                    // 制作独占工作台、与玩家争用，机会成本高于并行占地的伐木/采矿
                    // 经验值提升只作用于战斗成长，对生产岗无效，已移出
                    Attributes = new List<string> { "Attribute_Workaholic", "Attribute_Fast" },
                    AttributeWeights = new Dictionary<string, int>
                    {
                        { "Attribute_Workaholic", 4 },
                        { "Attribute_Fast", 1 }
                    },
                    // 爱抱怨属战斗类负面，制作只保留生产/物流类负面，均按中度档扣 2
                    NegativeAttributes = new Dictionary<string, int>
                    {
                        { "Attribute_Lazy", 2 },
                        { "Attribute_Slow", 2 }
                    },
                    Work = "WorkTypeCraft",
                    Hat = "Hat_Job06_Cm_T1",
                    // 高于伐木/采矿的 10：工作台是独占容量，玩家自身也要使用
                    Weight = 11
                },
                new AssignRule
                {
                    Id = "patrol",
                    DisplayName = "巡逻",
                    Attributes = new List<string>
                    {
                        "Attribute_Defense",
                        "Attribute_SwordTalent",
                        "Attribute_SuperPower",
                        "Attribute_BowTalent",
                        "Attribute_MagicTalent",
                        "Attribute_Brave",
                        "Attribute_Strong",
                        // 爱抱怨扣经验，给一个对应的正向成长收益
                        "Attribute_Smart"
                    },
                    AttributeWeights = new Dictionary<string, int>
                    {
                        { "Attribute_Defense", 3 },
                        { "Attribute_SwordTalent", 2 },
                        { "Attribute_SuperPower", 2 },
                        { "Attribute_BowTalent", 2 },
                        { "Attribute_MagicTalent", 1 },
                        { "Attribute_Brave", 1 },
                        { "Attribute_Strong", 1 },
                        { "Attribute_Smart", 1 }
                    },
                    NegativeAttributes = new Dictionary<string, int>
                    {
                        // 重度档：攻击频率 0.3 倍、攻击减半且暴击归零
                        { "Attribute_Coward", 3 },
                        { "Attribute_Powerless", 3 },
                        // 中度档：0.5 倍类
                        { "Attribute_Timid", 2 },
                        // 爱抱怨=经验获取减半，属战斗类负面
                        { "Attribute_Stupid", 2 }
                    },
                    Work = "WorkTypeDesignatedWorkplace_Patrol",
                    Hat = "Hat_Job02_Ln_T1",
                    Weight = 9
                },
                new AssignRule
                {
                    Id = "watchtower",
                    DisplayName = "瞭望塔",
                    // 与弩炮共用同一套加/扣分口径，力量攻击手与其他战斗正面同权
                    Attributes = new List<string> { "Attribute_Defense", "Attribute_SuperPower", "Attribute_Brave", "Attribute_Smart" },
                    AttributeWeights = new Dictionary<string, int>
                    {
                        { "Attribute_Defense", 3 },
                        { "Attribute_SuperPower", 2 },
                        { "Attribute_Brave", 2 },
                        { "Attribute_Smart", 1 }
                    },
                    NegativeAttributes = new Dictionary<string, int>
                    {
                        // 重度档 3 / 中度档 2
                        { "Attribute_Coward", 3 },
                        { "Attribute_Powerless", 3 },
                        { "Attribute_Timid", 2 },
                        { "Attribute_Stupid", 2 }
                    },
                    Work = "WTower",
                    Hat = "Hat_Job26_Hu_T1",
                    Weight = 9
                },
                new AssignRule
                {
                    Id = "ballista",
                    DisplayName = "弩炮",
                    // 与瞭望塔共用同一套加/扣分口径
                    Attributes = new List<string> { "Attribute_Defense", "Attribute_SuperPower", "Attribute_Brave", "Attribute_Smart" },
                    AttributeWeights = new Dictionary<string, int>
                    {
                        { "Attribute_Defense", 3 },
                        { "Attribute_SuperPower", 2 },
                        { "Attribute_Brave", 2 },
                        { "Attribute_Smart", 1 }
                    },
                    NegativeAttributes = new Dictionary<string, int>
                    {
                        // 重度档 3 / 中度档 2
                        { "Attribute_Coward", 3 },
                        { "Attribute_Powerless", 3 },
                        { "Attribute_Timid", 2 },
                        { "Attribute_Stupid", 2 }
                    },
                    Work = "Ballista",
                    Hat = "Hat_Job26_Hu_T1",
                    Weight = 9
                }
            };

            // 兜底：一条特性都没命中时给出采集建议
            cfg.Fallback = new AssignRule
            {
                Id = "fallback",
                DisplayName = "默认采集",
                Attributes = new List<string>(),
                Work = "WorkTypeDesignatedWorkplace_WorkHut_Lumberjack",
                Hat = "Hat_Job02_Ln_T1",
                Weight = 1,
                Reason = "未命中任何特性，按默认采集处理"
            };

            // 村民视角的战斗向帽子偏好（与岗位帽无关，只用于推荐展示）
            cfg.VillagerHatRules = CreateDefaultVillagerHatRules();

            // 生产类特性拆两组：强生产直接影响产出；弱通用只是有用，不专属生产
            cfg.StrongProductionAttributes = new List<string>
            {
                "Attribute_Workaholic",
                "Attribute_Idylic",
                "Attribute_Faithful",
                "Attribute_Satisfied"
            };

            cfg.WeakProductionAttributes = new List<string>
            {
                "Attribute_Lucky",
                "Attribute_Smart",
                "Attribute_Fast"
            };

            // 旧字段保留为两组并集，方便外部工具读取
            cfg.ProductionAttributes = new List<string>();
            cfg.ProductionAttributes.AddRange(cfg.StrongProductionAttributes);
            cfg.ProductionAttributes.AddRange(cfg.WeakProductionAttributes);

            // 没有规则但确实是岗位的建筑：不要被“折叠生活设施”误伤
            cfg.AlwaysShowWorkplaceNames = new List<string>
            {
                "教堂",
                "教会",
                "神殿",
                "巡逻"
            };

            // 岗位排除名单：按关键词包含匹配，覆盖营火/篝火及“骷髅篝火”这类同族变体
            cfg.ExcludedWorkplaceNames = new List<string>
            {
                "营火",
                "篝火"
            };

            // 白名单：篝火锅是摊位/工作锅，不是装饰篝火，必须保留
            cfg.ExcludedWorkplaceWhitelist = new List<string>
            {
                "篝火锅"
            };

            return cfg;
        }

        // 默认战斗向帽偏好：攻击高且无生产特性→弓箭手；防御高→战士；魔力高→法师
        static List<VillagerHatRule> CreateDefaultVillagerHatRules()
        {
            return new List<VillagerHatRule>
            {
                new VillagerHatRule
                {
                    Id = "archer",
                    DisplayName = "弓箭手",
                    Hat = "Hunter",
                    Category = "Attack",
                    Attributes = new List<string> { "Attribute_BowTalent" },
                    AttributeWeights = new Dictionary<string, int> { { "Attribute_BowTalent", 3 } },
                    // 防御高的人不适合弓箭手（钢铁之躯同属防御向）
                    ForbiddenAttributes = new List<string> { "Attribute_Defense", "Attribute_Strong" },
                    // 有生产类特性的人不推荐弓箭手
                    RequireNoProduction = true,

                    // 默认只排除强生产；改成 weak / all / none 可调整
                    ProductionExclude = "strong",
                    Weight = 10
                },
                new VillagerHatRule
                {
                    Id = "warrior",
                    DisplayName = "战士",
                    Hat = "Warrior",
                    Category = "Defense",
                    Attributes = new List<string> { "Attribute_Defense", "Attribute_SwordTalent", "Attribute_Strong", "Attribute_Brave", "Attribute_SuperPower" },
                    AttributeWeights = new Dictionary<string, int>
                    {
                        { "Attribute_Defense", 3 },
                        { "Attribute_SwordTalent", 2 },
                        { "Attribute_Strong", 1 },
                        { "Attribute_Brave", 1 },
                        { "Attribute_SuperPower", 1 }
                    },
                    Weight = 10
                },
                new VillagerHatRule
                {
                    Id = "mage",
                    DisplayName = "法师",
                    Hat = "Mage",
                    Category = "Magic",
                    Attributes = new List<string> { "Attribute_MagicTalent" },
                    AttributeWeights = new Dictionary<string, int> { { "Attribute_MagicTalent", 3 } },
                    Weight = 10
                }
            };
        }
    }
}
