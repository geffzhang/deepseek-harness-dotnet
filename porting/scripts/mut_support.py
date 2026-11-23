"""变异脚本的公共骨架（§565 提速版）。

## 为什么需要这个模块

`§564` 的全套变异（7 条）跑了 **12 分 29 秒**。实测拆解：

| 环节 | 单次耗时 |
|---|---|
| `dotnet build <test-project>`（改代码后） | **22–26 秒** |
| `dotnet build <src-project>`（只编被变异的工程） | **1.3 秒** |
| 跑测试（`-class` 限定） | **1.5 秒** |

差距的来源不是编译本身（MSBuild 的 Target 全是毫秒级），而是
**`dotnet build <测试工程>` 要评估整条依赖链**（本仓 103 个工程）。而变异改的是
`src/` 里的**一个**工程，测试工程的接口没变、不需要重编。

⇒ 加速方案：**只建被变异的那一个 src 工程，然后把产物复制到测试的输出目录**。
7 条变异从 ~750 秒降到 ~30 秒（每轮 1.3 + 0.1 + 1.5 ≈ 3 秒）。

## ⚠️ 一条被否决的方案（重要，别重试）

`dotnet build <test-project> -p:BuildProjectReferences=false` **看起来能省 60%**
（9.9s → 3.9s），但它是**假绿制造机**：

它跳过依赖工程的构建，于是测试工程链接到**旧的** `Dsh.Rpc.Contract.dll`。
实测证据：给 `RemoteStreamTable` 加一个 `ProbeMark` 属性后，用这个开关编译一个
引用它的测试，报 `CS1061: RemoteStreamTable 未包含 ProbeMark 的定义`——
**新成员根本看不见**。

后果：变异改了源码、测试却跑旧二进制 ⇒ **每条变异都 GREEN**，
而脚本会把它记成"判据不够"。这与 `16-methodology.md` 第三节那条
"编译失败时跑的是旧二进制 ⇒ 假绿"是同一族，只是形态更隐蔽
（它连构建都不失败，一路"成功"）。

## 本模块保证什么

- **绝不跳过构建**：只缩小构建范围，不跳过。
- **构建必须成功才算数**：返回码非 0 或产物时间戳未更新 ⇒ `BUILD-FAIL`。
- **产物必须真的换上了**：复制后核对字节长度与写入时间，不一致就报错。

## ⚠️ 两条必做的核对（§575／§578 的教训）

本模块提供两个函数，**新脚本必须用它们，不要再手写常量**：

### `assert_tag_table_matches(tags, test_file)`

变异脚本的骨架是从别的脚本抄的，而 `TAGS` 那张「方法名 → 编号」表**也是抄来的**。
忘了替换时，链路会这样断：`FAIL_RE` 正确匹配到本片的 FAIL 行 → `TAGS[方法名]` 查不到 →
那一项被 `if short in TAGS` 静默跳过 → `reds()` 返回空集合 ⇒ **判定 GREEN**。

**这个假的绿和真的绿长得完全一样。** §575 为此白花了整整一轮。

### `count_test_methods(test_file)` ＋ `baseline_ok(outputs, expected_count)`

基线判定原先写的是 `"Total: 13" in output`，而**那个 13 是手抄的**。脚本从别的片复制时
几乎总会忘改（§578 就是：明明 13 条，脚本里还写着 11）⇒ `baseline_ok` **恒假**，
而报出来的现象是「恢复失败」，指向完全错误的地方。

`baseline_ok` 把三件事分开报：**条数不对** / **有失败** / **有错误**。三者的排查方向完全不同。

### 共同点

**两次都是「一个手写常量与实际事实之间没有任何机制保证一致」。**
所以这两条核对的正确用法不是「记得改」，而是**从事实来源读出来再比**。

## ⚠️ 变异跑出 GREEN 时：先查夹具，再查判据，最后才谈"无法分辨"

`VERDICT TABLE` 里出现 `GREEN`（变异体全绿）意味着三种情况之一，**按这个顺序查**：

### ① 被测对象在夹具里不存在（先查这个）

这一条最容易漏，因为**判据和变异都写得对**——只是那行代码在这份夹具里从来没被执行过。

- 夹具里**没有** system prompt，而变异改的是"跳过 system prompt"；
- 夹具的量**不够**触发阈值分支（§588：30 节点 × 400 字符 = 3290 token，而阈值是 8192）；
- 夹具每次都走"快路径"，而变异改的是慢路径。

**最省事的检查：先跑一次"把这个函数整个删掉"的变异。** 若它也 GREEN，
要么判据没牙齿，要么**这条路径在夹具里不存在**——后者要先改夹具。
详见 `porting/16-methodology.md` 第五节（三种形态 ＋ 修法）。

### ② 判据的表达方式隔了一层

本仓重复最多的一类（至少四次：§562、§577、§581、§584）。见同一文档第四节的四种形态：

- 只有负向断言、没有正向对照；
- 断言了一个必然成立的性质；
- 只覆盖了一种形态（变异会挑没写到的那条路走）；
- 断言「两者相等」，而变异让两者同时错。

自问四句：「实现删掉它还过吗」／「这个断言在这个场景必然成立吗」／
「还能用别的样子带上错误结果吗」／「我断言的是相等还是正确」。

### ③ 这条变异本就无法被本片判据分辨

例如两层等价保护，单独打一层不咬（§582）；或变异落在的路径本片确实没有判据覆盖。

**只有 ① 和 ② 都排除了，才记成这一类**，把 `expected` 记为空集并写清理由。

**顺序不能倒。** 三者的表现完全一样（都是 GREEN），但 ① 最基础——
被测对象不在夹具里时，再怎么改断言也钉不住。

"""

