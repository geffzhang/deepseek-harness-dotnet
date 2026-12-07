namespace Dsh.Infra;

using System.Diagnostics;

/// <summary>一个 unified diff hunk。</summary>
public sealed record WorkspaceDiffHunk(
    int OldStart,
    int OldLines,
    int NewStart,
    int NewLines,
    IReadOnlyList<string> Lines);

/// <summary>两段文本的比较结果。</summary>
public sealed record WorkspaceTextComparison(
    IReadOnlyList<WorkspaceDiffHunk> Hunks,
    bool Coarse,
    int Added,
    int Deleted);

/// <summary>workspace-changes 的逐行比较与超时粗化。</summary>
public static class WorkspaceTextComparisonRules
{
    private const int ContextLines = 3;

    /// <summary>比较两版文本；超时退化成整文件替换。</summary>
    public static WorkspaceTextComparison Compare(string? before, string? after, long timeoutMs)
    {
        var oldLines = Lines(Terminated(before));
        var newLines = Lines(Terminated(after));
        if (oldLines.SequenceEqual(newLines, StringComparer.Ordinal))
            return new WorkspaceTextComparison([], false, 0, 0);

        if (!TryDiff(oldLines, newLines, timeoutMs, out var operations))
            return Coarse(oldLines, newLines);

        return Fine(operations!);
    }

    private static string Terminated(string? text)
    {
        text ??= "";
        return text.Length == 0 || text.EndsWith('\n', StringComparison.Ordinal) ? text : text + "\n";
    }

    private static string[] Lines(string text) =>
        text.Length == 0 ? [] : text[..^1].Split('\n');

    private static bool TryDiff(
        string[] oldLines,
        string[] newLines,
        long timeoutMs,
        out List<(char Kind, string Text)>? operations)
    {
        operations = null;
        var rows = oldLines.Length + 1;
        var columns = newLines.Length + 1;
        var lcs = new int[rows, columns];
        var clock = Stopwatch.StartNew();

        for (var i = oldLines.Length - 1; i >= 0; i -= 1)
        {
            for (var j = newLines.Length - 1; j >= 0; j -= 1)
            {
                lcs[i, j] = oldLines[i] == newLines[j]
                    ? lcs[i + 1, j + 1] + 1
                    : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
            if ((i & 255) == 0 && clock.ElapsedMilliseconds > timeoutMs) return false;
        }

        var result = new List<(char, string)>();
        var a = 0;
        var b = 0;
        while (a < oldLines.Length && b < newLines.Length)
        {
            if (oldLines[a] == newLines[b])
            {
                result.Add((' ', oldLines[a]));
                a += 1;
                b += 1;
            }
            else if (lcs[a + 1, b] >= lcs[a, b + 1])
            {
                result.Add(('-', oldLines[a]));
                a += 1;
            }
            else
            {
                result.Add(('+', newLines[b]));
                b += 1;
            }
        }
        while (a < oldLines.Length) result.Add(('-', oldLines[a++]));
        while (b < newLines.Length) result.Add(('+', newLines[b++]));

        operations = result;
        return true;
    }

    private static WorkspaceTextComparison Fine(List<(char Kind, string Text)> operations)
    {
        var changes = operations
            .Select((op, index) => (op, index))
            .Where(entry => entry.op.Kind != ' ')
            .Select(entry => entry.index)
            .ToArray();
        if (changes.Length == 0) return new WorkspaceTextComparison([], false, 0, 0);

        var hunks = new List<WorkspaceDiffHunk>();
        var start = Math.Max(0, changes[0] - ContextLines);
        var last = changes[0];
        for (var index = 1; index < changes.Length; index += 1)
        {
            var change = changes[index];
            if (change - last > ContextLines * 2 + 1)
            {
                hunks.Add(BuildHunk(operations, start, Math.Min(operations.Count - 1, last + ContextLines)));
                start = Math.Max(0, change - ContextLines);
            }
            last = change;
        }
        hunks.Add(BuildHunk(operations, start, Math.Min(operations.Count - 1, last + ContextLines)));
        return new WorkspaceTextComparison(hunks, false, Count(hunks, '+'), Count(hunks, '-'));
    }

    private static WorkspaceDiffHunk BuildHunk(
        List<(char Kind, string Text)> operations,
        int start,
        int end)
    {
        var oldStart = 1 + operations.Take(start).Count(op => op.Kind != '+');
        var newStart = 1 + operations.Take(start).Count(op => op.Kind != '-');
        var window = operations.Skip(start).Take(end - start + 1).ToArray();
        return new WorkspaceDiffHunk(
            oldStart,
            window.Count(op => op.Kind != '+'),
            newStart,
            window.Count(op => op.Kind != '-'),
            window.Select(op => $"{op.Kind}{op.Text}").ToArray());
    }

    private static WorkspaceTextComparison Coarse(string[] oldLines, string[] newLines)
    {
        var hunk = new WorkspaceDiffHunk(
            1,
            oldLines.Length,
            1,
            newLines.Length,
            [.. oldLines.Select(line => $"-{line}"), .. newLines.Select(line => $"+{line}")]);
        return new WorkspaceTextComparison([hunk], true, newLines.Length, oldLines.Length);
    }

    private static int Count(IReadOnlyList<WorkspaceDiffHunk> hunks, char kind) =>
        hunks.Sum(hunk => hunk.Lines.Count(line => line.StartsWith(kind, StringComparison.Ordinal)));
}
