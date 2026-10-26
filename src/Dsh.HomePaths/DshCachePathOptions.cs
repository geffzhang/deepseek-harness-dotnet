namespace Dsh.HomePaths;

/// <summary><c>cache</c> 目录所在的根。</summary>
/// <param name="DshHome">显式的 dsh 根；<see langword="null"/> 表示按环境变量与默认值解析。</param>
/// <remarks>
/// 上游把这个参数写成联合类型 `string | { dshHome?: string }`，本仓拆成两个重载之后，
/// 它就只剩一个具名成员——<b>具名而不是位置</b>，因为"给的是根还是第一段路径"是这个 API 唯一容易搞错的地方。
/// </remarks>
public sealed record DshCachePathOptions(string? DshHome = null);
