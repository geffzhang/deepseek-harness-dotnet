namespace Dsh.Architecture.Tests;

using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

/// <summary>从元数据里认出"C# 15 的联合类型"，用于钉住哪些类型必须写成 <c>union</c>。</summary>
/// <remarks>
/// <para>
/// <b>判元数据，不判源码文本。</b> 与 <see cref="ReflectionScanner"/> 同一条理由：文本匹配会把
/// 注释里的 <c>union</c> 当成声明（<c>JsonSchemaGuard.cs</c> 的注释里就有好几处），也会漏掉
/// 一个声明跨行的写法。编译器给联合留下的痕迹在元数据里是确定的：类型上有
/// <c>[System.Runtime.CompilerServices.Union]</c>，实现 <c>IUnion</c>，且有 <c>object? Value</c>。
/// </para>
/// <para>
/// <b>为什么要读 <c>Value</c> 与 <c>IUnion</c>，而不只看那个特性。</b> 特性可以被任何人手写贴上，
/// 而"模式匹配测内容"这件事靠的是编译器生成的 <c>Value</c> 与运行时认的 <c>IUnion</c>。
/// 三者同时成立才说明"这真是一个联合"，只有特性成立说明有人手抄了一份标记。
/// </para>
/// <para>
/// <b>⚠️ <see cref="PEReader"/> 的生存期同样是硬约束。</b> <see cref="MetadataReader"/> 读的是
/// PEReader 持有的非托管内存（<see cref="ReflectionScanner"/> 那条注释里踩过一次：
/// 释放之后再读不是可捕获的异常，而是整个进程 <c>AccessViolationException</c>）。
/// 所以这里同样把读取关在一个作用域里，且每次进来先把流回卷——同一份流上第二次建
/// <see cref="PEReader"/> 会从上次停的位置开始读。
/// </para>
/// </remarks>
internal static class UnionScanner
{
    /// <summary>编译器打在联合类型上的标记特性。</summary>
    internal const string UnionAttributeName = "System.Runtime.CompilerServices.UnionAttribute";

    /// <summary>联合在运行期实现的那个接口（模式匹配与 <c>Value</c> 的落点）。</summary>
    internal const string UnionInterfaceName = "System.Runtime.CompilerServices.IUnion";

    /// <summary>一个被认出来的联合。</summary>
    /// <param name="Name">类型的完整名字（嵌套类型用 <c>+</c> 连接，与元数据一致）。</param>
    /// <param name="ImplementsIUnion">是否实现了 <c>IUnion</c>。</param>
    /// <param name="HasValueProperty">是否有名为 <c>Value</c> 的属性。</param>
    internal sealed record UnionType(string Name, bool ImplementsIUnion, bool HasValueProperty);

    /// <summary>扫一个程序集里的联合，附带"一共看了多少个类型"。</summary>
    /// <param name="pe">程序集字节流（本方法不关它）。</param>
    /// <returns>联合清单（按名字排序）与被检查的类型总数。</returns>
    internal static (IReadOnlyList<UnionType> Unions, int TypeCount) Scan(Stream pe)
    {
        if (pe.CanSeek)
        {
            pe.Position = 0;
        }

        using var image = new PEReader(pe, PEStreamOptions.LeaveOpen);
        if (!image.HasMetadata)
        {
            return ([], 0);
        }

        var metadata = image.GetMetadataReader();
        var unions = new List<UnionType>();
        var count = 0;
        foreach (var handle in metadata.TypeDefinitions)
        {
            count++;
            var definition = metadata.GetTypeDefinition(handle);
            if (!HasUnionAttribute(metadata, definition))
            {
                continue;
            }

            unions.Add(new UnionType(
                FullName(metadata, handle),
                ImplementsUnionInterface(metadata, definition),
                HasValueProperty(metadata, definition)));
        }

        unions.Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));
        return (unions, count);
    }

    private static bool HasUnionAttribute(MetadataReader metadata, TypeDefinition definition)
    {
        foreach (var handle in definition.GetCustomAttributes())
        {
            var attribute = metadata.GetCustomAttribute(handle);
            var name = ConstructorOwnerName(metadata, attribute.Constructor);
            if (string.Equals(name, UnionAttributeName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ImplementsUnionInterface(MetadataReader metadata, TypeDefinition definition)
    {
        foreach (var handle in definition.GetInterfaceImplementations())
        {
            var implementation = metadata.GetInterfaceImplementation(handle);
            if (string.Equals(EntityTypeName(metadata, implementation.Interface), UnionInterfaceName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasValueProperty(MetadataReader metadata, TypeDefinition definition)
    {
        foreach (var handle in definition.GetProperties())
        {
            if (string.Equals(metadata.GetString(metadata.GetPropertyDefinition(handle).Name), "Value", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>一个自定义特性的构造函数属于哪个类型（同程序集内是 <c>MethodDefinition</c>，否则是 <c>MemberReference</c>）。</summary>
    private static string? ConstructorOwnerName(MetadataReader metadata, EntityHandle constructor) =>
        constructor.Kind switch
        {
            HandleKind.MemberReference =>
                EntityTypeName(metadata, metadata.GetMemberReference((MemberReferenceHandle)constructor).Parent),
            HandleKind.MethodDefinition =>
                TypeDefinitionName(metadata, metadata.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType()),
            _ => null,
        };

    /// <summary>一个 <see cref="EntityHandle"/> 指向的类型全名（支持 TypeRef / TypeDef 两种落点）。</summary>
    private static string? EntityTypeName(MetadataReader metadata, EntityHandle handle) =>
        handle.Kind switch
        {
            HandleKind.TypeReference => TypeReferenceName(metadata, (TypeReferenceHandle)handle),
            HandleKind.TypeDefinition => TypeDefinitionName(metadata, (TypeDefinitionHandle)handle),
            HandleKind.TypeSpecification => null,
            _ => null,
        };

    private static string TypeReferenceName(MetadataReader metadata, TypeReferenceHandle handle)
    {
        var reference = metadata.GetTypeReference(handle);
        var space = metadata.GetString(reference.Namespace);
        var name = metadata.GetString(reference.Name);

        // 嵌套的 TypeRef 把外层放在 ResolutionScope 里：`JsonSchemaGuard+SchemaWalkTask` 这种。
        if (reference.ResolutionScope.Kind == HandleKind.TypeReference)
        {
            return TypeReferenceName(metadata, (TypeReferenceHandle)reference.ResolutionScope) + "+" + name;
        }

        return space.Length == 0 ? name : space + "." + name;
    }

    private static string TypeDefinitionName(MetadataReader metadata, TypeDefinitionHandle handle)
    {
        var definition = metadata.GetTypeDefinition(handle);
        var name = metadata.GetString(definition.Name);
        var declaring = definition.GetDeclaringType();
        if (declaring.IsNil)
        {
            var space = metadata.GetString(definition.Namespace);
            return space.Length == 0 ? name : space + "." + name;
        }

        return TypeDefinitionName(metadata, declaring) + "+" + name;
    }

    private static string FullName(MetadataReader metadata, TypeDefinitionHandle handle) =>
        TypeDefinitionName(metadata, handle);
}
