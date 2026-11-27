using System;
using System.Collections.Generic;

namespace WarotaAutoAssign.Core
{
    // 特性键 -> 游戏内简体中文名
    // 数据来源：Warota_Data/sharedassets0.assets 内嵌本地化表的 Attribute_* 条目
    // 该表每条为「键 + 日文 + 英文 + 简体中文 + 繁体中文」，此处仅抽取简体中文
    // 禁止手写自译；游戏更新后若文案变化，应按同一路径重新解析本表
    internal static class AttributeNames
    {
        // 键为去掉 Attribute_ 前缀后的枚举名，比较时忽略大小写
        static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // 正向 / 生产向
            { "Strong", "钢铁之躯" },
            { "Workaholic", "专家工匠" },
            { "Fast", "疾速奔跑者" },
            { "SuperPower", "力量攻击手" },
            { "Idylic", "牧场达人" },
            // 游戏内实际枚举拼写为 Idylic，这里兼容插件历史写法 Idyllic
            { "Idyllic", "牧场达人" },
            { "Faithful", "祈祷之心" },
            { "Satisfied", "能忍耐" },
            { "Smart", "经验值提升" },
            { "Lucky", "掉落大师" },
            { "Full", "小食量" },
            { "LikeClean", "爱打扫" },
            // 战斗向
            { "Defense", "堡垒守卫" },
            { "Brave", "勇猛战士" },
            // 天赋类：游戏内仅存在 *Talent 条目，没有独立的 Sword/Bow/Magic 特性
            { "SwordTalent", "剑术天赋" },
            { "BowTalent", "弓术天赋" },
            { "MagicTalent", "魔术天赋" },
            // 简写兼容：评分表里出现的 Sword/Bow/Magic 均指对应天赋
            { "Sword", "剑术天赋" },
            { "Bow", "弓术天赋" },
            { "Magic", "魔术天赋" },
            // 负向
            { "Powerless", "软脚虾" },
            { "Weak", "纸糊防御力" },
            { "Slow", "慢吞吞" },
            { "Lazy", "爱偷懒" },
            { "Stupid", "爱抱怨" },
            { "Coward", "胆小鬼" },
            { "Timid", "临阵退缩" },
            { "Unlucky", "倒霉蛋" },
            { "Greedy", "贪心鬼" },
            { "Hungry", "贪吃鬼" },
            { "Sociable", "话唠" },
            { "Introvert", "不懂规矩" }
        };

        // 查询特性中文名
        public static bool TryGet(string key, out string name)
        {
            name = null;

            // 空键直接判定未命中
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            // 去掉 Attribute_ 前缀后查表
            var bare = key.Trim();
            if (bare.StartsWith("Attribute_", StringComparison.OrdinalIgnoreCase))
            {
                bare = bare.Substring("Attribute_".Length);
            }

            // 命中返回游戏原文，未命中保持 null 交由调用方回退
            return Names.TryGetValue(bare, out name);
        }

        // key -> 中文(中文) 的诊断用文本，未命中时只返回 key
        public static string Label(string key)
        {
            // 能查到中文就附带在括号里
            return TryGet(key, out var name) ? key + "(" + name + ")" : key;
        }
    }
}
