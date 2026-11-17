namespace Dsh.Infra;

using System.Text;

/// <summary>
/// 可留存的内容块：文本可切、图片必须整块保留（上游
/// <c>RetainableBlock</c> = <c>Extract&lt;ContentBlock, { type: 'text' | 'image' }&gt;</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 封闭联合用记录层次表达</b>（§198）：上游是判别联合，本仓用抽象基类 ＋ 两个
/// sealed 派生记录。不用 <c>object?</c> 是因为判据要大段比对块的相等性，
/// 而 <c>record</c> 的自动值相等正是「两个同形块相等」的语义。
/// </remarks>
public abstract record RetainableBlock
{
    private RetainableBlock()
    {
    }

    /// <summary>一段文本。</summary>
    /// <param name="Content">文本内容。</param>
    public sealed record TextBlock(string Content) : RetainableBlock;

    /// <summary>一张不可分割的图片。</summary>
    /// <param name="Attachment">图片的持久引用。</param>
    public sealed record ImageBlock(RetainableImage Attachment) : RetainableBlock;
}

/// <summary>
/// 保留下来的两端，以及从原序列里被排除的确切数量（上游 <c>RetainedContent</c>）。
/// </summary>
/// <param name="Head">保留的开头块（按原序）。</param>
/// <param name="Tail">保留的结尾块（按原序）。</param>
/// <param name="OmittedBytes">被省略的文本 **UTF-8 字节**数。</param>
/// <param name="OmittedImages">被省略的**整图**数量。</param>
public sealed record RetainedContent(
    IReadOnlyList<RetainableBlock> Head,
    IReadOnlyList<RetainableBlock> Tail,
    long OmittedBytes,
    int OmittedImages);

/// <summary>
/// 文本与不可分割图片的有序头尾留存（上游
/// <c>packages/spill/spill-policy/src/retention.ts</c>，104 行 3 个纯函数；判据
/// <c>tests/retention.spec.ts</c> 8 条 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> §459 落同包 <c>notice.ts</c>；本片落 <c>retention.ts</c>
/// （§459 已量过：判据全部直呼 <c>retainContent</c>、price 是传入回调 ⇒ 完全可控）。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>RetainContent</c>／<c>RetainableBlock</c>／
/// <c>RetainedContent</c>／<c>FitText</c>／<c>TextSlice</c> 零引用。
/// 图片引用复用 <see cref="Dsh.Ai.ImageAttachmentRef"/>（该记录已在场，含
/// <c>AttachmentId</c>／<c>MediaType</c>／宽高／字节数）——**不为一片新建一个图片类型**。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// </para>
/// <list type="number">
/// <item>
/// 上游 <c>Buffer.byteLength(text, 'utf8')</c> → <see cref="Encoding.UTF8"/>
/// 的 <c>GetByteCount</c>。两者都是「UTF-8 字节数」的唯一定义。
/// </item>
/// <item>
/// 上游 <c>text.slice(i, j)</c>／<c>text.indexOf</c> 按 **UTF-16 码元**索引；
/// 本仓 <see cref="string"/> 的索引器同样是 UTF-16 码元 ⇒ 逐字对应，无需换算。
/// <b>但</b> <c>charCodeAt</c> 越界返回 <see cref="double.NaN"/>、C# 取 <c>text[i]</c>
/// 越界会抛 ⇒ <see cref="TextSlice"/> 里必须显式处理边界（见该方法注释）。
/// </item>
/// <item>
/// 上游 <c>price</c> 是同步回调；本仓用 <see cref="Func{T,TResult}"/>（同义）。
/// </item>
/// </list>
/// </remarks>
public static class ContentRetention
{
    /// <summary>
    /// 当文本预算切在代理对中间时，保住一个完整的 UTF-16 码点（上游 <c>textSlice</c>）。
    /// </summary>
    /// <param name="text">要切的文本。</param>
    /// <param name="length">从对应一端保留的 UTF-16 码元数。</param>
    /// <param name="tail">是保留结尾（<see langword="true"/>）还是开头。</param>
    /// <returns>切好的那一段。</returns>
    /// <remarks>
    /// <para>
    /// <b>只在切点两侧恰好是「高代理 ＋ 低代理」时调整一格。</b> 高代理（<c>D800–DBFF</c>）
    /// 紧跟低代理（<c>DC00–DFFF</c>）才构成一个码点；保留开头时**少吃一格**、
    /// 保留结尾时**多吃一格**，于是那个码点要么整块留下、要么整块被省略。
    /// </para>
    /// <para>
    /// <b>⚠️ 越界读必须显式处理。</b> 上游 <c>charCodeAt(超出范围)</c> 返回 <c>NaN</c>，
    /// 而 <c>NaN &gt;= 0xd800</c> 是 <see langword="false"/> ⇒ 自然落进「不调整」分支。
    /// C# 的 <c>text[i]</c> 越界会抛，所以这里用「下标在范围内才有值」的表达。
    /// </para>
    /// </remarks>
    public static string TextSlice(string text, int length, bool tail)
    {
        ArgumentNullException.ThrowIfNull(text);

        var cut = tail ? text.Length - length : length;
        var previous = CodeAt(text, cut - 1);
        var current = CodeAt(text, cut);

        if (previous is >= 0xd800 and <= 0xdbff && current is >= 0xdc00 and <= 0xdfff)
        {
            cut += tail ? 1 : -1;
        }

        return tail ? text[cut..] : text[..cut];
    }

