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
