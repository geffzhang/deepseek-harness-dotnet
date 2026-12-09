namespace Dsh.Infra;

using System.Globalization;

/// <summary>附件展示用的紧凑体积文本。</summary>
public static class FileSizeText
{
    private const double Unit = 1024d;

    /// <summary>按 B/KB/MB/GB 分档；不足十的单位保留一位小数，其余四舍五入到整数。</summary>
    public static string Of(double bytes)
    {
        if (bytes < Unit) return $"{bytes.ToString(CultureInfo.InvariantCulture)}B";
        var kb = bytes / Unit;
        if (kb < Unit) return Render(kb, "KB");
        var mb = kb / Unit;
        if (mb < Unit) return Render(mb, "MB");
        return Render(mb / Unit, "GB");
    }

    private static string Render(double value, string suffix)
    {
        if (value < 10)
            return $"{Math.Round(value, 1, MidpointRounding.AwayFromZero).ToString("0.0", CultureInfo.InvariantCulture)}{suffix}";
        return $"{Math.Round(value, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture)}{suffix}";
    }
}