    /// <summary>
    /// 在单调的 token 估价下，求**能放下的最大连续文本端**（上游 <c>fitText</c>）。
    /// </summary>
    /// <param name="text">要裁剪的文本。</param>
    /// <param name="budget">可用预算。</param>
    /// <param name="tail">是结尾端还是开头端。</param>
    /// <param name="price">一块内容的路由成本（含框架开销）。</param>
    /// <returns>放得下的最长那段。</returns>
    /// <remarks>
    /// <b>二分上界取 <c>Ceiling((low+high)/2)</c></b>（上游 <c>Math.ceil</c>）：
    /// 用 <c>floor</c> 会在 <c>high - low == 1</c> 时停在 <c>low</c> 不动、陷入死循环。
    /// 判定里 <c>candidate.length === 0</c> 直接算「放得下」，是为了让
    /// **价格对长度单调**这条前提成立时二分能推进。
    /// </remarks>
    public static string FitText(
        string text,
        int budget,
        bool tail,
        Func<RetainableBlock, int> price)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(price);

        var low = 0;
        var high = text.Length;
        while (low < high)
        {
            var middle = (int)Math.Ceiling((low + high) / 2.0);
            var candidate = TextSlice(text, middle, tail);
            if (candidate.Length == 0 || price(new RetainableBlock.TextBlock(candidate)) <= budget)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return TextSlice(text, low, tail);
    }

    /// <summary>
    /// 在不移动、不部分保留图片的前提下留存连续的两端（上游 <c>retainContent</c>）。
    /// </summary>
    /// <param name="content">有序的文本与图片块，其总价超过预算。</param>
    /// <param name="budget">预留通知后剩下的非负整数 token 预算。</param>
    /// <param name="price">一块被保留内容的路由成本（含框架开销）。</param>
    /// <returns>保留的两端，以及被省略的 UTF-8 文本字节数与整图数。</returns>
    /// <remarks>
    /// <para>
    /// <b>每端各得一半预算</b>：开头向上取整、结尾向下取整（上游 <c>Math.ceil</c>／
    /// <c>Math.floor</c>）。放不下的图片**整块省略**，它占的空间**不回收**
    /// ——「用不上就空着」是本函数的语义，不是缺陷。
    /// </para>
    /// <para>
    /// <b>⚠️ 中间那块共用的文本要按已吃掉的字符数续切</b>：结尾循环里，当
    /// <c>last == first</c> 且那块是文本时，它已经被开头循环吃掉过
    /// <c>headCharacters</c> 个字符 ⇒ 结尾端的可用文本是
    /// <c>original.text.slice(headCharacters)</c>。少了这一步，
    /// **同一段文本会在 head 与 tail 里各出现一次**（判据
    /// <c>never duplicates overlapping head and tail content</c> 正钉它）。
    /// </para>
    /// <para>
    /// <b>两端各维护自己的 <c>remaining</c></b>：开头从 <c>Ceiling(budget/2)</c> 往下扣、
    /// 结尾从 <c>Floor(budget/2)</c> 往下扣。共用一个计数器会让第二端几乎没有预算。
    /// </para>
    /// </remarks>
    public static RetainedContent RetainContent(
        IReadOnlyList<RetainableBlock> content,
        int budget,
        Func<RetainableBlock, int> price)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(price);

