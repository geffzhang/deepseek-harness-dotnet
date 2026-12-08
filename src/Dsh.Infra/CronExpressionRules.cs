namespace Dsh.Infra;

using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>strict 五字段 cron 的解析与规范文本。</summary>
public static partial class CronExpressionRules
{
    private static readonly CronSpec[] Fields =
    [
        new("minute", 0, 59, 59),
        new("hour", 0, 23, 23),
        new("day-of-month", 1, 31, 31),
        new("month", 1, 12, 12),
        new("day-of-week", 0, 7, 6),
    ];

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^\*/(\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex StarStep();

    [GeneratedRegex(@"^(\d+)(?:-(\d+))?(?:/(\d+))?$", RegexOptions.CultureInvariant)]
    private static partial Regex RangeOrStep();

    /// <summary>把候选表达式规范化；格式或取值非法时抛 InvalidDataException。</summary>
    public static string Canonicalize(string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        if (expression.Length == 0 || expression.Trim() != expression)
            throw new InvalidDataException("cron.expression must be a non-empty trimmed string.");

        var fields = Whitespace().Split(expression);
        if (fields.Length != 5)
            throw new InvalidDataException(
                "cron.expression must contain exactly five whitespace-separated fields: "
                + "minute hour day-of-month month day-of-week.");

        var canonical = new string[5];
        for (var i = 0; i < 5; i++) canonical[i] = ParseField(fields[i], Fields[i]).Canonical;
        return string.Join(' ', canonical);
    }

    private static ParsedField ParseField(string raw, CronSpec spec)
    {
        var values = FieldValues(raw, spec);
        var star = raw.StartsWith('*', StringComparison.Ordinal);
        return new ParsedField(values, star ? EncodeStar(values, spec) : Encode(values), star);
    }

    private static int[] FieldValues(string raw, CronSpec spec)
    {
        var matched = new HashSet<int>();
        foreach (var element in raw.Split(','))
        {
            if (element.Length == 0)
                throw new InvalidDataException($"cron.expression {spec.Name} field must not contain an empty list element.");
            if (element == "*")
            {
                for (var value = spec.Min; value <= spec.Max; value++) matched.Add(value);
                continue;
            }
            if (element.StartsWith('*', StringComparison.Ordinal))
            {
                var match = StarStep().Match(element);
                if (!match.Success) throw InvalidElement(spec, element);
                var starStep = FieldStep(match.Groups[1].Value, spec);
                for (var value = spec.Min; value <= spec.Max; value += starStep) matched.Add(Fold(value, spec));
                continue;
            }

            var parsed = RangeOrStep().Match(element);
            if (!parsed.Success) throw InvalidElement(spec, element);
            var start = FieldValue(parsed.Groups[1].Value, spec);
            var endText = parsed.Groups[2].Value;
            var stepText = parsed.Groups[3].Value;
            if (endText.Length == 0)
            {
                if (stepText.Length != 0) throw InvalidElement(spec, element);
                matched.Add(start);
                continue;
            }
            var last = FieldValue(endText, spec);
            if (start > last)
                throw new InvalidDataException($"cron.expression {spec.Name} field range {start}-{last} is inverted.");
            var step = stepText.Length == 0 ? 1 : FieldStep(stepText, spec);
            for (var value = start; value <= last; value += step) matched.Add(Fold(value, spec));
        }
        return matched.Select(value => Fold(value, spec)).Distinct().Order().ToArray();
    }

    private static int Fold(int value, CronSpec spec) =>
        spec.CanonicalMax != spec.Max && value == spec.Max ? spec.Min : value;

    private static int FieldValue(string text, CronSpec spec)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            || value < spec.Min || value > spec.Max)
            throw new InvalidDataException($"cron.expression {spec.Name} field value {text} is outside {spec.Min}-{spec.Max}.");
        return value;
    }

    private static int FieldStep(string text, CronSpec spec)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var step) || step < 1)
            throw new InvalidDataException($"cron.expression {spec.Name} field step must be a positive integer.");
        return step;
    }

    private static InvalidDataException InvalidElement(CronSpec spec, string element) =>
        new($"cron.expression {spec.Name} field element \"{element}\" must be *, a value, a-b, */n, a-b/n, "
            + "or a comma-separated list of those.");

    private static string Encode(int[] values)
    {
        var first = values[0];
        if (values.Length == 1) return first.ToString(CultureInfo.InvariantCulture);
        var last = values[^1];
        var step = values[1] - first;
        var uniform = values.Skip(2).Select((value, index) => value - values[index + 1] == step).All(ok => ok);
        if (uniform)
            return step == 1
                ? $"{first}-{last}"
                : $"{first}-{last}/{step}";

        var parts = new List<string>();
        var runStart = first;
        for (var i = 1; i < values.Length; i++)
        {
            if (values[i] == values[i - 1] + 1) continue;
            parts.Add(runStart == values[i - 1]
                ? Num(runStart)
                : $"{runStart}-{values[i - 1]}");
            runStart = values[i];
        }
        parts.Add(runStart == last ? Num(last) : $"{runStart}-{last}");
        return string.Join(',', parts);
    }

    private static string EncodeStar(int[] values, CronSpec spec)
    {
        if (values.Length == spec.CanonicalMax - spec.Min + 1) return "*";
        var present = values.ToHashSet();
        var bestStep = 0;
        var bestWalk = Array.Empty<int>();
        for (var step = 1; step <= spec.Max - spec.Min + 1; step++)
        {
            var walk = StarWalk(spec, step);
            if (walk.Length > bestWalk.Length && walk.All(present.Contains))
            {
                bestStep = step;
                bestWalk = walk;
            }
        }
        var walked = bestWalk.ToHashSet();
        var remaining = values.Where(value => !walked.Contains(value)).ToArray();
        var walkText = $"*/{bestStep}";
        return remaining.Length == 0 ? walkText : $"{walkText},{Encode(remaining)}";
    }

    private static int[] StarWalk(CronSpec spec, int step)
    {
        var walked = new HashSet<int>();
        for (var value = spec.Min; value <= spec.Max; value += step) walked.Add(Fold(value, spec));
        return walked.Order().ToArray();
    }

    private static string Num(int value) => value.ToString(CultureInfo.InvariantCulture);

    private sealed record CronSpec(string Name, int Min, int Max, int CanonicalMax);

    private sealed record ParsedField(int[] Values, string Canonical, bool Star);
}
