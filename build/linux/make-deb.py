#!/usr/bin/env python3
"""在缺少 dpkg-deb 的环境（如 Windows）下生成 Debian/Ubuntu .deb 安装包。

.deb 是 ar 静态归档，内含三个成员，顺序固定：
    debian-binary   版本标记，内容为 "2.0\\n"
    control.tar.gz  包元数据（control、md5sums 等）
    data.tar.gz     实际文件树

dpkg 只依赖 ar 格式，不关心 tar 内的压缩方式，因此用 gzip 压缩 tar 即可，
与 dpkg-deb --build 的产物在结构上等价。

用法：
    python make-deb.py <打包根目录> <输出.deb 路径>
"""

import gzip
import hashlib
import io
import os
import sys
import tarfile
import time

# ar 归档的全局头，固定为 "!<arch>\n"
AR_MAGIC = b"!<arch>\n"


def _ar_member(name: bytes, data: bytes, mtime: int) -> bytes:
    """按 ar 格式打包一个成员：60 字节头 + 数据 + 偶数长度填充。"""
    header = (
        name.ljust(16)[:16]
        + str(mtime).encode().ljust(12)[:12]
        + b"0".ljust(6)[:6]  # uid
        + b"0".ljust(6)[:6]  # gid
        + b"100644".ljust(8)[:8]  # mode
        + str(len(data)).encode().ljust(10)[:10]
        + b"`\n"
    )
    out = header + data
    # ar 成员数据按偶数字节对齐，奇数长度时补一个换行
    if len(data) % 2:
        out += b"\n"
    return out


def _tar_gz(entries, mode_of=None) -> bytes:
    """把 (归档内路径, 磁盘路径) 列表打包成 gzip 压缩的 tar。

    保留可执行位：dpkg 安装时依赖 mode 还原权限。
    mode_of 为可选的权限判定回调 (arcname, is_dir) -> int，
    缺省时取文件系统上的权限。
    """
    buf = io.BytesIO()
    with tarfile.open(fileobj=buf, mode="w", format=tarfile.GNU_FORMAT) as tar:
        for arcname, path in entries:
            st = os.stat(path)
            is_dir = os.path.isdir(path)
            info = tarfile.TarInfo(name=arcname)
            info.size = 0 if is_dir else st.st_size
            if mode_of is not None:
                info.mode = mode_of(arcname, is_dir)
            else:
                info.mode = st.st_mode & 0o777
            info.mtime = int(st.st_mtime)
            info.uid = 0
            info.gid = 0
            info.uname = "root"
            info.gname = "root"
            if is_dir:
                info.type = tarfile.DIRTYPE
                tar.addfile(info)
            else:
                info.type = tarfile.REGTYPE
                with open(path, "rb") as f:
                    tar.addfile(info, f)
    return gzip.compress(buf.getvalue(), compresslevel=9)


def build_control(root: str) -> bytes:
    """打包 DEBIAN/control 与 md5sums。"""
    debian = os.path.join(root, "DEBIAN")
    entries = [("./control", os.path.join(debian, "control"))]

    md5_path = os.path.join(debian, "md5sums")
    if os.path.isfile(md5_path):
        entries.append(("./md5sums", md5_path))

    # 保留 maintainer scripts
    for script in ("preinst", "postinst", "prerm", "postrm", "conffiles"):
        p = os.path.join(debian, script)
        if os.path.isfile(p):
            entries.append((f"./{script}", p))

    return _tar_gz(entries)


def build_data(root: str) -> bytes:
    """打包除 DEBIAN/ 外的全部文件树。

    权限位不能依赖文件系统：Windows 上 chmod 是空操作，NTFS 也不保存 Unix
    mode，因此按约定显式赋权——usr/bin 下的启动脚本与主程序置 0755，
    其余文件 0644、目录 0755。
    """
    entries = []
    for dirpath, dirnames, filenames in os.walk(root):
        dirnames.sort()
        filenames.sort()
        if os.path.abspath(dirpath) == os.path.abspath(root):
            dirnames[:] = [d for d in dirnames if d != "DEBIAN"]
        rel = os.path.relpath(dirpath, root).replace(os.sep, "/")
        base = "" if rel == "." else rel
        for name in sorted(dirnames):
            entries.append((f"./{base}/{name}/" if base else f"./{name}/",
                            os.path.join(dirpath, name)))
        for name in filenames:
            arc = f"./{base}/{name}" if base else f"./{name}"
            entries.append((arc, os.path.join(dirpath, name)))
    return _tar_gz(entries, mode_of=_mode_for)


def _mode_for(arcname: str, is_dir: bool) -> int:
    """按归档内路径判定 Unix 权限位。"""
    if is_dir:
        return 0o755
    if arcname == "./usr/bin/hj212simulator":
        return 0o755
    if arcname == "./usr/share/hj212simulator/HJ212Simulator":
        return 0o755
    return 0o644


def main() -> int:
    if len(sys.argv) != 3:
        print(__doc__)
        return 2
    root, out = sys.argv[1], sys.argv[2]

    if not os.path.isdir(root):
        print(f"打包根目录不存在：{root}")
        return 1
    if not os.path.isfile(os.path.join(root, "DEBIAN", "control")):
        print(f"缺少 DEBIAN/control：{root}")
        return 1

    mtime = int(time.time())
    parts = [
        _ar_member(b"debian-binary", b"2.0\n", mtime),
        _ar_member(b"control.tar.gz", build_control(root), mtime),
        _ar_member(b"data.tar.gz", build_data(root), mtime),
    ]

    os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
    with open(out, "wb") as f:
        f.write(AR_MAGIC)
        for p in parts:
            f.write(p)

    size = os.path.getsize(out)
    with open(out, "rb") as f:
        digest = hashlib.sha256(f.read()).hexdigest()
    print(f"安装包：{out}")
    print(f"大小：{size} 字节")
    print(f"SHA256：{digest}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
