namespace Dsh.Infra;

using System.Text;

/// <summary>字节编码与 UUID v4 生成的可注入纯规则。</summary>
public static class CryptoRules
{
    private const int Chunk = 0x8000;

    /// <summary>分块编码为规范 base64，避免一次把整块字节塞进函数参数。</summary>
    public static string BytesToBase64(ReadOnlySpan<byte> data)
    {
        var binary = new StringBuilder(data.Length + (data.Length >> 2) + 4);
        for (var offset = 0; offset < data.Length; offset += Chunk)
        {
            var length = Math.Min(Chunk, data.Length - offset);
            binary.Append(Encoding.Latin1.GetString(data.Slice(offset, length)));
        }
        return Convert.ToBase64String(Encoding.Latin1.GetBytes(binary.ToString()));
    }

    /// <summary>用注入的 16 字节随机源生成 RFC 9562 v4 UUID 字符串。</summary>
    public static string RandomUuid(Func<byte[]> randomBytes)
    {
        ArgumentNullException.ThrowIfNull(randomBytes);
        var bytes = randomBytes();
        if (bytes.Length != 16) throw new ArgumentException("a UUID requires exactly 16 random bytes");

        var hex = new StringBuilder(32);
        for (var index = 0; index < bytes.Length; index += 1)
        {
            var pinned = index switch
            {
                6 => (byte)((bytes[index] & 0x0f) | 0x40),
                8 => (byte)((bytes[index] & 0x3f) | 0x80),
                _ => bytes[index],
            };
            hex.Append(pinned.ToString("x2"));
        }
        var text = hex.ToString();
        return $"{text[..8]}-{text[8..12]}-{text[12..16]}-{text[16..20]}-{text[20..]}";
    }
}
