namespace Dsh.Schema;

using Dsh.Cosmokit;

/// <summary>把规范化后的配置值还原成"用户写得出来的形状"（上游 <c>Schema.prototype.simplify</c>）。</summary>
/// <remarks>
/// <para>
/// <b>裁决者是上游 <c>vendor/schemastery/src/index.ts:422-457</c></b>，逐句对着写：
/// 先解 <c>VolatileRef</c>、再两处判「等于 <c>meta.default</c> 就返回 <c>null</c>」
/// （<c>dict</c> 用 strict 比较）、然后按 <c>object</c>／<c>dict</c>／<c>array</c>／
/// <c>tuple</c>／<c>intersect</c>／<c>union</c> 六类递归，其余类型原样返回。
/// </para>
/// <para>
/// <b>返回 <c>null</c> 不是"值为空"，是"这个键可以省略"</b>：上游 <c>object</c> 分支用
/// <c>!isNullable(item)</c> 决定是否写键，<c>dict</c> 分支则一律写。
/// 调用方（<c>Loader</c> 的写回钩子）把根级 <c>null</c> 原样写回，
/// 与上游 <c>unparse.call(Config, config)</c> 返回 <c>null</c> 同形。
/// </para>
/// <para>
/// ⚠️ **§374 / <c>C057</c>**：这条是「剥掉 schema 填进去的默认值」，
/// <b>不是</b>「靠对象比较猜默认值」—— 判据只读 <c>SchemaMeta.Default</c>，
/// 于是「用户真的写了这个值」与「schema 填的」在上游语义里本来就同形
/// （上游 <c>simplify</c> 也会把它删掉）。没有任何猜测分支。
/// </para>
/// </remarks>
internal static class SchemaSimplifier
{
    /// <summary>简化一份规范化后的值。</summary>
    /// <param name="schema">这一格的配置 schema。</param>
    /// <param name="value">规范化后的值。</param>
    /// <returns>用户写得出来的形状；整个键可省略时返回 <see langword="null"/>。</returns>
    public static object? Simplify(SchemaNode schema, object? value)
    {
        // 上游 isVolatile(value) → value.get()：稳定引用在比较之前先解包。
        if (value is VolatileRef reference)
        {
            value = reference.Get();
        }

        // 上游 deepEqual(value, this.meta.default, this.type === 'dict')。
        // 第三参数 strict 只有 dict 打开，逐字照抄。
        var strict = schema.Type == SchemaTypes.Dict;
        if (CosmoValues.DeepEqual(value, schema.Meta.Default, strict))
        {
            return null;
        }

        // 上游 isNullable(value)（null / undefined 同一支）；C# 只有 null。
        if (value is null)
        {
            return null;
        }

        switch (schema.Type)
        {
            case SchemaTypes.Object or SchemaTypes.Dict when value is IDictionary<string, object?> map:
            {
                var result = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var pair in map)
                {
                    SchemaNode? child = schema.Type == SchemaTypes.Object
                        ? schema.Fields is { } fields && fields.TryGetValue(pair.Key, out var field) ? field : null
                        : schema.Inner;
                    var item = child is null ? pair.Value : Simplify(child, pair.Value);
                    // object 丢掉「可省略」的键；dict 连 null 都写（上游 result[key] = item）。
                    if (schema.Type == SchemaTypes.Dict || item is not null)
                    {
                        result[pair.Key] = item;
                    }
                }

                return CosmoValues.DeepEqual(result, schema.Meta.Default, strict) ? null : result;
            }

            case SchemaTypes.Array or SchemaTypes.Tuple when value is IList<object?> items:
            {
                var result = new List<object?>(items.Count);
                for (var index = 0; index < items.Count; index++)
                {
                    SchemaNode? child = schema.Type == SchemaTypes.Array
                        ? schema.Inner
                        : schema.List is { } members && index < members.Count ? members[index] : null;
                    result.Add(child is null ? items[index] : Simplify(child, items[index]));
                }

                return result;
            }

            case SchemaTypes.Intersect:
            {
                var result = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var member in schema.List ?? [])
                {
                    // 上游 Object.assign(result, item.simplify(value))：
                    // 非对象（含 null）的_member 结果是 no-op。
                    if (Simplify(member, value) is IDictionary<string, object?> part)
                    {
                        foreach (var pair in part)
                        {
                            result[pair.Key] = pair.Value;
                        }
                    }
                }

                return result;
            }

            case SchemaTypes.Union:
                foreach (var member in schema.List ?? [])
                {
                    // 上游 try { Schema.resolve(value, schema, {}); return schema.simplify(value) } catch {}
                    // Validate 与 resolveConfig 走同一个 SchemaResolver，失败以 Issues 表达。
                    if (member.Validate(value).Issues is { Count: > 0 })
                    {
                        continue;
                    }

                    return Simplify(member, value);
                }

                return value;

            default:
                return value;
        }
    }
}
