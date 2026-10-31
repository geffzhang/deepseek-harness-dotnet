namespace Dsh.Tools;

using Dsh.Ai;

/// <summary>作者面 schema DSL 的编译器（上游 <c>packages/core/tools/src/schema.ts</c> 的编译层）。</summary>
/// <remarks>
/// <para>
/// <b>它在守卫之前，是三层里的第一层。</b> 这一层吃的是**作者写的**方言
/// （<c>{ type: 'string' }</c>／<c>{ type: 'json' }</c>／属性上的 <c>required: true</c>），
/// 产出的是**受支持子集**的原始 JSON Schema；随后 <see cref="JsonSchemaGuard"/> 判这棵原始树
/// "能不能用"，<see cref="JsonSchemaValueValidation"/> 再判"某个值符不符合它"。
/// 作者方言里有三样东西是**只在作者面存在**的：<c>{ type: 'json' }</c>（编译成只带注解的空 schema）、
/// 属性级的 <c>required: true</c>（编译成上一层的 <c>required</c> 名字数组）、
/// 以及"键必须落在词表里"这套白名单检查（原始 JSON Schema 侧反而更宽）。
/// </para>
/// <para>
/// <b>它只做翻译，不做判定。</b> 标量 <c>enum</c> 的值类型对不对、<c>const</c> 在不在
/// <c>enum</c> 里、<c>oneOf</c> 至少两支——这三条上游都留给 <see cref="JsonSchemaGuard"/>。
/// 这条分工不是洁癖：本仓的值校验也吃原始 schema（PTC 生成器直接构造一棵），若编译层顺手判一遍，
/// 同一个约束就会有两份判据，而某天只会有一处被改。
/// </para>
/// <para>
/// <b>为什么输入是 <see cref="object"/> 而不是一组 <c>record</c>。</b> 上游的
/// <c>ValueSchemaSpec</c> 是**纯类型级**的（编译期检查作者写的形式，运行期它就是普通对象字面量），
/// 上游 spec 里"runtime-forged author forms"那一整条用例喂的正是一堆**绕过类型**的畸形对象。
/// 本仓照这个事实办：入口收 <see cref="object"/>，形状判定全在运行期。给作者另造一套
/// <c>record</c> 层次会让"编译器吃的是什么"变成两套表示（一套给作者、一套给运行期），
/// 而它们之间还得再有一个转换器——那是上游没有的东西。
/// </para>
/// </remarks>
public static class AuthorSchema
{
    /// <summary>每个作者节点都允许的注解关键字，顺序即写进输出树的顺序。</summary>
    /// <remarks>
    /// 顺序是判据（输出树的键序跟着它走，而"注解在 <c>type</c> 之后"这件事在
    /// <see cref="CopyAnnotations"/> 的调用点上就能读出来）。
    /// </remarks>
    private static readonly string[] AnnotationKeys = ["description", "title", "default", "examples"];

    /// <summary>编译一个值 schema 根。</summary>
    /// <param name="spec">作者方言（可能是任意 CLR 值，函数对它是**全函数**）。</param>
    /// <returns>断言之后的原始 schema 句柄。</returns>
    /// <exception cref="JsonSchemaError">作者方言不合规，或编译结果落在受支持子集之外。</exception>
    /// <remarks>
    /// <b>诊断里的根叫 <c>schema</c>。</b> 上游把路径字面量写死在两个入口里
    /// （<c>'schema'</c> 与 <c>'parameters'</c>），于是违规读起来是
    /// <c>schema.items must be a value schema object</c>。名字不一样不只是文风：
    /// 读它们的是两个不同的人（写输出 schema 的作者 vs 写参数 schema 的作者）。
    /// </remarks>
    public static JsonSchemaNode CompileValueSpec(object? spec) =>
        JsonSchemaGuard.AssertSupportedJsonSchema(CompileValueSchema(spec, "schema"));

