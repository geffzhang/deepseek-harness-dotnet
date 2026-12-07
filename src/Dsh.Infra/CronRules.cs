namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>一个 cron 字段的取值集合、规范拼写与 Vixie star 标记。</summary>
public sealed record CronField(int[] Values, string Canonical, bool Star);

/// <summary>解析后的五字段 cron 规则。</summary>
public sealed record ParsedCron(
    string Expression,
    int[] Minutes,
    int[] Hours,
    int[] DaysOfMonth,
    int[] Months,
    int[] DaysOfWeek,
    bool DayOfMonthStar,
    bool DayOfWeekStar);

/// <summary>严格五字段 cron 表达式的解析与规范化。</summary>
public static class CronRules
{
    private static readonly Regex StarStep = new(@"^\*/(?<step>\d+)$", RegexOptions.CultureInvariant);
    private static readonly Regex Element = new(@"^(?<start>\d+)(?:-(?<end>\d+))?(?:/(?<step>\d+))?$", RegexOptions.CultureInvariant);

    private static readonly (string Name, int Min, int Max, int CanonicalMax)[] Specs =
    [
        ("minute", 0, 59, 59),
        ("hour", 0, 23, 23),
        ("day-of-month", 1, 31, 31),
        ("month", 1, 12, 12),
        ("day-of-week", 0, 7, 6),
    ];

    /// <summary>解析并规范化一个严格五字段表达式。</summary>
    public static ParsedCron Parse(string expression)
    {
        if (string.IsNullOrEmpty(expression) || expression.Trim() != expression)
        {
            throw new ArgumentException("cron.expression must be a non-empty trimmed string.");
        }
        var fields = Regex.Split(expression, @"\s+");
        if (fields.Length != 5)
        {
            throw new ArgumentException(
                "cron.expression must contain exactly five whitespace-separated fields: "
                + "minute hour day-of-month month day-of-week.");
        }

        var parsed = new CronField[5];
        for (var index = 0; index < 5; index += 1)
        {
            var spec = Specs[index];
            parsed[index] = ParseField(fields[index], spec.Name, spec.Min, spec.Max, spec.CanonicalMax);
        }

        return new ParsedCron(
            string.Join(' ', parsed.Select(field => field.Canonical)),
            parsed[0].Values, parsed[1].Values, parsed[2].Values, parsed[3].Values, parsed[4].Values,
            parsed[2].Star, parsed[4].Star);
    }

    private static CronField ParseField(string raw, string name, int min, int max, int canonicalMax)
    {
        var matched = new HashSet<int>();
        foreach (var element in raw.Split(','))
        {
            if (element.Length == 0)
            {
                throw new ArgumentException($"cron.expression {name} field must not contain an empty list element.");
            }
            if (element == "*")
            {
                for (var value = min; value <= max; value += 1) matched.Add(value);
                continue;
            }
            if (element.StartsWith('*'))
            {
                var match = StarStep.Match(element);
                if (!match.Success) throw InvalidField(name, element);
                var starStep = ReadStep(match.Groups["step"].Value, name);
                for (var value = min; value <= max; value += starStep) matched.Add(value);
                continue;
            }
            var parsed = Element.Match(element);
            if (!parsed.Success) throw InvalidField(name, element);
            var start = ReadValue(parsed.Groups["start"].Value, name, min, max);
            var endText = parsed.Groups["end"].Value;
            var stepText = parsed.Groups["step"].Value;
            if (endText.Length == 0)
            {
                if (stepText.Length != 0) throw InvalidField(name, element);
                matched.Add(start);
                continue;
            }
            var last = ReadValue(endText, name, min, max);
            if (start > last)
            {
                throw new ArgumentException($"cron.expression {name} field range {start}-{last} is inverted.");
            }
            var step = stepText.Length == 0 ? 1 : ReadStep(stepText, name);
            for (var value = start; value <= last; value += step) matched.Add(value);
        }

        var values = matched
            .Select(value => canonicalMax != max && value == max ? min : value)
            .Distinct()
            .Order()
            .ToArray();
        var star = raw.StartsWith('*');
        return new CronField(values, star ? EncodeStar(values, min, max, canonicalMax) : Encode(values), star);
    }

    private static ArgumentException InvalidField(string name, string element) => new(
        $"cron.expression {name} field element \"{element}\" must be *, a value, a-b, */n, a-b/n, "
        + "or a comma-separated list of those.");

    private static int ReadValue(string text, string name, int min, int max)
    {
        if (!int.TryParse(text, out var value) || value < min || value > max)
        {
            throw new ArgumentException($"cron.expression {name} field value {text} is outside {min}-{max}.");
        }
        return value;
    }

    private static int ReadStep(string text, string name)
    {
        if (!int.TryParse(text, out var step) || step < 1)
        {
            throw new ArgumentException($"cron.expression {name} field step must be a positive integer.");
        }
        return step;
    }

    private static string Encode(int[] values)
    {
        if (values.Length == 1) return values[0].ToString();
        var last = values[^1];
        var step = values[1] - values[0];
        var uniform = true;
        for (var index = 2; index < values.Length; index += 1)
        {
            if (values[index] - values[index - 1] != step)
            {
                uniform = false;
                break;
            }
        }
        if (uniform) return step == 1 ? $"{values[0]}-{last}" : $"{values[0]}-{last}/{step}";

        var parts = new List<string>();
        var runStart = values[0];
        for (var index = 1; index < values.Length; index += 1)
        {
            if (values[index] == values[index - 1] + 1) continue;
            parts.Add(runStart == values[index - 1] ? $"{runStart}" : $"{runStart}-{values[index - 1]}");
            runStart = values[index];
        }
        parts.Add(runStart == last ? $"{runStart}" : $"{runStart}-{last}");
        return string.Join(',', parts);
    }

    private static string EncodeStar(int[] values, int min, int max, int canonicalMax)
    {
        if (values.Length == canonicalMax - min + 1) return "*";
        var present = new HashSet<int>(values);
        var bestStep = 1;
        int[] bestWalk = [min];
        for (var step = 1; step <= max - min + 1; step += 1)
        {
            var walk = StarWalk(min, max, canonicalMax, step);
            if (walk.Length > bestWalk.Length && walk.All(present.Contains))
            {
                bestStep = step;
                bestWalk = walk;
            }
        }
        var walked = new HashSet<int>(bestWalk);
        var remaining = values.Where(value => !walked.Contains(value)).ToArray();
        var walkText = $"*/{bestStep}";
        return remaining.Length == 0 ? walkText : $"{walkText},{Encode(remaining)}";
    }

    private static int[] StarWalk(int min, int max, int canonicalMax, int step)
    {
        var walked = new HashSet<int>();
        for (var value = min; value <= max; value += step)
        {
            walked.Add(canonicalMax != max && value == max ? min : value);
        }
        return walked.Order().ToArray();
    }
}
