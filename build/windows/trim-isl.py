#!/usr/bin/env python3
"""把官方语言包裁剪为与指定 Inno Setup 版本兼容的子集。

官方中文语言包从 Inno Setup 6.5.0 起随安装包提供，其中少量消息名在更早
版本（如 6.0.5）中不存在，编译时会告警 "message name ... is not recognized"。
这些消息在旧版本里本就没有对应项，删除后编译器会自动回退到 Default.isl 的
英文文本，不影响安装向导的功能。

用法：
    python trim-isl.py <语言包.inl> <参考 Default.isl> <输出路径>
"""

import re
import sys

KEY_RE = re.compile(r"^([A-Za-z0-9_]+)\s*=")


def supported_keys(default_isl: str) -> set:
    """从 Default.isl 提取该版本支持的消息名。"""
    keys = set()
    with open(default_isl, encoding="utf-8-sig", errors="replace") as f:
        for line in f:
            m = KEY_RE.match(line)
            if m:
                keys.add(m.group(1))
    return keys


def trim(src: str, default_isl: str, dst: str) -> tuple:
    """裁剪语言包，返回 (保留条数, 删除条数)。"""
    allowed = supported_keys(default_isl)
    kept = []
    removed = []
    # 保持原始行序，遇到不兼容消息整条删除（含其续行以 \ 结尾的情况）
    with open(src, encoding="utf-8-sig", errors="replace") as f:
        lines = f.readlines()

    i = 0
    while i < len(lines):
        line = lines[i]
        m = KEY_RE.match(line)
        if not m:
            kept.append(line)
            i += 1
            continue
        key = m.group(1)
        block = [line]
        j = i + 1
        # 收集以反斜杠结尾的续行
        while j < len(lines) and lines[j - 1].rstrip("\n").endswith("\\"):
            block.append(lines[j])
            j += 1
        if key in allowed:
            kept.extend(block)
        else:
            removed.append(key)
        i = j

    with open(dst, "w", encoding="utf-8", newline="\r\n") as f:
        f.writelines(kept)
    return len(kept), len(removed)


def main() -> int:
    if len(sys.argv) != 4:
        print(__doc__)
        return 2
    src, default_isl, dst = sys.argv[1], sys.argv[2], sys.argv[3]
    kept, removed = trim(src, default_isl, dst)
    print(f"保留 {kept} 行，移除 {len(removed)} 条不兼容消息：")    for k in removed:
        print(f"  - {k}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
