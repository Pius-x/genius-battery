"""从开口圆环和脉冲折线生成应用图标。运行 python scripts/gen_icons.py。"""
import io
import math
import os
import struct

from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ICO_SIZES = [16, 20, 24, 30, 32, 36, 40, 48, 64, 128, 256]
PNG_SIZES = [16, 32, 48, 128]
MINT = '#50E3AC'
RADIUS = 9.75
STROKE = 2.1
WAVE = [(21.75, 12), (17, 12), (14.6, 16.5), (11.5, 7.6), (9.3, 12), (6.4, 12)]


def render(size):
    """按目标尺寸超采样，补偿托盘小图的线宽。"""
    width = max(512, size * 6)
    scale = width / 24
    canvas = Image.new('RGBA', (width, width))
    draw = ImageDraw.Draw(canvas)
    weight = round(max(STROKE, 36 / size) * scale)
    arc = [(12 + RADIUS * math.cos(math.radians(angle)),
            12 + RADIUS * math.sin(math.radians(angle))) for angle in range(322)]
    for path in (arc, WAVE):
        points = [(round(horizontal * scale), round(vertical * scale)) for horizontal, vertical in path]
        draw.line(points, fill=MINT, width=weight, joint='curve')
        radius = weight / 2
        for horizontal, vertical in (points if path is WAVE else [points[0], points[-1]]):
            draw.ellipse((horizontal-radius, vertical-radius, horizontal+radius, vertical+radius), fill=MINT)
    return canvas.resize((size, size), Image.Resampling.BOX)


def build_svg():
    """与位图共用同一份几何和配色。"""
    pulse = ' '.join(f'{horizontal:g},{vertical:g}' for horizontal, vertical in WAVE[1:])
    return f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" width="1024" height="1024">
  <g fill="none" stroke="{MINT}" stroke-width="{STROKE}" stroke-linecap="round" stroke-linejoin="round">
    <path d="M19.6 5.9A{RADIUS} {RADIUS} 0 1 0 21.75 12L{pulse}"/>
  </g>
</svg>
'''


def write_ico(path, frames):
    """写多尺寸 PNG 压缩 ICO（frames: [(size, PIL Image), ...]）。"""
    blobs = []
    for size, im in frames:
        buf = io.BytesIO()
        im.save(buf, format='PNG')
        blobs.append((size, buf.getvalue()))
    out = bytearray(struct.pack('<HHH', 0, 1, len(blobs)))
    offset = 6 + 16 * len(blobs)
    for size, data in blobs:
        w = 0 if size >= 256 else size
        out += struct.pack('<BBBBHHII', w, w, 0, 0, 1, 32, len(data), offset)
        offset += len(data)
    for _, data in blobs:
        out += data
    with open(path, 'wb') as f:
        f.write(out)


def main():
    icons_dir = os.path.join(ROOT, 'extension', 'icons')
    os.makedirs(icons_dir, exist_ok=True)

    cache = {}

    def icon(size):
        if size not in cache:
            cache[size] = render(size)
        return cache[size]

    for size in PNG_SIZES:
        icon(size).save(os.path.join(icons_dir, f'icon{size}.png'))

    write_ico(os.path.join(ROOT, 'tray', 'installer', 'icon.ico'),
              [(s, icon(s)) for s in ICO_SIZES])

    with open(os.path.join(ROOT, 'scripts', 'icon.svg'), 'w', encoding='utf-8', newline='\n') as f:
        f.write(build_svg())

    print('icons generated: extension/icons/icon{16,32,48,128}.png, '
          'tray/installer/icon.ico (' + '/'.join(str(s) for s in ICO_SIZES) + '), scripts/icon.svg')


if __name__ == '__main__':
    main()
