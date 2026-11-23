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


def stale_tag_tables() -> list[str]:
    """核对**每一个带 `TAGS` 表的脚本**，标签表与它跑的测试方法是否一一对应（§591）。

    **⚠️ §591 之前这个检查只覆盖手工登记的 8 个脚本，而实际有 24 个脚本带 `TAGS` 表。**
    剩下 16 个里，`mut_static_route.py` **有两个方法没有标签**——它们的 `[FAIL]` 行会被
    `if short in TAGS` 静默丢弃 ⇒ **那两条变异永远判 GREEN**。这正是 §575 记录过的缺陷形态，
    在无人守卫的地方又长出来了。

    **⚠️ 一个脚本可以跑多个 `-class`。** `mut_small_packages_a.py` 同时跑
    `AnonymousUserIdTests` 与 `LazyLoadTests`，标签表覆盖两者的并集。
    只按单个类核对会误报"stale tag"（§591 首轮就误报了这一个）——
    **所以必须把所有 `-class` 的方法取并集再比。**

    **⚠️ 为什么是「报告」而不是「自动补 tag」。** 补 tag 要猜编号，而编号错了不会报错，
    只会让 `reds()` 把两条不同的判据混成一个——那是更隐蔽的错误。

    :returns: 问题描述列表。
    """
    problems: list[str] = []
    for script in sorted(SCRIPTS.glob("mut_*.py")):
        if script.name == "mut_support.py":
            continue
        txt = script.read_text(encoding="utf-8")
        table_m = re.search(r"^TAGS = \{(.*?)^\}", txt, re.S | re.M)
        if not table_m:
            continue
        tags = dict(re.findall(r'"([A-Za-z0-9_]+)": "(T\d+)"', table_m.group(1)))

        proj_m = re.search(r'EXE = REPO / "test/([^/]+)/', txt)
        if not proj_m:
            problems.append(f"{script.name}: has a TAGS table but cannot locate its test project")
            continue

        classes = re.findall(r'-class", "([A-Za-z.]+)"', txt)
        # ⚠️ 没有 -class ⇒ 脚本跑**整个工程**（§591）。
        #
        # **这类脚本只核对一半**：表里每一项都要能在工程里找到对应方法（防 stale），
        # **但不核对"有没有方法漏标签"**——因为跑整工程的脚本，它的 `TAGS` 本来就只覆盖
        # 它变异会打到的那些类，未列出的方法失败不会被它关心。
        #
        # ⚠️ 第一版对这类脚本也核了"漏标签"，于是把整个工程的几百个方法全报成 untagged
        # （输出 54KB）——**那是把检查做过头**，会让真正的缺陷淹在噪音里。
        whole_project = not classes
        files: list[Path] = []
        if classes:
            for full in classes:
                files.append(REPO / "test" / proj_m.group(1) / (full.split(".")[-1] + ".cs"))
        else:
            files = sorted((REPO / "test" / proj_m.group(1)).glob("*Tests.cs"))

        methods: set[str] = set()
        missing_files: list[str] = []
        for candidate in files:
            if not candidate.is_file():
                missing_files.append(candidate.stem)
                continue
            methods |= set(re.findall(
                r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\(",
                candidate.read_text(encoding="utf-8")))

        if missing_files:
            problems.append(f"{script.name}: cannot locate {', '.join(missing_files)}")
            continue
        if not methods:
            scope = ", ".join(classes) if classes else f"all *Tests.cs in {proj_m.group(1)}"
            problems.append(f"{script.name}: no test methods found for {scope}")
            continue

        untagged = [] if whole_project else sorted(methods - set(tags))
        unknown = sorted(set(tags) - methods)
        if untagged:
            problems.append(
                f"{script.name}: these test methods have no tag "
                f"(their failures would be silently dropped): {', '.join(untagged)}")
        if unknown:
            problems.append(
                f"{script.name}: the tag table names methods the tests do not have "
                f"(stale copy?): {', '.join(unknown)}")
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
        classes = re.findall(r'-class", "([A-Za-z.]+)"', txt)
        if not proj_m or not classes:
            # 跑整个工程的脚本无法按单类核算（见 mut_remote_stream_table.py 的注释）。
            continue

        proj = proj_m.group(1)
        # ⚠️ **一个脚本可以跑多个 `-class`，实跑条数是它们之和**（§594）。
        #
        # §590 这一版只取了**第一个** `-class`，于是把 `mut_small_packages_a.py`
        # （`AnonymousUserIdTests` 9 条 ＋ `LazyLoadTests` 2 条 = **11**）误判成
        # "写 11 实际 9"，然后我把一个**本来正确**的数字改成了 9 ⇒ `baseline_ok` 反而变成恒假。
        #
        # **这正是「检查工具本身要怀疑」那条纪律的又一次实例**：§590 我怀疑了
        # `count_test_methods` 的"数方法 vs 数用例"，却没怀疑"单类 vs 多类"。
        actual = 0
        missing: list[str] = []
        for full in classes:
            klass = full.split(".")[-1]
            candidate = REPO / "test" / proj / (klass + ".cs")
            if not candidate.is_file():
                missing.append(klass)
                continue
            actual += count_test_methods(candidate)

        if missing:
            problems.append(
                f"{script.name}: cannot locate {', '.join(missing)} under test/{proj}")
            continue

        if actual != declared:
            problems.append(
                f"{script.name}: baseline says Total: {declared} but "
                f"{' + '.join(c.split('.')[-1] for c in classes)} actually run {actual} "
                f"(baseline_ok is silently false)")
    return problems


def tag_name_collisions() -> list[str]:
    """查出「多类脚本里出现同名测试方法」的脚本（§593）。

    **⚠️ 为什么这是一个隐患。** `reds()` 从 `[FAIL]` 行里取出**完整方法名**后，用
    `method.rsplit(".", 1)[-1]` 取**短名**再查 `TAGS`。若一个脚本同时跑两个测试类
    （`-class A -class B`），而两个类里有**同名方法**，那么：

    - `A.Foo [FAIL]` 与 `B.Foo [FAIL]` 都会查 `TAGS["Foo"]`；
    - 拿到**同一个标签号** ⇒ `reds()` 返回的集合把两条判据混成一个。

    后果：一条变异**只红 A.Foo 却被算成"红了 Foo"**，而另一条只红 B.Foo 的变异也会被算成
    "红了 Foo" ⇒ **两者都无法与对方区分**。这是"判据互相冒充"，比漏判更难发现，
    因为报告里数字是对的、名字也是对的。

    **§593 实测：当前 0 个脚本有这个问题。** 做这个检查是为了在它出现时立刻报出来，
    而不是等某次变异莫名其妙"全判别"却发现不了原因。

    :returns: 问题描述列表。
    """
    problems: list[str] = []
    for script in sorted(SCRIPTS.glob("mut_*.py")):
        if script.name == "mut_support.py":
            continue
        txt = script.read_text(encoding="utf-8")
        classes = re.findall(r'-class", "([A-Za-z.]+)"', txt)
        if len(classes) < 2:
            continue
        proj_m = re.search(r'EXE = REPO / "test/([^/]+)/', txt)
        if not proj_m:
            continue
        table_m = re.search(r"^TAGS = \{(.*?)^\}", txt, re.S | re.M)
        if not table_m:
            continue
        tagged = set(re.findall(r'"([A-Za-z0-9_]+)":', table_m.group(1)))

        per_class: dict[str, set[str]] = {}
        for full in classes:
            klass = full.split(".")[-1]
            candidate = REPO / "test" / proj_m.group(1) / (klass + ".cs")
            if not candidate.is_file():
                continue
            per_class[klass] = tagged & set(re.findall(
                r"public (?:async )?(?:Task|void) ([A-Za-z0-9_]+)\(",
                candidate.read_text(encoding="utf-8")))

        names = sorted(per_class)
        for i in range(len(names)):
            for j in range(i + 1, len(names)):
                shared = per_class[names[i]] & per_class[names[j]]
                if shared:
                    problems.append(
                        f"{script.name}: {names[i]} and {names[j]} both define "
                        f"{', '.join(sorted(shared))} — one tag would cover two tests "
                        f"(reds() looks them up by short name)")
    return problems


def main() -> int:
    hardcoded = audit_hardcoded_baseline(SCRIPTS)
    stale = stale_tag_tables()
    counts = stale_baseline_counts()
    collisions = tag_name_collisions()
    problems = hardcoded + stale + counts + collisions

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