        var head = new List<RetainableBlock>();
        var tail = new List<RetainableBlock>();
        var first = 0;
        var last = content.Count - 1;
        var headCharacters = 0;
        var remaining = (int)Math.Ceiling(budget / 2.0);

        while (first <= last)
        {
            var block = content[first];
            var cost = price(block);
            if (cost <= remaining)
            {
                head.Add(block);
                remaining -= cost;
                first += 1;
                continue;
            }

            if (block is RetainableBlock.TextBlock textBlock)
            {
                var text = FitText(textBlock.Content, remaining, tail: false, price);
                headCharacters = text.Length;
                if (text.Length > 0)
                {
                    head.Add(new RetainableBlock.TextBlock(text));
                }
            }

            break;
        }

        remaining = (int)Math.Floor(budget / 2.0);
        while (last >= first)
        {
            var original = content[last];
            var block = last == first && original is RetainableBlock.TextBlock sharedText
                ? new RetainableBlock.TextBlock(sharedText.Content[headCharacters..])
                : original;

            var cost = price(block);
            if (cost <= remaining)
            {
                tail.Add(block);
                remaining -= cost;
                last -= 1;
                continue;
            }

            if (block is RetainableBlock.TextBlock tailText)
            {
                var text = FitText(tailText.Content, remaining, tail: true, price);
                if (text.Length > 0)
                {
                    tail.Add(new RetainableBlock.TextBlock(text));
                }
            }

            break;
        }

        tail.Reverse();

        return new RetainedContent(
            head,
            tail,
            BytesOf(content) - BytesOf(head) - BytesOf(tail),
            ImagesOf(content) - ImagesOf(head) - ImagesOf(tail));
    }

    /// <summary>读一个 UTF-16 码元；下标越界时返回 <c>-1</c>（对应上游 <c>charCodeAt</c> 的 <c>NaN</c>）。</summary>
    /// <param name="text">源文本。</param>
    /// <param name="index">下标。</param>
    /// <returns>码元值，或越界的 <c>-1</c>。</returns>
    private static int CodeAt(string text, int index) =>
        index >= 0 && index < text.Length ? text[index] : -1;

    /// <summary>一组块里文本的 UTF-8 字节总数（上游 <c>Buffer.byteLength</c> 之和）。</summary>
    /// <param name="blocks">块序列。</param>
    /// <returns>字节总数。</returns>
    private static long BytesOf(IReadOnlyList<RetainableBlock> blocks)
    {
        long total = 0;
        foreach (var block in blocks)
        {
            if (block is RetainableBlock.TextBlock text)
            {
                total += Encoding.UTF8.GetByteCount(text.Content);
            }
        }

        return total;
    }

    /// <summary>一组块里的图片数量（上游 <c>filter</c> 的长度）。</summary>
    /// <param name="blocks">块序列。</param>
    /// <returns>图片数量。</returns>
    private static int ImagesOf(IReadOnlyList<RetainableBlock> blocks)
    {
        var count = 0;
        foreach (var block in blocks)
        {
            if (block is RetainableBlock.ImageBlock)
            {
                count += 1;
            }
        }

        return count;
    }
}

/// <summary>
/// 一份图片的最小标识：**只需要「两个引用是否相等」**（上游判据只比较块的形状）。
/// </summary>
/// <param name="AttachmentId">内容寻址的持久标识。</param>
/// <param name="MediaType">媒体类型。</param>
/// <param name="Bytes">精确字节数。</param>
/// <param name="Width">宽（像素）。</param>
/// <param name="Height">高（像素）。</param>
/// <remarks>
/// <b>⚠️ 为什么不用 <c>Dsh.Ai.ImageAttachmentRef</c>。</b> `Dsh.Infra` 是最底层工程
/// （零 <c>ProjectReference</c>），而 `Dsh.Ai` **引用它**——方向不允许。
/// 判据只需要「构造两块同形图片并比相等」，所以本片自带一个最小记录即可；
/// **不往 Infra 里塞 AI 层的图片模型**。
/// </remarks>
public sealed record RetainableImage(string AttachmentId, string MediaType, long Bytes, int Width, int Height);