    /// <summary>编译一个隐式参数根（"值的映射"，不是显式的对象节点）。</summary>
    /// <param name="spec">作者方言：属性名到属性 schema 的映射。</param>
    /// <returns>断言之后的原始 schema 句柄（根是**开放**对象）。</returns>
    /// <exception cref="JsonSchemaError">作者方言不合规，或编译结果落在受支持子集之外。</exception>
    /// <remarks>
    /// <para>
    /// <b>根没有 <c>additionalProperties</c>，这是有意的。</b> 隐式参数根是**开放**的：
    /// 工具收到多余的参数不该被拒（模型多给一个键不等于调用非法）。上游的注释把它写成
    /// "no implicit-root openness override"——即这个根**不**替作者决定开闭，于是断言层看到的
    /// 是一个没有 <c>additionalProperties</c> 的对象节点，而"没有声明"在
    /// <see cref="JsonSchemaValueValidation"/> 里就是开放。显式对象节点则必须自己声明开闭
    /// （少了就报 <c>additionalProperties must be explicitly true or false</c>）。
    /// </para>
    /// <para>
    /// <b><c>required</c> 只在非空时出现。</b> 上游写的是 <c>...(compiled.required === undefined ? {} : {required})</c>，
    /// 而 <c>required</c> 只在"至少一个属性标了 <c>required: true</c>"时才被赋值
    /// （尾任务里的 <c>length &gt; 0</c>）。所以一个全可选的参数表编译出来**没有** <c>required</c> 键，
    /// 不是 <c>required: []</c>——这两者在 JSON Schema 里等价，在判据里不等价。
    /// </para>
    /// </remarks>
    public static JsonSchemaNode CompileParameterSpec(object? spec)
    {
        var compiled = CompilePropertyMap(spec, "parameters");
        var schema = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["type"] = JsonSchemaTypes.Object,
            ["properties"] = compiled.Properties,
        };

        if (compiled.Required is not null)
        {
            schema["required"] = compiled.Required;
        }

