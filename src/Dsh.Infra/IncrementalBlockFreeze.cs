namespace Dsh.Infra;

/// <summary>上游 mdast 块在本层的窄化视图：类型与相对解析切片的起止偏移。</summary>
public sealed record SourceBlock(string Type, int? StartOffset, int? EndOffset);

/// <summary>一个块及其跨流稳定的渲染键（全文绝对起始偏移）。</summary>
public sealed record PositionedBlock(SourceBlock Node, long Key);

/// <summary>一次增量冻结的结果。</summary>
public sealed record IncrementalBlockFrame(
    IReadOnlyList<PositionedBlock> Frozen,
    IReadOnlyList<PositionedBlock> Tail,
    int Generation);

/// <summary>
/// 追加式 Markdown 流的块级冻结；未闭合围栏的内容前沿属于另一片，不在本类内。
/// 语法解析由调用方提供，边界与渲染方共用同一个 parse。
/// </summary>
public sealed class IncrementalBlockFreeze
{
    /// <summary>保留不冻结的尾部块数：最后一块会变，倒数第二块是安全余量。</summary>
    public const int UnstableTailBlocks = 2;

    private readonly List<PositionedBlock> _frozen = [];
    private string _previousText = string.Empty;
    private int _tailStart;
    private int _generation;
    private IncrementalBlockFrame? _cached;

    /// <summary>当前未冻结尾部在全文中的起点。</summary>
    public int TailStart => _tailStart;

    /// <summary>当前代际；非追加输入会使其自增。</summary>
    public int Generation => _generation;

    /// <summary>折叠当前累积文本；同一输入返回同一个结果对象。</summary>
    public IncrementalBlockFrame Update(string text, Func<string, IReadOnlyList<SourceBlock>> parse)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(parse);
        if (_cached is not null && string.Equals(text, _previousText, StringComparison.Ordinal)) return _cached;

        if (!text.StartsWith(_previousText, StringComparison.Ordinal))
        {
            _previousText = string.Empty;
            _tailStart = 0;
            _frozen.Clear();
            _generation += 1;
        }

        _previousText = text;
        var baseOffset = _tailStart;
        var blocks = parse(text[baseOffset..]);
        var firstUnstable = Math.Max(0, blocks.Count - UnstableTailBlocks);
        if (firstUnstable > 0)
        {
            var cutEnd = blocks[firstUnstable - 1].EndOffset;
            if (cutEnd is null)
            {
                // 语法不带位置就无从下刀，整批留在尾部，不猜边界。
                firstUnstable = 0;
            }
            else
            {
                for (var index = 0; index < firstUnstable; index += 1)
                {
                    _frozen.Add(new PositionedBlock(blocks[index], BlockKey(blocks[index], baseOffset, _frozen.Count)));
                }
                _tailStart = baseOffset + cutEnd.Value;
            }
        }

        var tail = new List<PositionedBlock>(blocks.Count - firstUnstable);
        for (var index = firstUnstable; index < blocks.Count; index += 1)
        {
            tail.Add(new PositionedBlock(blocks[index], BlockKey(blocks[index], baseOffset, index - firstUnstable)));
        }
        _cached = new IncrementalBlockFrame([.. _frozen], tail, _generation);
        return _cached;
    }

    private static long BlockKey(SourceBlock node, int baseOffset, int index)
    {
        var offset = node.StartOffset;
        return offset is null ? -(index + 1) : baseOffset + offset.Value;
    }
}
