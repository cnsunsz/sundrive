#!/usr/bin/env python3
"""Compress rclone.exe -> assets/rclone.exe.gz so SunDrive.csproj embeds it
into a true single-file SunDrive.exe."""
import gzip
import os
import shutil
import sys


def main():
    if len(sys.argv) < 2:
        print("usage: bundle_rclone.py <path-to-rclone.exe>", file=sys.stderr)
        sys.exit(1)
    src = sys.argv[1]
    if not os.path.isfile(src):
        print(f"rclone.exe not found: {src}", file=sys.stderr)
        sys.exit(1)
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    assets = os.path.join(root, "assets")
    os.makedirs(assets, exist_ok=True)
    dst = os.path.join(assets, "rclone.exe.gz")
    with open(src, "rb") as fin, gzip.open(dst, "wb", compresslevel=6) as fout:
        shutil.copyfileobj(fin, fout, length=1024 * 1024)
    src_mb = os.path.getsize(src) / (1024 * 1024)
    dst_mb = os.path.getsize(dst) / (1024 * 1024)
    print(f"bundled {src} ({src_mb:.1f} MB) -> {dst} ({dst_mb:.1f} MB)")


if __name__ == "__main__":
    main()
