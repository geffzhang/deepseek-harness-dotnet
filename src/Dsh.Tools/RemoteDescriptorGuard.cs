namespace Dsh.Tools;

using System.Diagnostics.CodeAnalysis;
using Dsh.Rpc;
using System.Reflection;

/// <summary>
/// 校验手写的 <see cref="RemoteMethodDescriptor"/> 与真实方法实现是否一致
/// （差异账 <c>N030</c> 的守卫判据）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这个类存在的唯一理由：手写 descriptor 必然与实现脱节。</b>
/// 上游的参数契约由 <c>typert/generator</c> 从 TypeScript AST 生成，加了参数忘了改描述符
/// 这件事**在编译期就会失败**（生成器读的是同一份源码）。本仓没有生成器，
/// 参数声明由人写，于是"方法加了参数、descriptor 忘了改"成了编译器抓不到的错——
/// 而这种错的后果很隐蔽：线上调用会少传一个参数，<b>运行期才炸，且炸在调用方</b>。
/// </para>
/// <para>
/// <b>⚠️ 它能保证什么、不能保证什么（这条必须写清楚）。</b>
/// 能保证：descriptor 指向的方法真的存在；参数**个数**与**顺序**一致；
/// 每个 <c>parameters[i].Name</c> 真的是方法第 i 个参数的源码名；
/// <c>HasCancellationParameter</c> 与"方法末尾是否真有那个参数"一致。
/// <b>⚠️ 反射受 AOT 车道约束</b>——<c>GetMethod</c>／<c>GetMethods</c> 要求被检类型标注
/// <c>DynamicallyAccessedMembers(PublicMethods)</c>，否则 IL2070（<c>C022</c> 的 AOT 纪律）。
/// 这是真实约束不是障碍：调用点本就持有具体类型，标注只是把意图显式化。
/// </para>
/// <para>
/// <b>不能保证：类型与 codec 匹配</b>——C# 的参数类型与线上 codec 的对应关系是另一层语义，
/// 判据判不出"这个 <c>string</c> 参数该用哪种 codec"。那部分仍需人工核对，
/// 是 <c>N030</c> 里如实登记的残余风险。
/// </para>
/// </remarks>
public static class RemoteDescriptorGuard
{
    /// <summary>一处不一致。</summary>
    /// <param name="Descriptor">出问题的描述符（<see cref="RemoteMethodDescriptor.Method"/> + 服务键）。</param>
    /// <param name="Problem">不一致的具体说明（可直接进诊断消息）。</param>
    public sealed record Violation(RemoteMethodDescriptor Descriptor, string Problem)
    {
        /// <summary>可读的一行诊断。</summary>
        public override string ToString() => $"{Describe(Descriptor)}: {Problem}";
    }

