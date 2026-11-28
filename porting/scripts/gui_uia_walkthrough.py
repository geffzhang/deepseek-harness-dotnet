"""§705：真机 GUI 交互走查（UIA 后端，不依赖合成键盘）。

前置：
  pip install --user pywinauto
  桌面窗口已经起来，并且 provider 指向配好脚本回复的仿真服务
  （例如先跑 `dotnet run --project tools/Dsh.AppHost`）。

用法：
  python porting/scripts/gui_uia_walkthrough.py [桌面 exe 路径]

为什么不用 SendInput 模拟键盘：DPI 虚拟化与输入法会让焦点漂移，
同一段脚本时灵时不灵；UIA 直接操作控件的 Value/Invoke 模式，
走的是窗口自己的事件路径，稳定且可断言。
"""
from __future__ import annotations

import sys
import time
from pathlib import Path

from pywinauto import Application

DEFAULT_EXE = (
    Path(__file__).resolve().parents[2]
    / "src/Dsh.Desktop/bin/Debug/net11.0/Dsh.Desktop.exe"
)


def texts(window) -> list[str]:
    """取窗口里所有 Static/Text 的可见文本（时间线的行就在其中）。"""
    result = []
    for control in window.descendants():
        try:
            if control.friendly_class_name() in ("Static", "Text"):
                value = control.window_text()
                if value:
                    result.append(value)
        except Exception:
            continue
    return result


def main() -> int:
    exe = Path(sys.argv[1]) if len(sys.argv) > 1 else DEFAULT_EXE
    app = Application(backend="uia").connect(path=str(exe))
    window = app.window(title="dsh desktop")
    window.set_focus()
    assert window.exists(), "dsh desktop window not found"

    def value(auto_id: str) -> str:
        return window.child_window(auto_id=auto_id).window_text()

    # 1) 真输入 + 真发送：时间线必须同时有用户那一半和模型那一半（§704）。
    message = "你好，仿真服务"
    window.child_window(auto_id="Input", control_type="Edit").set_edit_text(message)
    window.child_window(auto_id="SendButton").click_input()

    deadline = time.monotonic() + 15
    rendered: list[str] = []
    while time.monotonic() < deadline:
        rendered = texts(window)
        if any(line.startswith("模型：") for line in rendered):
            break
        time.sleep(0.1)

    assert any(f"你：{message}" in line for line in rendered), (
        f"用户消息没进时间线：{rendered}"
    )
    assert any(line.startswith("模型：") for line in rendered), (
        f"模型回复没进时间线：{rendered}"
    )
    print("ok: 发送 → 时间线含用户消息与模型回复")

    # 2) 新建项目 → 改名 → 删除，断言回到原项目。
    original_name = value("ProjectNameText")
    window.child_window(auto_id="NewProjectButton").click_input()
    time.sleep(0.5)
    assert value("ProjectNameText") != original_name, "新建项目没有切换"
    print("ok: 新项目 →", value("ProjectNameText"))

    window.child_window(auto_id="ProjectNameInput", control_type="Edit").set_edit_text("珠江项目")
    window.child_window(auto_id="RenameProjectButton").click_input()
    time.sleep(0.5)
    assert value("ProjectNameText") == "项目：珠江项目", value("ProjectNameText")
    print("ok: 改名 →", value("ProjectNameText"))

    window.child_window(auto_id="DeleteProjectButton").click_input()
    time.sleep(0.5)
    assert value("ProjectNameText") == original_name, value("ProjectNameText")
    print("ok: 删除 →", value("ProjectNameText"))

    print("真机 UIA 走查全通")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