        return JsonSchemaGuard.AssertSupportedJsonSchema(schema);
    }

    /// <summary>按参数 schema 校验模型给的实参。</summary>
    /// <param name="spec">声明出来的参数 schema（作者方言）。</param>
    /// <param name="args">候选实参，随便多畸形。</param>
    /// <returns>带路径的违规；空表示合法。</returns>
    /// <exception cref="JsonSchemaError">参数 schema 本身不合规（作者的错，不是模型的错）。</exception>
    /// <remarks>
    /// <para>
    /// <b>路径传的是空串，于是诊断里的根读成 <c>arguments</c>。</b> 上游
    /// <c>validateJsonSchemaValue(schema, args, '')</c> 的空串是一个**哨兵**而不是"没有路径"：
    /// <see cref="JsonSchemaValueValidation"/> 在**根这一层**把它换成立即读得懂的 <c>arguments</c>
    /// （<c>"arguments" must be an object</c>），而属性路径在空串上只给键名、不加前导点
    /// （<c>"file" must be a string</c>）。传 <c>"value"</c> 会让违规变成
    /// <c>missing required property "value.file"</c>——对拿到工具调用的调用方来说，
    /// <c>value</c> 是个莫名其妙的词。
    /// </para>
    /// <para>
    /// <b>schema 报错就抛，实参不合法只返回违规。</b> 前者是作者的错（他自己得改），
    /// 后者是模型的错（要拼成拒绝理由还给它），混成同一条返回会让两侧都失去可行动的信息。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> ValidateArgs(object? spec, object? args) =>
        JsonSchemaValueValidation.Validate(CompileParameterSpec(spec), args, path: string.Empty);

    // ── 三个判别集：C# 15 的联合（见类型注释与 §190 的判定标准） ────────────────
    //
    // 这三个都是**"一个值属于封闭的一组事例"**：没有共享成员、没有身份语义、不落盘、
    // 不跨 `object?` 协议边界，switch 只在本文件内分派。于是它们该是 `union`——
    // 漏一支变成 `CS8509`，而不是运行期静默跳过一件待办。
    //
    // 这与 §191 的值校验帧**恰好相反**（那里的帧是"一台状态机的一步"，两相位共享聚合状态，
    // 且异常扫描要求所有帧同形）。同一张判据的两面：
    // **"一个值属于封闭的一组事例" ⇒ 联合；"一台状态机的一步" ⇒ 可变记录。**

    /// <summary>一棵编译好的值节点装到哪儿。</summary>
    private union NodeDestination(
        RootNodeDestination,
        PropertyNodeDestination,
        ItemNodeDestination,
        OneOfNodeDestination);

    /// <summary>一张编译好的属性表装到哪儿。</summary>
    private union PropertyMapDestination(RootMapDestination, ObjectMapDestination);

    /// <summary>栈式编译里的一件待办。</summary>
    private union CompileTask(
        ValueCompileTask,
        PropertyMapCompileTask,
        PropertyCompileTask,
        PropertyMapTailCompileTask,
        LeaveCompileTask);

    /// <summary>装到根：一格**待填**的槽（上游 <c>CompileRoot</c>）。</summary>
    /// <remarks>
    /// <b>槽里装的是原始树，不是句柄。</b> 上游的 <c>CompileRoot&lt;JsonSchemaNode&gt;</c>
    /// 里 <c>JsonSchemaNode</c> 就是那棵树本身；本仓的 <see cref="JsonSchemaNode"/> 是断言之后的
    /// **具名句柄**，若把它塞进树里，树就不再是"一棵纯 JSON"了（而且它的 <c>Raw</c> 还会被
    /// 再包一层）。所以槽的类型是 <see cref="Dictionary{TKey,TValue}"/>，句柄只在
    /// <see cref="CompileValueSpec"/> 的出口包一次（<see cref="JsonSchemaGuard.AssertSupportedJsonSchema"/> 里）。
    /// </remarks>
    private sealed record RootNodeDestination(CompileHolder<Dictionary<string, object?>> Holder);

    private sealed record PropertyNodeDestination(Dictionary<string, object?> Target, string Key);

    private sealed record ItemNodeDestination(Dictionary<string, object?> Target);

    private sealed record OneOfNodeDestination(List<object?> Target, int Index);

    private sealed record RootMapDestination(CompileHolder<CompiledPropertyMap> Holder);

    private sealed record ObjectMapDestination(Dictionary<string, object?> Target);

    /// <summary>一格待填的槽；只在"根还没被解出来"的这段时间里存在。</summary>
    private sealed class CompileHolder<T>
        where T : class
    {
        /// <summary>装进去的值；编译器一定在返回前装。</summary>
        internal T? Value { get; set; }
    }

    /// <summary>一张编译好的属性表（上游 <c>CompiledPropertyMap</c>）。</summary>
    /// <remarks>
    /// <b>它是可变的，而且必须是。</b> 尾任务在**所有属性都跑完之后**才把 <c>required</c>
    /// 装进来——那是这条走法唯一能保证"属性的违规排在 required 的违规之前"的写法
    /// （断言层先走 <c>properties</c> 再走 <c>required</c>）。
    /// </remarks>
    private sealed class CompiledPropertyMap
    {
        /// <summary>属性名 → 已编译的节点。</summary>
        internal Dictionary<string, object?> Properties { get; } = new(StringComparer.Ordinal);

        /// <summary>标了 <c>required: true</c> 的属性名，按声明序；一个都没有时为 <see langword="null"/>。</summary>
        internal List<string>? Required { get; set; }
    }

    private sealed record ValueCompileTask(
        object? Input,
        string Path,
        bool AllowRequired,
        NodeDestination Destination);

    private sealed record PropertyMapCompileTask(object? Input, string Path, PropertyMapDestination Destination);

    private sealed record PropertyCompileTask(
        object? Property,
        string Path,
        string Key,
        Dictionary<string, object?> Properties,
        List<string> Required);

    private sealed record PropertyMapTailCompileTask(
        CompiledPropertyMap Compiled,
        List<string> Required,
        PropertyMapDestination Destination);

    /// <summary>"从当前路径上摘掉"这一层。</summary>
    private sealed record LeaveCompileTask(IReadOnlyDictionary<string, object?> Input);

    // ── 两个入口的内部形态 ────────────────────────────────────────────────────

    /// <summary>编译一张隐式属性表。</summary>
    private static CompiledPropertyMap CompilePropertyMap(object? input, string path)
    {
        var holder = new CompileHolder<CompiledPropertyMap>();
        RunSchemaCompiler(new PropertyMapCompileTask(input, path, new RootMapDestination(holder)));
        return holder.Value ?? throw AuthorError($"{path} did not compile");
    }

    /// <summary>编译一棵值节点（不加任何"消费方根限制"）。</summary>
    private static Dictionary<string, object?> CompileValueSchema(object? input, string path)
    {
        var holder = new CompileHolder<Dictionary<string, object?>>();
        RunSchemaCompiler(new ValueCompileTask(input, path, false, new RootNodeDestination(holder)));
        return holder.Value ?? throw AuthorError($"{path} did not compile");
    }

    // ── 走法：显式栈 ──────────────────────────────────────────────────────────

    /// <summary>跑完一张编译任务图，不用调用栈。</summary>
    /// <param name="initial">根任务。</param>
    /// <remarks>
    /// <para>
    /// <b>为什么是显式栈。</b> 上游 spec 里有一条 **5,000 层嵌套 <c>oneOf</c>** 的用例：
    /// 递归写法的失败形态在 .NET 是**不可捕获的进程终止**（栈溢出），症状是测试宿主整个消失
    /// （报出来是"没有汇总行"，不是"这条用例失败"）。所以这条纪律在本仓比在上游更硬。
    /// </para>
    /// <para>
    /// <b><c>seen</c> 是"**当前路径**上的容器"，不是"全局已见"。</b> 每次进一层就加一个、
    /// 出那一层（<see cref="LeaveCompileTask"/>）就摘掉，于是：环形引用报 <c>… is circular</c>，
    /// 而同一个子 schema 被两个兄弟属性复用是**合法**的（各编译一遍，两棵互不相干的树）。
    /// 把 <c>seen</c> 做成全局集合会让后一种情况被误报成环形——那是这一类实现最常见的错法，
    /// 判据 `SharesARepeatedSubSchemaWithoutReportingItAsCircular` 钉的就是它。
    /// 比较用的是引用相等（<c>ReferenceEqualityComparer</c>），因为上游的 <c>Set</c> 对对象
    /// 判的就是引用；用值相等会让两棵内容相同的树被认成同一个容器。
    /// </para>
    /// <para>
    /// <b>用 <c>switch</c> **表达式**而不是语句。</b> 只有表达式形式对联合有穷尽性检查：
    /// 上游将来多一种 <c>kind</c>，本仓漏一个分支会变成 <c>CS8509</c>。五个分支各自做完全部
    /// 工作并返回 <see langword="true"/>——那个布尔没有任何调用方读，它存在只是因为
    /// <c>switch</c> 表达式必须产出一个值。
    /// </para>
    /// </remarks>
    private static void RunSchemaCompiler(CompileTask initial)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var tasks = new Stack<CompileTask>();
        tasks.Push(initial);

        while (tasks.Count > 0)
        {
            _ = tasks.Pop() switch
            {
                LeaveCompileTask leave => Forget(leave, seen),
                PropertyMapTailCompileTask tail => FinishPropertyMap(tail),
                PropertyCompileTask property => VisitProperty(property, tasks),
                PropertyMapCompileTask map => VisitPropertyMap(map, tasks, seen),
                ValueCompileTask value => VisitValue(value, tasks, seen),

                // 联合的默认值是"没有内容"。走到这里说明有人往栈里压了一个 default——
                // 那是本文件的构造错误，不是数据问题，所以直接抛而不是记一条违规。
                null => throw new InvalidOperationException("compile task has no content"),
            };
        }
    }

    /// <summary>把这一层从"当前路径"上摘掉：兄弟之间复用同一个子 schema 是合法的。</summary>
    private static bool Forget(LeaveCompileTask leave, HashSet<object> seen)
    {
        seen.Remove(leave.Input);
        return true;
    }

    /// <summary>属性表的尾巴：所有属性都跑完之后才装 <c>required</c>。</summary>
    /// <remarks>
    /// <b>顺序是判据，不只是时序。</b> 尾任务排在所有属性任务**之后**（压栈顺序决定的），
    /// 于是：① 某个属性编译失败时，整趟在装 <c>required</c> 之前就抛了，不会留下一张
    /// "有 required、没有那个属性"的半成品；② 断言层走出来的违规里，属性的问题排在
    /// required 的问题之前。<c>required</c> 只在非空时装（见
    /// <see cref="CompileParameterSpec"/> 的第二段备注）。
    /// </remarks>
    private static bool FinishPropertyMap(PropertyMapTailCompileTask task)
    {
        if (task.Required.Count > 0)
        {
            task.Compiled.Required = task.Required;
            SetRequiredOnObjectDestination(task.Destination, task.Required);
        }

        return true;
    }

    /// <summary>一个属性：先判它自己，再把它当值节点排进队列。</summary>
    /// <remarks>
    /// <b><c>required</c> 是**属性级**的，且只能取 <c>true</c>。</b> 上游的规矩是
    /// "true-or-absent"：写成 <c>required: false</c> 不是"可选"，而是**错**——因为
    /// "可选"的表达方式本来就是不写。允许 <c>false</c> 会让两套写法并存，而其中一套
    /// （<c>false</c>）会在某次重构里被读成"必填"。
    /// <para>
    /// <c>required</c> 这个名字随后会进 <see cref="ValueCompileTask.AllowRequired"/> 的词表，
    /// 于是它不会被 <see cref="AssertAuthorKeys"/> 拒掉，也**不会**被复制进输出树
    /// （见 <see cref="VisitValue"/> 的标量分支：只有注解与 <c>type</c>/<c>enum</c>/<c>const</c>
    /// 会落地）。它是纯作者面的东西。
    /// </para>
    /// </remarks>
    private static bool VisitProperty(PropertyCompileTask task, Stack<CompileTask> tasks)
    {
        if (!JsonSchemaGuard.IsJsonSchemaRecord(task.Property))
        {
            throw AuthorError($"{task.Path} must be a value schema object");
        }

        var property = (IReadOnlyDictionary<string, object?>)task.Property!;
        if (property.TryGetValue("required", out var declared))
        {
            if (declared is not true)
            {
                throw AuthorError($"{task.Path}.required must be true when present");
            }

            // 收集序 = 声明序（属性任务是**倒着**压栈的，出栈即声明序），于是输出里的
            // required 数组跟着作者写的顺序走，不是字典序。
            task.Required.Add(task.Key);
        }

        tasks.Push(new ValueCompileTask(
            task.Property,
            task.Path,
            AllowRequired: true,
            new PropertyNodeDestination(task.Properties, task.Key)));

        return true;
    }

    /// <summary>一张隐式属性表：装好空表，把每个属性排进队列，再排尾巴。</summary>
    private static bool VisitPropertyMap(
        PropertyMapCompileTask task,
        Stack<CompileTask> tasks,
        HashSet<object> seen)
    {
        if (!JsonSchemaGuard.IsJsonSchemaRecord(task.Input))
        {
            throw AuthorError($"{task.Path} must be an object of value schemas");
        }

        var input = (IReadOnlyDictionary<string, object?>)task.Input!;
        if (!seen.Add(input))
        {
            throw AuthorError($"{task.Path} is circular");
        }

        var compiled = new CompiledPropertyMap();
        var required = new List<string>();
        AssignCompiledPropertyMap(task.Destination, compiled);

        // 出栈序 = 声明序：先 push leave，再 push 尾巴，最后**倒着** push 属性。
        tasks.Push(new LeaveCompileTask(input));
        tasks.Push(new PropertyMapTailCompileTask(compiled, required, task.Destination));

        var keys = new List<string>(input.Keys);
        for (var index = keys.Count - 1; index >= 0; index--)
        {
            var key = keys[index];
            tasks.Push(new PropertyCompileTask(
                input[key],
                $"{task.Path}.{key}",
                key,
                compiled.Properties,
                required));
        }

        return true;
    }

    /// <summary>一个值节点：认出它的形态，把子节点排进队列。</summary>
    /// <remarks>
    /// <para>
    /// <b>节点是**先装后填**的。</b> 空字典先落到目的地，子节点随后往这个字典里写——
    /// 于是"父"和"子"共享同一批容器，不需要在收尾时再拼装。这是上游那张任务栈能成立的关键：
    /// 它让父任务的其余工作能在子任务**之前**做完，而不必等子任务的结果。
    /// </para>
    /// <para>
    /// <b>词表按形态收窄。</b> 四个注解键是所有形态共享的；<c>type</c> 除 <c>oneOf</c> 之外
    /// 都允许；<c>enum</c>/<c>const</c> 只在标量上；<c>properties</c>/<c>additionalProperties</c>
    /// 只在对象上；<c>items</c> 只在数组上；<c>required</c> 只在**参数属性**上。
    /// 这样"键写对了地方"这件事只有一处判据，而错地方的键会被指名报出来
    /// （<c>schema.items.required is not supported by the value schema DSL</c>）。
    /// </para>
    /// </remarks>
    private static bool VisitValue(
        ValueCompileTask task,
        Stack<CompileTask> tasks,
        HashSet<object> seen)
    {
        var path = task.Path;
        if (!JsonSchemaGuard.IsJsonSchemaRecord(task.Input))
        {
            throw AuthorError($"{path} must be a value schema object");
        }

        var input = (IReadOnlyDictionary<string, object?>)task.Input!;
        if (!seen.Add(input))
        {
            throw AuthorError($"{path} is circular");
        }

        string[] authorKeys = task.AllowRequired ? [.. AnnotationKeys, "required"] : AnnotationKeys;
        var node = new Dictionary<string, object?>(StringComparer.Ordinal);
        AssignCompiledNode(task.Destination, node);
        tasks.Push(new LeaveCompileTask(input));

        if (input.ContainsKey("oneOf"))
        {
            AssertAuthorKeys(input, path, [.. authorKeys, "oneOf", "type"]);

            // `type` 在词表里是允许的，但"同时声明两者"是另一条规则：允许词表是为了让
            // 这条专门的文案报出来，而不是报"`type` 不认识"。
            if (input.ContainsKey("type"))
            {
                throw AuthorError($"{path} cannot declare both type and oneOf");
            }

            if (!JsonSchemaGuard.TryReadArray(input["oneOf"], out var declared))
            {
                throw AuthorError($"{path}.oneOf must be an array of at least two value schemas");
            }

            // 文案说"至少两支"，但这里只判"是不是数组"：**下限由断言层守**
            // （`schema.oneOf must be an array of at least two schemas`）。两句话的措辞
            // 故意不同，读文案就能分辨是作者面拒的还是子集面拒的。
            //
            // ⚠️ 先按分支数铺满 `null`：C# 的 `List` **按下标赋值不会增长**（JS 的数组会），
            // 上游那句 `target[index] = node` 在空数组上是合法的，在这里是
            // `ArgumentOutOfRangeException`。这一格是本片唯一一处"照抄上游写法会炸"的地方。
            var branches = new List<object?>(new object?[declared.Count]);
            node["oneOf"] = branches;
            CopyAnnotations(input, node);
            for (var index = declared.Count - 1; index >= 0; index--)
            {
                tasks.Push(new ValueCompileTask(
                    declared[index],
                    $"{path}.oneOf[{index}]",
                    AllowRequired: false,
                    new OneOfNodeDestination(branches, index)));
            }

            return true;
        }

        // 在场才读：`{ type: null }` 与 `{}` 是同一件事（都落到 default），而
        // `{ type: 42 }` 也是 default——三者都被同一句文案拒掉。
        input.TryGetValue("type", out var rawType);
        switch (rawType)
        {
            case "json":
                // 作者面的 `json` 节点编译成**只带注解的空 schema**（空 schema 就是"任意
                // 无损 JSON"）。`type` 不落地——原始子集里没有 `json` 这个类型。
                AssertAuthorKeys(input, path, [.. authorKeys, "type"]);
                CopyAnnotations(input, node);
                break;

            case "object":
                AssertAuthorKeys(input, path, [.. authorKeys, "type", "properties", "additionalProperties"]);
                if (!input.TryGetValue("additionalProperties", out var additionalProperties)
                    || additionalProperties is not bool)
                {
                    throw AuthorError($"{path}.additionalProperties must be explicitly true or false");
                }

                node["type"] = JsonSchemaTypes.Object;
                CopyAnnotations(input, node);
                node["additionalProperties"] = additionalProperties;
                if (input.ContainsKey("properties"))
                {
                    tasks.Push(new PropertyMapCompileTask(
                        input["properties"],
                        $"{path}.properties",
                        new ObjectMapDestination(node)));
                }

                break;

            case "array":
                AssertAuthorKeys(input, path, [.. authorKeys, "type", "items"]);
                node["type"] = JsonSchemaTypes.Array;
                CopyAnnotations(input, node);
                if (input.ContainsKey("items"))
                {
                    tasks.Push(new ValueCompileTask(
                        input["items"],
                        $"{path}.items",
                        AllowRequired: false,
                        new ItemNodeDestination(node)));
                }

                break;

            case string scalarType when JsonSchemaTypes.Scalars.Contains(scalarType):
                AssertAuthorKeys(input, path, [.. authorKeys, "type", "enum", "const"]);
                node["type"] = scalarType;
                CopyAnnotations(input, node);
                if (input.ContainsKey("enum"))
                {
                    if (!JsonSchemaGuard.TryReadArray(input["enum"], out var entries))
                    {
                        throw AuthorError($"{path}.enum must be a non-empty array of scalar values");
                    }

                    // 复制一份进输出树：作者手里那个数组从此与编译结果无关
                    // （上游的 `Array.from` 就是这一句）。
                    node["enum"] = new List<object?>(entries);
                }

                if (input.ContainsKey("const"))
                {
                    node["const"] = input["const"];
                }

                break;

            default:
                throw AuthorError(
                    $"{path}.type must be string/number/integer/boolean/null/array/object/json, or use oneOf");
        }

        return true;
    }

    // ── 装填与拷贝 ────────────────────────────────────────────────────────────

    /// <summary>把编译好的节点装到它的目的地。</summary>
    /// <remarks>
    /// <b>属性这一支要的是"写数据"，不是"赋值"。</b> 上游用
    /// <c>Object.defineProperty</c> 而不是 <c>target[key] = node</c>，为的是绕开
    /// <c>__proto__</c> 的 setter 语义（那会让属性名叫 <c>__proto__</c> 的 schema 节点
    /// **悄悄改掉原型**而不是存成一条数据）。C# 的 <see cref="Dictionary{TKey,TValue}"/>
    /// 天然没有原型链，索引器就是写数据——于是这条威胁在本仓**自动不存在**。仍然留一条判据
    /// （<c>KeepsAPropertyLiterallyNamedProtoAsSchemaData</c>）钉住它：将来若有人把输出换成
    /// 带原型语义或"特殊键"处理的容器，那条判据会立刻红。
    /// </remarks>
    private static void AssignCompiledNode(NodeDestination destination, Dictionary<string, object?> node)
    {
        _ = destination switch
        {
            RootNodeDestination root => Install(root, node),
            PropertyNodeDestination property => Install(property, node),
            ItemNodeDestination item => Install(item, node),
            OneOfNodeDestination branch => Install(branch, node),
            null => throw new InvalidOperationException("node destination has no content"),
        };
    }

    private static bool Install(RootNodeDestination destination, Dictionary<string, object?> node)
    {
        destination.Holder.Value = node;
        return true;
    }

    private static bool Install(PropertyNodeDestination destination, Dictionary<string, object?> node)
    {
        destination.Target[destination.Key] = node;
        return true;
    }

    private static bool Install(ItemNodeDestination destination, Dictionary<string, object?> node)
    {
        destination.Target["items"] = node;
        return true;
    }

    private static bool Install(OneOfNodeDestination destination, Dictionary<string, object?> node)
    {
        destination.Target[destination.Index] = node;
        return true;
    }

    /// <summary>把编译好的属性表装到根槽或所在的对象节点。</summary>
    private static void AssignCompiledPropertyMap(PropertyMapDestination destination, CompiledPropertyMap compiled)
    {
        _ = destination switch
        {
            RootMapDestination root => Install(root, compiled),
            ObjectMapDestination target => Install(target, compiled),
            null => throw new InvalidOperationException("property map destination has no content"),
        };
    }

    private static bool Install(RootMapDestination destination, CompiledPropertyMap compiled)
    {
        destination.Holder.Value = compiled;
        return true;
    }

    private static bool Install(ObjectMapDestination destination, CompiledPropertyMap compiled)
    {
        destination.Target["properties"] = compiled.Properties;
        return true;
    }

    /// <summary>尾任务装 <c>required</c>：只有"所在的对象节点"需要，根槽由入口自己装。</summary>
    private static void SetRequiredOnObjectDestination(PropertyMapDestination destination, List<string> required)
    {
        _ = destination switch
        {
            ObjectMapDestination target => Install(target, required),

            // 根槽这一支什么也不做：顶层参数根的 `required` 由 `CompileParameterSpec`
            // 加在它自己新建的那个字典上（那里才知道根的 `type`/`properties` 怎么排）。
            RootMapDestination _ => true,
            null => throw new InvalidOperationException("property map destination has no content"),
        };
    }

    private static bool Install(ObjectMapDestination destination, List<string> required)
    {
        destination.Target["required"] = required;
        return true;
    }

    /// <summary>把四个注解键**按在场**拷进节点（值原样搬，类型对不对由断言层判）。</summary>
    /// <remarks>
    /// <b>判的是在场，不是"有没有值"。</b> 上游逐句写 <c>Object.hasOwn(source, 'description')</c>；
    /// 本仓用 <c>TryGetValue</c> 表达同一件事。差别在 <c>default: null</c> 上：
    /// 它**在场**、值是合法的 JSON <c>null</c>，于是必须被拷进来（用"读出来非 null 才拷"
    /// 会把它静默丢掉——判据 `CopiesDefaultNullAsAnAnnotation` 钉这一格）。
    /// 注解值是不是无损 JSON 不在这里判（<see cref="JsonSchemaGuard"/> 那一层判）。
    /// </remarks>
    private static void CopyAnnotations(IReadOnlyDictionary<string, object?> source, Dictionary<string, object?> target)
    {
        foreach (var key in AnnotationKeys)
        {
            if (source.TryGetValue(key, out var value))
            {
                target[key] = value;
            }
        }
    }

    /// <summary>拒掉词表之外的键。</summary>
    /// <remarks>
    /// <b>键的枚举序就是报错序。</b> 上游 <c>Object.keys</c> 是插入序；<see cref="Dictionary{TKey,TValue}"/>
    /// 在只增不删时也是插入序。一个节点上挂三个错键会报三条，第一条是最显眼的那个——
    /// 于是"作者按什么顺序写"决定了先看到哪一条，这与上游一致。
    /// </remarks>
    private static void AssertAuthorKeys(
        IReadOnlyDictionary<string, object?> source,
        string path,
        IReadOnlyList<string> allowed)
    {
        foreach (var key in source.Keys)
        {
            if (!allowed.Contains(key, StringComparer.Ordinal))
            {
                throw AuthorError($"{path}.{key} is not supported by the value schema DSL");
            }
        }
    }

    /// <summary>作者方言的一处违规，走与子集拒绝**同一个**错误类型（上游也是这么做的）。</summary>
    /// <remarks>
    /// <b>复用 <see cref="JsonSchemaError"/> 而不是另立一种。</b> 上游的 <c>authorError</c> 就是
    /// <c>throw new JsonSchemaError([message])</c>；两侧的区别只在文案（作者面说"DSL 不支持这个键"，
    /// 子集面说"这个关键字放错了位置"），而路由看的是 <c>Code</c>（同一个 <c>UNSUPPORTED_SCHEMA</c>）
    /// ——因为对调用方来说，"作者的 schema 不合规"是同一类事，都要上报给写 schema 的人。
    /// </remarks>
    private static JsonSchemaError AuthorError(string message) => new([message]);
}

