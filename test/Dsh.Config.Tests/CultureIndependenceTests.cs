namespace Dsh.Config.Tests;

/// <summary>
/// §352 —— <c>C015</c>：数值分支不退化成文化敏感字符串的三条判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **探针先行（按实测，不硬造）**：首版想临时切 <c>de-DE</c> 再判逐字不变，
/// 三条全红于 <c>CultureNotFoundException: Only the invariant culture is supported</c>
/// —— 本仓 <c>Directory.Build.props</c> 的 <c>InvariantGlobalization=true</c>
/// 让 <c>de-DE</c> 在这个进程里**结构性不可造**。
/// 于是「de-DE 下输出不变」是恒真判据，按 §198 换成**有牙齿的等价后果**：
/// 只要数值分支退化成 <c>number.ToString(CultureInfo.CurrentCulture)</c>，
/// <c>JsonConfig.Dump</c> 就会把 JSON 数字写成带引号的字符串。
/// </para>
/// <para>
/// ⚠️ **判重**：`Dsh.Config.Tests` 此前没有 `de-DE`／`CurrentCulture` 判据；
/// 规划的 `tests/Dsh.Infra.Tests/CultureIndependenceTests.cs` 不存在且未采用 ——
/// 被测对象 `JsonConfig.Dump` 在 `Dsh.Config`，落这里不用新增跨工程引用
/// （与 §328／§341 的落点纪律一致）。
/// </para>
/// <para>
/// ⚠️ **为什么不引 Roslyn 包**：`Directory.Packages.props` 的「显式不引入」清单
/// 写明外部分析生态一个都不引，且 CPM 开了传递固定；
/// 「构建期分析器规则禁裸数值 ToString」改钉运行期等价后果。
/// 语法级扫描（哪些调用点该被禁）与 de-DE CI 车道仍是余账。
/// </para>
/// <para>
/// ⚠️ **三条按数值类型拆开**：int／double／long 各一条，
/// 每条用「同一串字符作为 string 输入」作正对照 —— 字符串会被 JSON 引号包住，
/// 证明「不带引号」不是随随便便都过的死断言。
/// </para>
/// </remarks>
public sealed class CultureIndependenceTests
{
    [Fact]
    public void AnIntegerStaysAJsonNumberNotACultureString()
    {
        // 本条**只钉** int 分支：纯数字字面，不是带引号的字符串。
        Assert.Equal("1234567", JsonConfig.Dump(1234567));

        // 正对照：同样那串字符作为 string 会被 JSON 引号包住。
        Assert.Equal("\"1234567\"", JsonConfig.Dump("1234567"));
    }

    [Fact]
    public void ADoubleStaysAJsonNumberNotACultureString()
    {
        // 本条**只钉** double 分支：仍然是 JSON 数字 1.5。
        Assert.Equal("1.5", JsonConfig.Dump(1.5));

        Assert.Equal("\"1.5\"", JsonConfig.Dump("1.5"));
    }

    [Fact]
    public void ALongStaysAJsonNumberNotACultureString()
    {
        // 本条**只钉** long 分支：逐字保真，不丢精度也不变成字符串。
        Assert.Equal("9007199254740993", JsonConfig.Dump(9007199254740993L));

        Assert.Equal("\"9007199254740993\"", JsonConfig.Dump("9007199254740993"));
    }
}
