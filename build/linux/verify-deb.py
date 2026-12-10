#!/usr/bin/env python3
"""校验 .deb 包结构是否合法（不依赖 dpkg）。

按 dpkg 的规则检查：
  1. ar 全局头正确
  2. 成员顺序为 debian-binary / control.tar.gz / data.tar.gz
  3. debian-binary 内容为 "2.0"
  4. control 可解析且含必填字段
  5. data 中的可执行文件保留了可执行位
"""
import io
import sys
import tarfile


def read_ar(path):
    with open(path, "rb") as f:
        blob = f.read()
    assert blob[:8] == b"!<arch>\n", "ar 全局头错误"
    off = 8
    members = []
    while off < len(blob):
        header = blob[off:off + 60]
        assert len(header) == 60, "成员头不完整"
        name = header[0:16].decode().strip().rstrip("/")
        size = int(header[48:58].decode().strip())
        data = blob[off + 60:off + 60 + size]
        members.append((name, data))
        off += 60 + size
        if size % 2:
            off += 1
    return members


def main():
    path = sys.argv[1]
    members = read_ar(path)
    names = [n for n, _ in members]
    print(f"ar 成员：{names}")

    assert names == ["debian-binary", "control.tar.gz", "data.tar.gz"], \
        f"成员顺序错误：{names}"

    d = dict(members)
    assert d["debian-binary"] == b"2.0\n", f"debian-binary 内容错误：{d['debian-binary']!r}"
    print("✓ debian-binary = 2.0")

    with tarfile.open(fileobj=io.BytesIO(d["control.tar.gz"]), mode="r:gz") as t:
        ctl = t.extractfile("./control").read().decode()
    print("✓ control.tar.gz 可解析")
    print("--- control 内容 ---")
    for line in ctl.strip().splitlines():
        print("   ", line)

    fields = {}
    for line in ctl.splitlines():
        if line.startswith(" ") or line.startswith("\t"):
            continue
        if ":" in line:
            k, v = line.split(":", 1)
            fields[k.strip()] = v.strip()
    for required in ("Package", "Version", "Architecture", "Maintainer", "Description"):
        assert required in fields, f"control 缺少字段：{required}"
    print("✓ control 必填字段齐全")

    with tarfile.open(fileobj=io.BytesIO(d["data.tar.gz"]), mode="r:gz") as t:
        names_in_data = t.getnames()
        exec_bits = []
        for m in t.getmembers():
            if m.name.endswith("/"):
                continue
            if m.mode & 0o111:
                exec_bits.append((m.name, oct(m.mode)))
        # 抽样验证关键文件
        assert "./usr/bin/hj212simulator" in names_in_data, "缺少启动脚本"
        assert "./usr/share/hj212simulator/HJ212Simulator" in names_in_data, "缺少主程序"
        assert "./usr/share/applications/hj212simulator.desktop" in names_in_data, "缺少 desktop 文件"
        assert any(n.startswith("./DEBIAN") for n in names_in_data) is False, "DEBIAN 不应出现在 data 中"

    print(f"✓ data.tar.gz 含 {len(names_in_data)} 个条目")
    print("--- 可执行位保留的文件 ---")
    for n, mode in exec_bits:
        print(f"   {n}  {mode}")
    assert any(n == "./usr/bin/hj212simulator" for n, _ in exec_bits), \
        "启动脚本缺少可执行位"
    print("✓ 权限位正确保留")

    print("\n包结构校验全部通过")
    return 0


if __name__ == "__main__":
    sys.exit(main())