/// <summary>工具参数层的稳定失败码。</summary>
public static class ToolArgsErrorCodes
{
    /// <summary>模型给的实参不满足工具的参数 schema。</summary>
    public const string InvalidArgs = "INVALID_ARGS";
}

/// <summary>模型给一个带类型工具的参数不合法。</summary>
/// <remarks>
/// <para>
/// <b>它把**全部**违规一次带出来，而不是只报第一条。</b> 上游的 <c>violations</c> 是
/// <see cref="AuthorSchema.ValidateArgs"/> 的原样产出（按 schema 走法排序），消息只是它们的拼接。
/// 一次拿全的理由与 <see cref="JsonSchemaError"/> 相同：模型改一处、来回试十遍，
/// 比一次拿到十条贵得多。
/// </para>
/// <para>
/// <b>消息格式是 <c>invalid arguments: </c> 加 <c>"; "</c> 拼接。</b> 分隔符不是 <c>", "</c>：
/// 违规条目自己带引号（<c>missing required property "arguments.file"</c>），用逗号会让
/// "一条里有两个名字"与"两条"看起来一样。判据钉整句与 <see cref="Code"/>。
/// </para>
/// <para>
/// <b>本片只落类型，不落抛出点。</b> 上游抛它的是 <c>defineTool</c> 生成的 <c>execute</c>
/// 包装，而那要 <c>ToolDefinition</c>／<c>ContentBlock</c>／<c>ToolCallView</c>——与 `index.ts`
/// 一起整块等。类先在这里，是因为它是 <c>schema.ts</c> 的导出面的一部分，而且判据（拼接格式、
/// 失败码）完全自立。
/// </para>
/// </remarks>
public sealed class ToolArgsError : HarnessError
{
    /// <summary>构造一次实参拒绝。</summary>
    /// <param name="violations">按 schema 走法顺序排列的违规条目，至少一条。</param>
    public ToolArgsError(IReadOnlyList<string> violations)
        : base(BuildMessage(violations), ToolArgsErrorCodes.InvalidArgs)
    {
        Violations = [.. violations];
    }

    /// <summary>按 schema 走法顺序排列的违规条目。</summary>
    public IReadOnlyList<string> Violations { get; }

    private static string BuildMessage(IReadOnlyList<string> violations)
    {
        ArgumentNullException.ThrowIfNull(violations);
        return $"invalid arguments: {string.Join("; ", violations)}";
    }
}
