using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;

namespace WarotaAutoAssign.Core
{
    // 游戏内部 API 的反射访问层：全部按名字解析，避免编译期依赖游戏类型
    internal static class GameReflect
    {
        // 类型解析缓存（候选名组合 -> 结果）
        static readonly Dictionary<string, Type> TypeCache = new Dictionary<string, Type>();

        // 已记录过的失败项，避免日志刷屏
        static readonly HashSet<string> Warned = new HashSet<string>();

        // 反射访问实例成员时使用的绑定标记
        const BindingFlags InstanceFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        // 反射访问静态成员时使用的绑定标记
        const BindingFlags StaticFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

        // 日志快捷方式
        static ManualLogSource Log { get { return Plugin.Logger; } }

        // 按候选全名查找类型，找不到返回 null
        public static Type FindType(params string[] names)
        {
            // 组合成缓存键
            var key = string.Join("|", names ?? Array.Empty<string>());
            if (TypeCache.TryGetValue(key, out var cached))
            {
                return cached;
            }

            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            Type found = null;

            // 第一轮：按完整命名空间查找
            foreach (var asm in assemblies)
            {
                foreach (var name in names)
                {
                    var type = SafeGetType(asm, name);
                    if (type != null)
                    {
                        found = type;
                        break;
                    }
                }

                if (found != null)
                {
                    break;
                }
            }

            // 第二轮：按短名 + Game 命名空间查找，兼容命名空间变化
            if (found == null)
            {
                var shortNames = new HashSet<string>(names.Select(ShortName));
                foreach (var asm in assemblies)
                {
                    foreach (var type in SafeGetTypes(asm))
                    {
                        // 某些坏掉的泛型类型访问 Namespace/Name 会抛 TypeLoadException
                        // 必须逐个 try-catch 保护
                        string ns;
                        string tn;
                        try
                        {
                            ns = type.Namespace;
                            tn = type.Name;
                        }
                        catch
                        {
                            continue;
                        }

                        // 只接受游戏自己的命名空间，避免误命中引擎同名类型
                        if (ns == null || !ns.StartsWith("Game", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        if (shortNames.Contains(tn))
                        {
                            found = type;
                            break;
                        }
                    }

                    if (found != null)
                    {
                        break;
                    }
                }
            }

            // 写入缓存（null 也缓存，避免反复扫描）
            TypeCache[key] = found;

            // 成功解析时输出一条日志，便于排查
            if (found != null)
            {
                Log?.LogInfo("[reflect] 类型 " + names[0] + " -> " + found.FullName + " (" + found.Assembly.GetName().Name + ")");
            }
            else
            {
                Log?.LogWarning("[reflect] 未找到类型 " + string.Join(" / ", names));
            }

            return found;
        }

        // 遍历给定实例的所有元素（兼容 il2cpp List 代理）
        public static IEnumerable<object> Enumerate(object container)
        {
            // 空容器直接返回
            if (container == null)
            {
                yield break;
            }

            // 标准 IEnumerable 优先
            if (container is IEnumerable enumerable)
            {
                foreach (var item in enumerable)
                {
                    yield return item;
                }

                yield break;
            }

            // 退化路径：通过 Count / Item 索引访问
            var countObj = Read(container, "Count", "Length", "count");
            if (countObj == null)
            {
                yield break;
            }

            var count = Convert.ToInt32(countObj);
            for (var i = 0; i < count; i++)
            {
                // 依次尝试常见索引器名称
                var item = ReadIndexed(container, i);
                if (item != null)
                {
                    yield return item;
                }
            }
        }

        // 读取索引器元素
        public static object ReadIndexed(object target, int index)
        {
            if (target == null)
            {
                return null;
            }

            for (var type = target.GetType(); type != null; type = type.BaseType)
            {
                // 找到名为 Item 的索引器
                foreach (var prop in type.GetProperties(InstanceFlags))
                {
                    if (prop.GetIndexParameters().Length != 1)
                    {
                        continue;
                    }

                    try
                    {
                        return prop.GetValue(target, new object[] { index });
                    }
                    catch
                    {
                        // 忽略类型不匹配的索引器
                    }
                }
            }

            return null;
        }

        // 读取成员（属性优先，其次字段），支持按候选名依次尝试
        public static object Read(object target, params string[] names)
        {
            if (target == null)
            {
                return null;
            }

            for (var type = target.GetType(); type != null; type = type.BaseType)
            {
                foreach (var name in names)
                {
                    // 先试属性
                    var prop = type.GetProperty(name, InstanceFlags);
                    if (prop != null && prop.GetIndexParameters().Length == 0)
                    {
                        try
                        {
                            return prop.GetValue(target);
                        }
                        catch
                        {
                            // 属性 getter 抛错时继续尝试下一个名字
                        }
                    }

                    // 再试字段
                    var field = type.GetField(name, InstanceFlags);
                    if (field != null)
                    {
                        try
                        {
                            return field.GetValue(target);
                        }
                        catch
                        {
                            // 同上
                        }
                    }
                }
            }

            return null;
        }

        // 写入成员（属性优先，其次字段），返回是否写入成功
        public static bool Write(object target, object value, params string[] names)
        {
            if (target == null)
            {
                return false;
            }

            for (var type = target.GetType(); type != null; type = type.BaseType)
            {
                foreach (var name in names)
                {
                    // 先试可写属性
                    var prop = type.GetProperty(name, InstanceFlags);
                    if (prop != null && prop.GetIndexParameters().Length == 0 && prop.CanWrite)
                    {
                        try
                        {
                            prop.SetValue(target, value);
                            return true;
                        }
                        catch
                        {
                            // 属性写入失败时继续尝试字段
                        }
                    }

                    // 再试字段
                    var field = type.GetField(name, InstanceFlags);
                    if (field != null)
                    {
                        try
                        {
                            field.SetValue(target, value);
                            return true;
                        }
                        catch
                        {
                            // 继续尝试下一个名字
                        }
                    }
                }
            }

            return false;
        }

        // 读取静态成员（属性优先，其次字段），沿基类链向上查找
        public static object ReadStatic(Type type, params string[] names)
        {
            if (type == null)
            {
                return null;
            }

            for (var current = type; current != null; current = current.BaseType)
            {
                foreach (var name in names)
                {
                    // 先试属性
                    var prop = current.GetProperty(name, StaticFlags);
                    if (prop != null && prop.GetIndexParameters().Length == 0)
                    {
                        try
                        {
                            return prop.GetValue(null);
                        }
                        catch
                        {
                            // 静态 getter 抛错时继续尝试下一个名字
                        }
                    }

                    // 再试字段
                    var field = current.GetField(name, StaticFlags);
                    if (field != null)
                    {
                        try
                        {
                            return field.GetValue(null);
                        }
                        catch
                        {
                            // 同上
                        }
                    }
                }
            }

            return null;
        }

        // 读取嵌套成员：先找容器成员，再从容器里读叶子成员
        public static object ReadNested(object target, string[] containerNames, params string[] leafNames)
        {
            // 直接在目标上找叶子
            var direct = Read(target, leafNames);
            if (direct != null)
            {
                return direct;
            }

            // 再找容器对象
            var container = Read(target, containerNames);
            if (container == null)
            {
                return null;
            }

            return Read(container, leafNames);
        }

        // 调用实例方法：按候选方法名 + 参数个数匹配，返回是否成功
        public static bool TryCall(object target, string label, string[] methodNames, object[][] argumentVariants, out string error)
        {
            // 返回值不需要时丢弃
            return TryInvoke(target, label, methodNames, argumentVariants, out _, out error);
        }

        // 调用实例方法并带回原始返回值（bool 返回值的方法需要用它判断是否真的生效）
        public static bool TryInvoke(object target, string label, string[] methodNames, object[][] argumentVariants, out object result, out string error)
        {
            result = null;
            error = null;

            // 目标为空直接失败
            if (target == null)
            {
                error = "目标对象为空";
                return false;
            }

            var type = target.GetType();
            var methods = type.GetMethods(InstanceFlags | BindingFlags.FlattenHierarchy)
                .Where(m => !m.IsStatic && methodNames.Contains(m.Name))
                .ToArray();

            // 一个候选方法都没找到时记录签名提示
            if (methods.Length == 0)
            {
                error = "类型 " + type.Name + " 上不存在方法 " + string.Join(" / ", methodNames);
                WarnOnce(type.Name + "|" + string.Join(",", methodNames), "[reflect] " + error);
                return false;
            }

            // 逐个方法 + 逐个参数组合尝试
            foreach (var method in methods)
            {
                foreach (var args in argumentVariants)
                {
                    if (args == null || method.GetParameters().Length != args.Length)
                    {
                        continue;
                    }

                    if (!TryBuildArguments(method, args, out var converted))
                    {
                        continue;
                    }

                    try
                    {
                        // 把原始返回值带回给调用方
                        result = method.Invoke(target, converted);
                        // “已调用”只代表反射调用没抛错，真实是否生效要看返回值
                        Log?.LogInfo("[call] " + label + " -> " + method.Name + "(" + DescribeTypes(method) + ") 已调用，返回=" + DescribeValue(result));
                        return true;
                    }
                    catch (Exception ex)
                    {
                        // 目标方法内部抛错，属于运行时语义问题，记录但不中断
                        var inner = ex.InnerException ?? ex;
                        WarnOnce(type.Name + "|" + method.Name + "|invoke", "[call] " + label + " 调用 " + method.Name + " 抛错: " + inner.GetType().Name + " " + inner.Message);
                    }
                }
            }

            error = "方法 " + methods[0].Name + " 的参数无法匹配（可用签名: " + string.Join(" ; ", methods.Select(m => m.Name + "(" + DescribeTypes(m) + ")")) + "）";
            WarnOnce(type.Name + "|" + methods[0].Name + "|args", "[reflect] " + error);
            return false;
        }

        // 反射返回值的简短描述：区分“调用成功”和“游戏返回 false”
        public static string DescribeValue(object value)
        {
            if (value == null)
            {
                return "null";
            }

            if (value is bool flag)
            {
                return flag ? "True" : "False";
            }

            var text = value.ToString();
            if (text != null && text.Length > 60)
            {
                text = text.Substring(0, 60) + "…";
            }

            return value.GetType().Name + ":" + text;
        }

        // 列出对象上名字包含关键字的成员及当前值，用于派工失败时定位“游戏侧是否满员”
        public static string DescribeMembers(object target, string keyword)
        {
            if (target == null)
            {
                return "目标为空";
            }

            var parts = new List<string>();
            for (var type = target.GetType(); type != null && type != typeof(object); type = type.BaseType)
            {
                foreach (var field in type.GetFields(InstanceFlags))
                {
                    if (field.Name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    try
                    {
                        parts.Add(field.Name + "=" + DescribeValue(field.GetValue(target)));
                    }
                    catch
                    {
                        parts.Add(field.Name + "=<读取失败>");
                    }

                    if (parts.Count >= 12)
                    {
                        return string.Join("；", parts);
                    }
                }

                foreach (var prop in type.GetProperties(InstanceFlags))
                {
                    if (prop.GetIndexParameters().Length > 0
                        || prop.Name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    try
                    {
                        parts.Add(prop.Name + "=" + DescribeValue(prop.GetValue(target)));
                    }
                    catch
                    {
                        // 属性 getter 抛错时跳过，不影响其余诊断
                    }

                    if (parts.Count >= 12)
                    {
                        return string.Join("；", parts);
                    }
                }
            }

            return parts.Count == 0 ? "无含“" + keyword + "”的成员" : string.Join("；", parts);
        }

        // 列出对象上名字包含关键字的方法签名，用于发现替代派工/解除接口
        public static string DescribeMethods(object target, string keyword)
        {
            if (target == null)
            {
                return "目标为空";
            }

            var methods = target.GetType().GetMethods(InstanceFlags | BindingFlags.FlattenHierarchy)
                .Where(m => !m.IsStatic && m.Name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(m => m.Name + "(" + DescribeTypes(m) + ")")
                .Distinct()
                .Take(15)
                .ToList();

            return methods.Count == 0 ? "无含“" + keyword + "”的方法" : string.Join(" ; ", methods);
        }

        // 把 object[] 转换成方法参数类型
        static bool TryBuildArguments(MethodInfo method, object[] args, out object[] converted)
        {
            converted = new object[args.Length];
            var parameters = method.GetParameters();

            for (var i = 0; i < args.Length; i++)
            {
                if (!TryConvert(args[i], parameters[i].ParameterType, out converted[i]))
                {
                    return false;
                }
            }

            return true;
        }

        // 单个参数的类型转换：字符串到枚举/数值，数值到枚举等
        static bool TryConvert(object value, Type targetType, out object result)
        {
            result = null;

            // 目标允许 null
            if (value == null)
            {
                result = targetType.IsValueType ? Activator.CreateInstance(targetType) : null;
                return true;
            }

            // 类型已匹配
            if (targetType.IsInstanceOfType(value))
            {
                result = value;
                return true;
            }

            // 目标为枚举：支持 "WorkTypeXxx"、"Xxx"、数字字符串
            if (targetType.IsEnum)
            {
                var text = value as string;
                if (text != null)
                {
                    if (TryParseEnum(targetType, text, out result))
                    {
                        return true;
                    }

                    return false;
                }

                try
                {
                    result = Enum.ToObject(targetType, value);
                    return true;
                }
                catch
                {
                    return false;
                }
            }

            // 目标为整数：字符串先按数字解析
            if (targetType == typeof(int) || targetType == typeof(long) || targetType == typeof(short))
            {
                var text = value as string;
                if (text != null)
                {
                    if (!int.TryParse(text, out var parsed))
                    {
                        return false;
                    }

                    result = Convert.ChangeType(parsed, targetType);
                    return true;
                }
            }

            // 其余数值/字符串转换交给 Convert
            try
            {
                result = Convert.ChangeType(value, targetType);
                return true;
            }
            catch
            {
                return false;
            }
        }

        // 枚举解析：先精确，再忽略大小写，最后按“成员名后缀”匹配
        static bool TryParseEnum(Type enumType, string text, out object result)
        {
            result = null;

            try
            {
                result = Enum.Parse(enumType, text, true);
                return true;
            }
            catch
            {
                // 继续宽松匹配
            }

            foreach (var name in Enum.GetNames(enumType))
            {
                // 允许玩家只写后缀，例如 "WorkHut_Mining"
                if (text.EndsWith(name, StringComparison.OrdinalIgnoreCase) || name.EndsWith(text, StringComparison.OrdinalIgnoreCase))
                {
                    result = Enum.Parse(enumType, name);
                    return true;
                }
            }

            return false;
        }

        // 把值转成可读字符串（枚举取名字）
        public static string Describe(object value)
        {
            if (value == null)
            {
                return null;
            }

            if (value is string text)
            {
                return text;
            }

            if (value.GetType().IsEnum)
            {
                return value.ToString();
            }

            try
            {
                return Convert.ToString(value);
            }
            catch
            {
                return null;
            }
        }

        // 把特性值统一成 Attribute_* 键
        public static string ToAttributeKey(object raw, Type declaredEnumType)
        {
            if (raw == null)
            {
                return null;
            }

            // 枚举类型：直接取名字
            if (raw.GetType().IsEnum)
            {
                return NormalizeAttributeKey("Attribute_" + raw);
            }

            // 整数：用声明类型反查枚举名
            if (raw is int intValue && declaredEnumType != null && declaredEnumType.IsEnum)
            {
                var name = Enum.GetName(declaredEnumType, intValue);
                return name == null ? null : NormalizeAttributeKey("Attribute_" + name);
            }

            var text = raw as string;
            if (text == null)
            {
                return null;
            }

            // 字符串可能已经是完整键
            var key = text.StartsWith("Attribute_", StringComparison.OrdinalIgnoreCase) ? text : "Attribute_" + text;
            return NormalizeAttributeKey(key);
        }

        // 特性键归一化：游戏枚举拼写为 Idyllic（双 l），本地化表与配置统一用 Idylic（单 l）
        public static string NormalizeAttributeKey(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return key;
            }

            return string.Equals(key, "Attribute_Idyllic", StringComparison.OrdinalIgnoreCase)
                ? "Attribute_Idylic"
                : key;
        }

        // 输出版本诊断：类型是否存在、成员与方法签名
        public static void DumpType(Type type, string title)
        {
            if (type == null)
            {
                Log?.LogWarning("[diag] " + title + ": 类型未找到");
                return;
            }

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("[diag] ==== " + title + " : " + type.FullName + " ====");

            // 列出属性与字段
            foreach (var prop in type.GetProperties(InstanceFlags).Take(60))
            {
                sb.AppendLine("[diag]   prop " + prop.PropertyType.Name + " " + prop.Name);
            }

            foreach (var field in type.GetFields(InstanceFlags).Take(60))
            {
                sb.AppendLine("[diag]   field " + field.FieldType.Name + " " + field.Name);
            }

            // 列出与工作/帽子相关的方法签名，便于后续校准
            foreach (var method in type.GetMethods(InstanceFlags).Where(m => IsInterestingName(m.Name)).Take(80))
            {
                sb.AppendLine("[diag]   method " + method.Name + "(" + DescribeTypes(method) + ")");
            }

            Log?.LogInfo(sb.ToString());
        }

        // 只输出和分配相关的方法，减少日志体积
        static bool IsInterestingName(string name)
        {
            var lowered = name.ToLowerInvariant();
            return lowered.Contains("work") || lowered.Contains("hat") || lowered.Contains("equip") || lowered.Contains("assign") || lowered.Contains("dispatch");
        }

        // 生成参数类型描述
        public static string DescribeTypes(MethodInfo method)
        {
            return string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name));
        }

        // 只在首次出现时记录告警
        static void WarnOnce(string key, string message)
        {
            if (Warned.Add(key))
            {
                Log?.LogWarning(message);
            }
        }

        // 取短名
        static string ShortName(string name)
        {
            var index = name.LastIndexOf('.');
            return index >= 0 ? name.Substring(index + 1) : name;
        }

        // 安全的 GetType
        static Type SafeGetType(Assembly assembly, string name)
        {
            try
            {
                return assembly.GetType(name, false);
            }
            catch
            {
                return null;
            }
        }

        // 安全的 GetTypes
        static IEnumerable<Type> SafeGetTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                return ex.Types.Where(t => t != null);
            }
            catch
            {
                return Array.Empty<Type>();
            }
        }
    }
}