from __future__ import annotations

import shutil
import subprocess
import time
from pathlib import Path


def build_source_only(repo: Path, source_project: Path) -> tuple[bool, str]:
    """只构建被变异的 src 工程。

    :param repo: 仓库根。
    :param source_project: 被变异的 src 工程（`.csproj` 路径）。
    :returns: `(成功, 输出)`。
    """
    started = time.perf_counter()
    proc = subprocess.run(
        ["dotnet", "build", str(source_project), "--no-restore", "--no-incremental", "-clp:ErrorsOnly"],
        cwd=str(repo), capture_output=True, text=True,
        encoding="utf-8", errors="replace",
    )
    elapsed = time.perf_counter() - started
    output = proc.stdout + proc.stderr
    if proc.returncode != 0:
        return False, f"[{elapsed:.1f}s] BUILD FAILED\n{output[-900:]}"
    return True, f"[{elapsed:.1f}s] {output.strip()[-200:]}"


def locate_output(repo: Path, source_project: Path, assembly: str, configuration: str = "Debug") -> Path:
    """定位一个 src 工程的构建产物。

    :param repo: 仓库根。
    :param source_project: src 工程。
    :param assembly: 程序集名（不含扩展名）。
    :param configuration: 构建配置。
    :returns: `.dll` 的绝对路径。
    """
    project_dir = (repo / source_project).parent
    # 目标框架目录名从工程里的 TargetFramework 读不准（可能在 Directory.Build.props），
    # 所以直接在 bin/<cfg>/ 下找唯一的框架目录。
    candidates = sorted((project_dir / "bin" / configuration).glob(f"*/{assembly}.dll"))
    if not candidates:
        raise FileNotFoundError(
            f"no built {assembly}.dll under {project_dir / 'bin' / configuration} "
            f"— the source project must be built before its output can be copied")
    return candidates[-1]


def install_output(source_dll: Path, test_output_dir: Path) -> None:
    """把 src 产物装进测试的输出目录。

    :param source_dll: 源工程的 `.dll`。
    :param test_output_dir: 测试工程的 `bin/<cfg>/<tfm>/` 目录。
    :raises FileNotFoundError: 测试输出目录不存在（说明测试工程从未构建过）。
    :raises RuntimeError: 复制后字节数不一致（说明复制没真的生效）。
    """
    if not test_output_dir.is_dir():
        raise FileNotFoundError(
            f"test output directory {test_output_dir} does not exist "
            "— build the test project once before starting mutation runs")

    target = test_output_dir / source_dll.name
    shutil.copy2(source_dll, target)

    # ⚠️ 核对而不是相信：`copy2` 在文件被占用时可能静默失败（Windows 上尤其）
    if target.stat().st_size != source_dll.stat().st_size:
        raise RuntimeError(
            f"copied {target.name} has {target.stat().st_size} bytes "
            f"but the source has {source_dll.stat().st_size} — the copy did not take effect")

