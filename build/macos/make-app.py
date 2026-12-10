#!/usr/bin/env python3
"""组装 macOS .app bundle 并打包为 zip。

macOS 的 .app 是目录而非单文件，结构为：
    App.app/
    ├── Contents/
    │   ├── Info.plist      元数据（CFBundle* 键）
    │   ├── PkgInfo         固定内容 "APPL????"
    │   ├── MacOS/          可执行文件与全部 .NET 运行时
    │   └── Resources/      图标等资源
    └── （可选）Contents/_CodeSignature

.hdiutil 只存在于 macOS，因此本脚本产出 .app + .zip：
在 macOS 上可直接把 .app 拖入 Finder 使用，zip 可分发给其他机器；
若需 .dmg，在 macOS 上执行 hdiutil create 即可。

用法：
    python make-app.py <发布输出目录> <目标 .app 路径> [版本]
"""

import os
import plistlib
import shutil
import stat
import sys
import zipfile

APP_NAME = "HJ212 Simulator"
BUNDLE_ID = "com.hj212.simulator"
COPYRIGHT = "HJ212 Simulator"


def _clear_dir(path: str) -> None:
    """清空目录（分批删除，避免一次性删除过多文件触发限制）。"""
    if not os.path.isdir(path):
        return
    for entry in os.listdir(path):
        full = os.path.join(path, entry)
        if os.path.isdir(full):
            _clear_dir(full)
            try:
                os.rmdir(full)
            except OSError:
                pass
        else:
            os.remove(full)


def _make_executable(path: str) -> None:
    """设置可执行位。Windows 上 os.chmod 仅能切换只读属性，
    因此真正的 Unix 权限在打包 zip 时通过 external_attr 写入。"""
    try:
        st = os.stat(path)
        os.chmod(path, st.st_mode | stat.S_IXUSR | stat.S_IXGRP | stat.S_IXOTH)
    except OSError:
        pass


def build_info_plist(exe_name: str, version: str) -> bytes:
    """生成 Info.plist。"""
    info = {
        "CFBundleName": APP_NAME,
        "CFBundleDisplayName": APP_NAME,
        "CFBundleIdentifier": BUNDLE_ID,
        "CFBundleVersion": version,
        "CFBundleShortVersionString": version,
        "CFBundlePackageType": "APPL",
        "CFBundleSignature": "????",
        "CFBundleExecutable": exe_name,
        "CFBundleInfoDictionaryVersion": "6.0",
        "NSHighResolutionCapable": True,
        "LSMinimumSystemVersion": "11.0",
        "NSHumanReadableCopyright": COPYRIGHT,
        "LSApplicationCategoryType": "public.app-category.utilities",
        # Avalonia 走 X11/Cocoa，需允许从任意来源打开（未签名时尤其重要）
        "NSRequiresAquaSystemAppearance": False,
    }
    return plistlib.dumps(info, sort_keys=True)


def collect_files(src: str):
    """收集发布目录下的全部文件，返回 (相对路径, 绝对路径) 列表。"""
    out = []
    for dirpath, dirnames, filenames in os.walk(src):
        dirnames.sort()
        filenames.sort()
        for name in filenames:
            full = os.path.join(dirpath, name)
            rel = os.path.relpath(full, src).replace(os.sep, "/")
            out.append((rel, full))
    return out


def build_app(publish_dir: str, app_path: str, version: str) -> str:
    """生成 .app bundle，返回可执行文件名。"""
    exe_name = "HJ212Simulator"

    contents = os.path.join(app_path, "Contents")
    macos_dir = os.path.join(contents, "MacOS")
    resources_dir = os.path.join(contents, "Resources")

    _clear_dir(app_path)
    os.makedirs(macos_dir, exist_ok=True)
    os.makedirs(resources_dir, exist_ok=True)

    # 发布产物整体放进 Contents/MacOS/，.NET 运行时依赖同目录查找
    for rel, full in collect_files(publish_dir):
        dest = os.path.join(macos_dir, rel.replace("/", os.sep))
        os.makedirs(os.path.dirname(dest), exist_ok=True)
        shutil.copy2(full, dest)

    _make_executable(os.path.join(macos_dir, exe_name))

    with open(os.path.join(contents, "Info.plist"), "wb") as f:
        f.write(build_info_plist(exe_name, version))

    with open(os.path.join(contents, "PkgInfo"), "w") as f:
        f.write("APPL????")

    return exe_name


def make_zip(app_path: str, zip_path: str) -> None:
    """打包为 zip，并写入 Unix 权限位（external_attr）。

    macOS 解压后依赖可执行位，用 Windows 的 zip 会丢失权限，
    因此这里显式把 0755 写进 external_attr 的高 16 位。
    """
    os.makedirs(os.path.dirname(os.path.abspath(zip_path)), exist_ok=True)
    if os.path.exists(zip_path):
        os.remove(zip_path)

    with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
        for dirpath, dirnames, filenames in os.walk(app_path):
            dirnames.sort()
            filenames.sort()
            for name in filenames:
                full = os.path.join(dirpath, name)
                rel = os.path.relpath(full, os.path.dirname(app_path)).replace(os.sep, "/")
                zinfo = zipfile.ZipInfo(rel)
                zinfo.compress_type = zipfile.ZIP_DEFLATED
                zinfo.external_attr = (0o755 << 16) | 0o600
                with open(full, "rb") as f:
                    zf.writestr(zinfo, f.read())


def main() -> int:
    if len(sys.argv) < 3:
        print(__doc__)
        return 2
    publish_dir, app_path = sys.argv[1], sys.argv[2]
    version = sys.argv[3] if len(sys.argv) > 3 else "1.0.0"

    if not os.path.isdir(publish_dir):
        print(f"发布目录不存在：{publish_dir}")
        return 1

    exe = build_app(publish_dir, app_path, version)
    zip_path = os.path.splitext(app_path)[0] + ".zip"
    make_zip(app_path, zip_path)

    total = sum(os.path.getsize(os.path.join(dp, f))
                for dp, _, fs in os.walk(app_path) for f in fs)
    print(f"应用包：{app_path}")
    print(f"可执行：Contents/MacOS/{exe}")
    print(f"压缩包：{zip_path}")
    print(f"解包体积：{total} 字节")
    print(f"zip 大小：{os.path.getsize(zip_path)} 字节")
    print("\n提示：在 macOS 上可用 hdiutil 生成 dmg：")
    print(f'  hdiutil create -volname "HJ212 Simulator" -srcfolder "{app_path}" -ov -format UDZO '
          f'"HJ212Simulator-{version}.dmg"')
    return 0


if __name__ == "__main__":
    sys.exit(main())
