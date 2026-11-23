"""审计变异脚本里仍在硬编码的判据条数与标签表（§575／§578 的教训）。

用法：

    python porting/scripts/audit_mutation_scripts.py

它只报告、不改文件。退出码：0 全部合规，1 有问题。

## 为什么需要它

两次被同一类问题咬到：

- **§575**：`TAGS` 表是从别的脚本抄的，十一项全是另一个类的方法名 ⇒ 匹配到的 FAIL 被
  **静默丢弃** ⇒ 假 GREEN。
- **§578**：基线判定的 `"Total: 13"` 那个 13 是手抄的，与用例文件脱钩 ⇒ `baseline_ok` **恒假**。

两次的共同点：**一个手写常量与实际事实之间没有任何机制保证一致。**

`mut_support` 现在提供了三个函数（`assert_tag_table_matches` / `count_test_methods` /
`baseline_ok`）让脚本**从事实来源读出来再比**。本审计扫出还没改的脚本。

## 为什么只报告、不自动改

自动替换要猜每个脚本期望的条数，而那个数字**恰恰是可能错的那个**。
猜错了会把「基线恒假」改成「基线恒真」——那是更糟的结果，它会掩盖真实的失败。
"""

from __future__ import annotations

import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))

from mut_support import audit_hardcoded_baseline, count_test_methods  # noqa: E402

import re  # noqa: E402

SCRIPTS = Path(__file__).parent
REPO = SCRIPTS.parent.parent

# 脚本名 → 它服务的那条判据所在的用例文件（相对仓库根）。
# ⚠️ 没列在这里的脚本不做标签表核对（它们可能用别的抽取方式，或标签表就是手写的两份之一）。
TAG_TABLE_TARGETS: dict[str, str] = {
    "mut_lookup_resolver.py": "test/Dsh.Rpc.Host.Tests/RemoteLookupResolverTests.cs",
    "mut_receiver_resolver.py": "test/Dsh.Rpc.Host.Tests/RemoteReceiverResolverTests.cs",
    "mut_remote_access.py": "test/Dsh.RemoteAccess.Tests/RemoteAccessDeciderTests.cs",
    "mut_rpc_peer.py": "test/Dsh.Rpc.Host.Tests/PeerTests.cs",
    "mut_wire_stream.py": "test/Dsh.Rpc.Host.Tests/WireStreamTests.cs",
    "mut_compactable_range.py": "test/Dsh.Compaction.Tests/CompactableRangeSelectorTests.cs",
    "mut_summary_framing.py": "test/Dsh.Compaction.Tests/SummaryFramingTests.cs",
}


def stale_tag_tables() -> list[str]:
    """核对已知脚本的标签表与用例方法是否一一对应。"""
    problems: list[str] = []
    for name, relative in sorted(TAG_TABLE_TARGETS.items()):
        script = SCRIPTS / name
        if not script.is_file():
            problems.append(f"{name}: script not found")
            continue

        text = script.read_text(encoding="utf-8")
        table = set(re.findall(r'^\s+"([A-Za-z0-9_]+)": "T\d+",', text, re.M))
        if not table:
            problems.append(f"{name}: no tag table found (format changed?)")
            continue

        test_file = REPO / relative
        if not test_file.is_file():
            problems.append(f"{name}: test file not found: {relative}")
            continue

        methods = set(re.findall(
            r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\(", test_file.read_text(encoding="utf-8")))
        for missing in sorted(methods - table):
            problems.append(f"{name}: test method {missing} has no tag (failures would be dropped)")
        for stale in sorted(table - methods):
            problems.append(f"{name}: tag {stale} names a method the test file does not have")
    return problems


def stale_baseline_counts() -> list[str]:
    """查出「脚本里写的条数」与「用例文件实际会跑多少条」不一致的脚本（§590）。

    **⚠️ 为什么这条检查必须有。** §579 引入了 `count_test_methods` 让新脚本从事实来源取条数，
    但**旧脚本里的手写数字没有人核对过**。§590 一查就发现两个：

    - `mut_small_packages_a.py` 写 11，实际 9；
    - `mut_static_route.py` 写 21，实际 24（那个类后来加了判据）。

    两者的后果一样：`baseline_ok` **恒假** ⇒ 每次变异都报"恢复失败"，指向完全错误的地方。

    **⚠️ 这条检查依赖 `count_test_methods` 正确。** §590 之前它只数方法、漏掉 `[Theory]`
    的每一组数据，于是 `TerminalAdmissionTests`（7 个 Fact ＋ 17 个 InlineData = 24 条）
    被数成 11 —— **检查本身会误报 11 个"过时"**。修好数法之后只剩 2 个真过时。

    **教训：一个用来发现错误的工具，它自己的正确性也要被怀疑。** 第一次跑出
    "11 个不符"时，正确答案不是去改那 11 个数字，而是先问"我这个数法对不对"。

    :returns: 问题描述列表。
    """
    problems: list[str] = []
    for script in sorted(SCRIPTS.glob("mut_*.py")):
        if script.name == "mut_support.py":
            continue
        txt = script.read_text(encoding="utf-8")
        declared_m = re.search(r'all\("Total: (\d+)" in text_out', txt)
        if not declared_m:
            continue
        declared = int(declared_m.group(1))

        proj_m = re.search(r'EXE = REPO / "test/([^/]+)/', txt)
        cls_m = re.search(r'-class", "([A-Za-z.]+)"', txt)
        if not proj_m or not cls_m:
            # 跑整个工程的脚本无法按单类核算（见 mut_remote_stream_table.py 的注释）。
            continue

        proj = proj_m.group(1)
        klass = cls_m.group(1).split(".")[-1]
        candidate = REPO / "test" / proj / (klass + ".cs")
        if not candidate.is_file():
            problems.append(f"{script.name}: cannot locate {candidate.relative_to(REPO).as_posix()}")
            continue

        actual = count_test_methods(candidate)
        if actual != declared:
            problems.append(
                f"{script.name}: baseline says Total: {declared} but {klass} actually runs {actual} "
                f"(baseline_ok is silently false)")
    return problems


def main() -> int:
    hardcoded = audit_hardcoded_baseline(SCRIPTS)
    stale = stale_tag_tables()
    counts = stale_baseline_counts()
    problems = hardcoded + stale + counts

    if not problems:
        print("✅ 所有已登记脚本都从事实来源取条数与标签")
        return 0

    print(f"‼️ {len(problems)} 个问题：\n")
    for problem in problems:
        print(f"  {problem}")
    print("\n改法：用 mut_support.count_test_methods + baseline_ok 取代手写条数；")
    print("     用 assert_tag_table_matches 取代手抄标签表。")
    return 1


if __name__ == "__main__":
    sys.exit(main())
