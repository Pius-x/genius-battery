#!/usr/bin/env python3
"""打包 Chrome 扩展 zip：manifest.json 位于 zip 根目录，可用 --version 注入版本号。"""
import argparse
import json
import os
import re
import sys
import zipfile

VERSION_RE = re.compile(r'^\d+\.\d+\.\d+$')


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--version', default=None, help='写入 zip 内 manifest.json 的版本号（默认取仓库内版本）')
    ap.add_argument('--out-dir', default=None, help='输出目录（默认 dist/）')
    args = ap.parse_args()

    repo_root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    root = os.path.join(repo_root, 'extension')
    out_dir = args.out_dir or os.path.join(repo_root, 'dist')

    manifest_path = os.path.join(root, 'manifest.json')
    with open(manifest_path, encoding='utf-8') as f:
        text = f.read()
    manifest = json.loads(text)
    version = args.version or manifest['version']
    if not VERSION_RE.match(version):
        print(f'::error::版本号必须为 X.Y.Z 形式，收到：{version}', file=sys.stderr)
        return 1

    # 注入版本号（保留 manifest.json 原有格式）
    manifest_text = re.sub(r'("version"\s*:\s*")[^"]*(")', lambda m: m.group(1) + version + m.group(2), text, count=1)
    os.makedirs(out_dir, exist_ok=True)
    out = os.path.join(out_dir, f'genius-battery-extension-v{version}.zip')

    entries = ['manifest.json', 'background.js']
    for d in ('src', 'popup', 'options', 'icons'):
        for dirpath, _, filenames in os.walk(os.path.join(root, d)):
            for name in sorted(filenames):
                entries.append(os.path.relpath(os.path.join(dirpath, name), root).replace(os.sep, '/'))

    with zipfile.ZipFile(out, 'w', zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
        for rel in sorted(set(entries)):
            if rel == 'manifest.json':
                zf.writestr(rel, manifest_text)
            else:
                zf.write(os.path.join(root, rel), rel)

    print('packed', out)
    return 0


if __name__ == '__main__':
    sys.exit(main())
