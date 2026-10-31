namespace Dsh.Tools;

using System.Collections;

/// <summary>判定一个值能不能无损表示成 JSON（上游 <c>util/values.isJsonValue</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它为什么在工具层而不在别处。</b> 上游这个谓词住在 `packages/util/values`，本仓
/// **没有**对应工程：那批 util 被分散落进了 `Dsh.Infra` / `Dsh.Cosmokit` / 各消费方。
/// 于是同一个判定在本仓有两份：`Dsh.Session.Persistence/LosslessJson`（判事件载荷）与
/// 这一份（判 schema 注解）。两份都各自有判据、都能被各自的变异打红，所以"双闸门"那条纪律
/// 成立；代价是**漂移**——`C268` 记着这件事，也记着合并的条件（`util/values` 真有一个
/// L2 工程、且不再需要认识 `SessionJsonValue` 这类上层类型的那一天）。
/// </para>
/// <para>
/// <b>判据是"能不能无损走一趟 JSON"，不是"看起来像 JSON"。</b> 被拒的四类：
/// ① <c>NaN</c> / <c>±Infinity</c> / <c>-0</c>（JSON 没有这三种值，写出去会变成 <c>null</c>
/// 或 <c>0</c>）；② 不属于本仓 JSON 字母表的 CLR 类型（<c>DateTime</c> / <c>Guid</c> /
/// <c>JsonElement</c> / 委托 / 任意类实例——它们写出去要么靠反射、要么根本写不出来）；
/// ③ 环（<c>JSON.stringify</c> 直接抛）；④ 稀疏/带装饰的容器（JS 里是可构造的，C# 里
/// 数组天然稠密，所以这一类在本仓只剩"容器自己实现了 <see cref="IList"/> 但枚举会抛"）。
/// </para>
/// <para>
/// <b>环检测按"当前路径"而不是"见过没有"。</b> 同一个对象在树里出现两次是合法的
/// （JSON 会展开两份），只有回到**祖先**才是环。写成全局 visited 会把合法的共享子结构
/// 误判成环——工具 schema 里的共享子 schema 很常见（同一条 <c>{ type: 'string' }</c>
/// 挂两处）。
/// </para>
/// <para>
/// <b>显式栈而不是递归。</b> 注解里的默认值可以是任意深的（模型给的 JSON 嵌几层没人管），
/// 而 .NET 的栈溢出是**不可捕获**的进程终止：一条能构造出来的深树会让测试宿主直接消失，
/// 报出来的是"没有汇总行"而不是"这条用例失败"。
/// </para>
/// </remarks>
internal static class LosslessJsonValue
{
    /// <summary>判定一个值能否无损表示成 JSON。</summary>
    /// <param name="value">候选值。</param>
    /// <returns>能则真。</returns>
    internal static bool Is(object? value)
    {
        var ancestors = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var tasks = new Stack<(object? Node, bool Leave)>();
        tasks.Push((value, false));

        while (tasks.Count > 0)
        {
            var (node, leave) = tasks.Pop();
            if (leave)
            {
                ancestors.Remove(node!);
                continue;
            }

            switch (node)
            {
                case null:
                case bool:
                case string:
                case sbyte:
                case byte:
                case short:
                case ushort:
                case int:
                case uint:
                case long:
                case ulong:
                    continue;

                case double number:
                    if (!double.IsFinite(number) || (number == 0 && double.IsNegative(number)))
                    {
                        return false;
                    }

                    continue;

                case float single:
                    if (!float.IsFinite(single) || (single == 0 && float.IsNegative(single)))
                    {
                        return false;
                    }

                    continue;

                case decimal:
                    continue;

                case IReadOnlyDictionary<string, object?> map:
                    if (!ancestors.Add(map))
                    {
                        return false;
                    }

                    tasks.Push((map, true));
                    foreach (var entry in map)
                    {
                        tasks.Push((entry.Value, false));
                    }

                    continue;

                case IList list:
                    if (!ancestors.Add(list))
                    {
                        return false;
                    }

                    tasks.Push((list, true));
                    for (var index = 0; index < list.Count; index++)
                    {
                        tasks.Push((list[index], false));
                    }

                    continue;

                default:
                    return false;
            }
        }

        return true;
    }
}