    /// <summary>
    /// 校验一个描述符与承载它的类型。
    /// </summary>
    /// <param name="implementation">定义该方法的类型。</param>
    /// <param name="descriptor">手写的描述符。</param>
    /// <returns>空列表表示一致。</returns>
    /// <remarks>
    /// <b>⚠️ 校验顺序有意：先找方法、再比参数。</b> 方法都找不到时逐参数比对毫无意义，
    /// 报一堆"第 3 个参数对不上"只会把真正的原因（方法名写错了）埋在噪音里。
    /// </remarks>
    public static IReadOnlyList<Violation> Check(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type implementation,
        RemoteMethodDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(implementation);
        ArgumentNullException.ThrowIfNull(descriptor);

        var violations = new List<Violation>();
        var memberName = descriptor.Implementation ?? descriptor.Method;

        var method = implementation.GetMethod(
            memberName,
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        if (method is null)
        {
            violations.Add(new Violation(
                descriptor,
                $"type {implementation.Name} has no public instance method '{memberName}'"));
            return violations;
        }

        // 参数位 = 业务参数 + 可选的取消信号位。上游把 signal 追加在业务参数之后，
        // 所以"业务参数个数"是 method 参数个数减去取消位。
        var actual = method.GetParameters();
        var expected = descriptor.Parameters.Count + (descriptor.HasCancellationParameter ? 1 : 0);

        if (actual.Length != expected)
        {
            violations.Add(new Violation(
                descriptor,
                $"'{memberName}' takes {actual.Length} parameter(s) but the descriptor declares "
                + $"{descriptor.Parameters.Count} business + {(descriptor.HasCancellationParameter ? 1 : 0)} cancellation "
                + $"= {expected}"));
            // 个数都对不上就不再逐参数比：后面的错位全是这一个原因派生的。
            return violations;
        }

        for (var index = 0; index < descriptor.Parameters.Count; index += 1)
        {
            var declared = descriptor.Parameters[index];
            var real = actual[index];
            if (!string.Equals(declared.Name, real.Name, StringComparison.Ordinal))
            {
                violations.Add(new Violation(
                    descriptor,
                    $"parameter {index} is named '{real.Name}' in '{memberName}' "
                    + $"but the descriptor calls it '{declared.Name}'"));
            }
        }

        if (descriptor.HasCancellationParameter)
        {
            var last = actual[^1];
            // ⚠️ 取消位的类型不做强绑定：上游记的是 `parameter: 'signal'` 这个名字，
            //    本仓的信号类型可能是 CancellationToken 也可能是自己的 AbortSignal，
            //    两边都合法。判据只钉"位置在末尾"，类型由调用方保证。
            if (!string.Equals(last.Name, "signal", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(last.Name, "cancellationToken", StringComparison.OrdinalIgnoreCase))
            {
                violations.Add(new Violation(
                    descriptor,
                    $"cancellation parameter of '{memberName}' is named '{last.Name}'; "
                    + "expected a trailing 'signal' or 'cancellationToken' parameter"));
            }
        }

        return violations;
    }

    /// <summary>
    /// 校验一个类型上**全部**标注了 <see cref="RemoteMethodAttribute"/> 的方法都有对应描述符。
    /// </summary>
    /// <param name="implementation">要扫描的类型。</param>
    /// <param name="descriptors">这个类型的手写描述符集合。</param>
    /// <returns>空列表表示一致。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 双向检查，两个方向都会出错：</b>
    /// </para>
    /// <list type="bullet">
    /// <item><b>标了标注但没有描述符</b> ⇒ 这个方法声称要暴露，却没有任何调用契约。
    /// 线上它不可达，但开发者以为它可达（<b>最隐蔽的一种</b>）。</item>
    /// <item><b>有描述符但没标注注</b> ⇒ 契约指向一个没被声明为远端的方法。多出现在改名之后。</item>
    /// </list>
    /// </remarks>
    public static IReadOnlyList<string> CheckType(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type implementation,
        IReadOnlyList<RemoteMethodDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(implementation);
        ArgumentNullException.ThrowIfNull(descriptors);

        var problems = new List<string>();

        var marked = implementation
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => method.GetCustomAttribute<RemoteMethodAttribute>(inherit: true) is not null)
            .ToArray();

        var declaredMembers = new HashSet<string>(
            descriptors.Select(descriptor => descriptor.Implementation ?? descriptor.Method),
            StringComparer.Ordinal);

        foreach (var method in marked)
        {
            if (!declaredMembers.Contains(method.Name))
            {
                problems.Add(
                    $"{implementation.Name}.{method.Name} carries [RemoteMethod] but has no descriptor");
            }
        }

        var markedNames = new HashSet<string>(marked.Select(method => method.Name), StringComparer.Ordinal);
        foreach (var descriptor in descriptors)
        {
            var member = descriptor.Implementation ?? descriptor.Method;
            if (!markedNames.Contains(member))
            {
                problems.Add(
                    $"{Describe(descriptor)} has a descriptor but {implementation.Name}.{member} is not marked [RemoteMethod]");
            }
        }

        foreach (var descriptor in descriptors)
        {
            problems.AddRange(Check(implementation, descriptor).Select(violation => violation.ToString()));
        }

        return problems;
    }

    private static string Describe(RemoteMethodDescriptor descriptor) =>
        $"{descriptor.Namespace ?? descriptor.Service}/{descriptor.WireMethod}";
}