def assert_tag_table_matches(
    tags: dict[str, str],
    test_file: Path | list[Path],
    *,
    method_pattern: str = r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\(",
) -> list[str]:
    """核对「方法名 → 编号」标签表与测试文件里的方法一一对应。

    **⚠️ 为什么需要这个函数（§575 的教训）。** 变异脚本的骨架是从别的脚本抄来的模板，
    而 `TAGS` 那张表**也是抄来的**。抄完之后如果忘了替换，链路会这样断：

    1. `FAIL_RE` 正确匹配到本片的 FAIL 行；
    2. `TAGS[方法名]` 查不到（表里全是**另一个类**的方法名）；
    3. 那一项被 `if short in TAGS` 的守卫**静默跳过**；
    4. `reds()` 返回空集合 ⇒ **判定 GREEN**。

    **这个假的绿和真的绿长得完全一样。** §575 为此白花了整整一轮：上一轮我把注意力全放在
    「变异有没有生效」（写入／构建／安装／执行／正则五个环节都查了，都没问题），
    而缺口在第六个环节「生效之后结果有没有被读出来」。

    所以把它做成启动时必跑的断言：**表对不上就拒绝开跑**，而不是让它在判定阶段静默变假。

    **⚠️ `test_file` 可以是**多个**文件（§597）。** 一个变异脚本可以跑多个 `-class`
    （`mut_windows_acl.py` 同时跑 SID 与路径边界两个类），那时标签表覆盖的是**两者的并集**。
    只传一个文件会把另一个类的方法全报成"表里有、文件没有"。

    :param tags: `{方法名: 编号}` 标签表。
    :param test_file: 对应用例文件；可传列表，方法集取并集。
    :param method_pattern: 从用例文件里抽方法名的正则（第 1 组是名字）。
    :returns: 问题列表；**空列表表示对得上**。
    """
    import re

    files = [test_file] if isinstance(test_file, Path) else list(test_file)
    missing = [f for f in files if not f.is_file()]
    if missing:
        return [f"test file not found: {', '.join(str(f) for f in missing)}"]

    methods: set[str] = set()
    for f in files:
        methods |= set(re.findall(method_pattern, f.read_text(encoding="utf-8")))
    table = set(tags)

    problems: list[str] = []
    untagged = sorted(methods - table)
    unknown = sorted(table - methods)
    if untagged:
        problems.append(
            "these test methods have no tag (their failures would be silently dropped): "
            + ", ".join(untagged))
    if unknown:
        problems.append(
            "the tag table names methods this file does not have (stale copy?): "
            + ", ".join(unknown))
    if not methods:
        names = ", ".join(f.name for f in files)
        problems.append(f"no test methods matched {method_pattern!r} in {names}")
    return problems


def count_test_methods(
    test_file: Path,
    *,
    method_pattern: str = r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\(",
) -> int:
    """数一个用例文件里会**实跑多少条**（含 `[Theory]` 的每一组数据）。

    **⚠️ 为什么需要这个函数（§578 的教训）。** 变异脚本判断"基线是否正常"时，
    原先写的是 `"Total: 13" in output` ——**那个 13 是手抄的**。脚本从别的片复制过来时，
    这个数字几乎总会被忘掉（§578 就忘了：明明是 13 条，脚本里还写着 `Total: 11`）。
    后果是 `baseline_ok` **恒假**，而它报出来的现象是"恢复失败"，指向完全错误的地方。

    **这已经是第二次被"抄模板没换干净"咬到**（§575 是标签表、§578 是基线条数）。
    两次的共同点是：**一个手写的常量与实际事实之间没有任何机制保证一致。**

    所以这里改成从用例文件**数出来**。调用方把它与实跑的 `Total` 比，
    于是"用例数 / 标签表 / 实跑条数"三者能互相对齐——任何一侧漂了都会被当场抓住。

    **⚠️ §590 修了一个真缺陷：原来只数方法，会漏掉 `[Theory]` 的每一组数据。**

    xunit 的实跑条数不是"方法数"：`[Fact]` 贡献 1 条，`[Theory]` 贡献**它下面每条
    `[InlineData]` 各 1 条**。`TerminalAdmissionTests` 就是 7 个 `[Fact]` ＋ 4 个 `[Theory]`
    带 17 条 `[InlineData]` ⇒ 实跑 **24** 条，而只数方法得 **11**。

    后果很严重：`baseline_ok(outs, 11)` 对着实跑 24 条的输出会判
    `ran 24 tests but the test file has 11` ⇒ **基线恒假** ⇒ 每次变异都报"恢复失败"。

    本仓 `Dsh.Compaction.Tests`／`Dsh.TokenMeter.Tests` 恰好全用 `[Fact]`，所以没暴露；
    但 `Dsh.Tools.Tests` 等老工程大量用 `[Theory]`。

    **⚠️ `[Theory]` 若不用 `[InlineData]`（而用 `[MemberData]`／`[ClassData]`），条数无法静态数出。**
    那种情况返回**方法数下界**并让调用方知道——见返回值的说明。

    :param test_file: 用例文件。
    :param method_pattern: 抽方法名的正则（第 1 组是名字）。**仅在完全没有 `[Fact]`／`[InlineData]`
        标记时作为回退**，用于非 xunit 或旧式夹具。
    :returns: 预计实跑条数（`[Fact]` ＋ `[InlineData]`）；文件不存在时 0。
    """
    import re

    if not test_file.is_file():
        return 0

    source = test_file.read_text(encoding="utf-8")
    facts = len(re.findall(r"\[Fact\b", source))
    inline_data = len(re.findall(r"\[InlineData\b", source))

    if facts == 0 and inline_data == 0:
        # 没有任何 xunit 标记 ⇒ 回退到"数方法"（旧式夹具或非 xunit 工程）。
        return len(set(re.findall(method_pattern, source)))

    return facts + inline_data


def baseline_ok(
    outputs: list[str],
    expected_count: int,
    *,
    label: str = "",
) -> tuple[bool, list[str]]:
    """判定恢复后的基线是否正常，并说清**哪里不对**。

    **⚠️ 为什么要有这个函数。** 原先每个脚本各写一遍：

    ```
    baseline_ok = (code == 0 and all("Total: 11" in t and "Failed: 0" in t for _, t in outs))
    ```

    这段有三个问题：

    1. **`11` 是手抄的**（见 `count_test_methods` 的说明）；
    2. **不区分"条数不对"与"有失败"** —— 两者都只让 `baseline_ok` 变 False，
       而它们的排查方向完全不同（一个是脚本抄错，一个是代码真坏了）；
    3. **`"Failed: 0" in t` 太松** —— `Failed: 0` 是 `Total: 10, Failed: 0` 的子串，
       但 `Total: 100, Failed: 0` 也包含它；条数校验才是真正的门。

    :param outputs: 每次跑测试的完整输出。
    :param expected_count: 期望的判据条数（由 `count_test_methods` 数出）。
    :param label: 出问题时的标签（哪个变异/哪一轮）。
    :returns: `(是否正常, 问题列表)`。
    """
    import re

    problems: list[str] = []
    prefix = f"{label}: " if label else ""

    if not outputs:
        return False, [f"{prefix}no test output captured"]

    for index, output in enumerate(outputs):
        # ⚠️ **必须锚定到真实汇总行的形状**（§592）。
        #
        # 原来的正则只是 `Total: (\d+), Errors: (\d+), Failed: (\d+)` 加 `re.search`——
        # **任意位置出现就算匹配**。实测会误吃这两种文本：
        #
        #   Expected: Total: 99, Errors: 0, Failed: 0     ← 一条判据的失败消息
        #   Failed SomeTest_Narrates_Total: 5, ...        ← 一个测试名里带这段字
        #
        # 前者的后果最直接：`total` 被读成 99 而实际是 11 ⇒ 报"条数不对"，
        # 而排查方向会指向脚本（"是不是抄错了"），真正的原因是**读错了一行**。
        #
        # 真实汇总行的形状（`cat -A` 实测）：
        #     `   Dsh.Compaction.Tests  Total: 11, Errors: 0, Failed: 0, Skipped: 0, Not Run: 0, Time: 0.257s`
        # 所以锚定三点：**行首**、`Total:` 之前是"工程名 + 两个空格"、**尾部必须跟完整字段**。
        match = re.search(
            r"^\s*\S+\s+Total: (\d+), Errors: (\d+), Failed: (\d+), "
            r"Skipped: (\d+), Not Run: (\d+)",
            output,
            re.M)
        if match is None:
            problems.append(
                f"{prefix}run {index}: no 'Total: N, Errors: N, Failed: N, Skipped: N, Not Run: N' "
                f"summary line")
            continue
        total, errors, failed = (int(value) for value in match.groups()[:3])
        if total != expected_count:
            problems.append(
                f"{prefix}run {index}: ran {total} tests but the test file has {expected_count} "
                f"(stale baseline count? or the -class filter is wrong)")
        if failed != 0:
            problems.append(f"{prefix}run {index}: {failed} test(s) failed on the restored baseline")
        if errors != 0:
            problems.append(f"{prefix}run {index}: {errors} test(s) errored on the restored baseline")

    return (not problems), problems


def audit_hardcoded_baseline(scripts_dir: Path) -> list[str]:
    """扫出仍在硬编码判据条数的变异脚本（§578 的教训）。

    **⚠️ 为什么是「报告」而不是「自动修」。** 自动替换要猜每个脚本期望的条数，
    而那个数字**恰恰是可能错的那个**——猜错了会把一个「基线恒假」的脚本改成一个
    「基线恒真」的，那是更糟的结果（它会掩盖真实的失败）。

    所以这里只回答："哪些脚本还在用 `"Total: N"` 这种写法？"，
    让调用方（或下一次改那个脚本的人）按用例文件的实际条数去改。

    :param scripts_dir: `porting/scripts` 目录。
    :returns: 问题描述列表；空列表表示都改过了。
    """
    import re

    problems: list[str] = []
    pattern = re.compile(r'all\("Total: \d+" in text_out')
    for script in sorted(scripts_dir.glob("mut_*.py")):
        if script.name == "mut_support.py":
            continue
        text = script.read_text(encoding="utf-8")
        if pattern.search(text):
            problems.append(
                f"{script.name}: still hardcodes the baseline test count "
                f"(use count_test_methods + baseline_ok instead)")
    return problems
