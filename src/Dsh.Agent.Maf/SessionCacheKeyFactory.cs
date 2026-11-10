namespace Dsh.Agent.Maf;

/// <summary>
/// §359 —— <c>C026</c>：`SessionCacheKey` 的生产侧工厂，
/// 把「MAF 包版本」与「schema 版本」两项从测试手填变成可机检的常量。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **为什么需要它**：`SessionCacheKey.Create(prefixHash, mafVersion, schemaVersion)`
/// 要三项，而 `src/` 里此前**零处**生产调用 —— 三个测试类全用固定字符串
/// `"p1"`／`"1.28.0"`／`"v4"` 手填。§357 补上了 `PrefixHash` 的计算函数，
/// 本片补上后两项与本仓的拼装入口。
/// </para>
/// <para>
/// ⚠️ **架构护栏逼出来的常量（§359 实测）**：首版想用
/// `typeof(AIAgent).Assembly.GetName().Version.ToString(3)` 读程序集版本，
/// `ReflectionConfinementTests.OnlyTheAllowedSourceAssembliesUseReflection`
/// 直接判红 `Dsh.Agent.Maf: System.Reflection.Assembly, AssemblyName` ——
/// 反射只许出现在允许列表里，而 MAF 外壳不在其中。
/// 按 §198 改钉等价后果：生产侧用常量 `1.28.0`，
/// **版本漂移由测试里的独立 oracle**（测试工程内读 `typeof(AIAgent).Assembly`）
/// 逐字钉住，升级 MAF 时判据会红、逼人同步常量。
/// CPM 的 `PackageVersion` 单点声明不受影响（这里不是包引用声明）。
/// </para>
/// <para>
/// ⚠️ **只补一项输入，不假装接线完成**：`PrefixHash` 仍由宿主算好传入
/// （外壳刻意不引用 `Dsh.Session`），`IChatClient`／日志行文本也不在本工厂职责内。
/// 按 §356「接线前先数输入」，`Boot.cs` 的自动接线仍属输入缺口。
/// </para>
/// </remarks>
public static class SessionCacheKeyFactory
{
    /// <summary>派生会话状态的 schema 版本；与序列化里写出的 <c>schemaVersion</c> 同源。</summary>
    public const string SchemaVersion = "v4";

    /// <summary>MAF 包版本；测试用程序集版本作独立 oracle，升级时判据会红。</summary>
    public const string MafVersion = "1.28.0";

    /// <summary>用宿主算好的日志前缀哈希拼出当前 key。</summary>
    /// <param name="prefixHash">日志前缀哈希（§357 `SessionPrefixHash.Compute` 的产物）。</param>
    public static SessionCacheKey Create(string prefixHash)
    {
        ArgumentException.ThrowIfNullOrEmpty(prefixHash);

        return SessionCacheKey.Create(prefixHash, MafVersion, SchemaVersion);
    }
}
