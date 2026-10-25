namespace Dsh.Session.Persistence;

using Dsh.Session.Format;

/// <summary>判定一个**不透明载荷**能不能无损走一趟 JSON（上游 <c>snapshotJsonValue</c> 的判定半边）。</summary>
/// <remarks>
/// <para>
/// <b>为什么只做判定，不做快照。</b> 上游 <c>snapshotJsonValue</c> 走一遍同时做两件事：
/// 校验"能不能无损 JSON"，以及**深拷贝**一份脱离的副本。深拷贝的动机是 JS 的属性可能是
/// getter（"检查过的值"与"复制的值"可以是两个不同的值）；本仓的事件是不可变 record，
/// 属性没有副作用，拷贝换不来任何保证——**不可变本身就是快照**。
/// 所以这里只保留判定。
/// </para>
/// <para>
/// <b>白名单的边界是 CLR 类型，不是"普通对象原型"（`C147`）。</b> 上游能接受任意
/// <c>Object.prototype</c> 直系对象（JSON.stringify 展开它的可枚举属性）；C# 要枚举任意
/// 对象的属性只能反射，而本仓是 <c>TrimMode=link</c> + <c>IsAotCompatible</c>。
/// 所以本仓的规则是：**认得的形状通过，认不得的拒绝**——方向与上游一致（上游也拒
/// <c>Map</c>/<c>Set</c>/类实例），只是边界从"原型链"挪到了"类型清单"。
/// 实际后果：不透明载荷要么用 <see cref="SessionJsonValue"/>，要么用
/// <c>IReadOnlyDictionary&lt;string, object?&gt;</c> / <c>IReadOnlyList&lt;object?&gt;</c> 拼；
/// 一个自定义 DTO 在这里会被拒。
/// </para>
/// <para>
/// <b>环检测按"当前路径"而不是"见过没有"。</b> 同一个对象在树里出现两次是合法的
/// （JSON 会展开两份），只有回到**祖先**才是环。写成全局 visited 会把合法的
/// 共享子结构误判成环。
/// </para>
/// </remarks>
internal static class LosslessJson
{
    /// <summary>判定一个值能否无损表示成 JSON。</summary>
    /// <param name="value">候选值。</param>
    /// <returns>能则真。</returns>
    internal static bool IsLossless(object? value)
    {
        var ancestors = new HashSet<object>(ReferenceEqualityComparer.Instance);

        // 显式栈而不是递归：载荷可以是任意深的（工具结果里嵌着模型给的 JSON）。
        // Leave 任务负责把节点从"当前路径"里摘掉，与上游的 ancestors/leave 同构。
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

                case SessionJsonValue:
                    // 值模型自己已经拒掉了 NaN / ±Infinity / -0（`SessionJsonNumber.Of`），
                    // 所以它整棵子树天然无损，不必再走一遍。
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

                case IReadOnlyList<object?> list:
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
