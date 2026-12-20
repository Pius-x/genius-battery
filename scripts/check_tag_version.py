#!/usr/bin/env python3
"""校验发布 tag：必须为 vMAJOR.MINOR.PATCH 形式，且严格大于仓库已有版本 tag。"""
import re
import subprocess
import sys

TAG_RE = re.compile(r'^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')


def main():
    if len(sys.argv) != 2:
        print('用法: check_tag_version.py <tag>', file=sys.stderr)
        return 2

    tag = sys.argv[1]
    m = TAG_RE.match(tag)
    if not m:
        print(f'::error::tag 必须为 vMAJOR.MINOR.PATCH 形式（如 v0.3.0），收到：{tag}')
        return 1

    current = tuple(int(x) for x in m.groups())
    out = subprocess.run(['git', 'tag', '--list', 'v*'], capture_output=True, text=True, check=True).stdout
    previous = []
    for t in out.splitlines():
        mm = TAG_RE.match(t)
        if mm and t != tag:
            previous.append((tuple(int(x) for x in mm.groups()), t))

    if previous:
        latest = max(previous)
        if current <= latest[0]:
            print(f'::error::tag {tag} 必须大于已有最新版本 {latest[1]}')
            return 1
        print(f'latest={latest[1]}')

    print(f'version={tag[1:]}')
    return 0


if __name__ == '__main__':
    sys.exit(main())
