"""按基准图（青绿渐变 + 电池波形）的矢量几何生成全套应用图标。

基准图归一化为 1000×1000 画布（圆角方块铺满画布），几何常量从 2048 基准图测量而来：
- 圆角方形底 + 对角渐变（左上青绿 → 右下蓝）
- 电池外框（圆角矩形描边）+ 左侧正极凸块
- 内部波形折线 + 右端实心圆点

渲染（保证小尺寸清晰、边缘无锯齿）：
- 所有尺寸由同一份矢量几何在超采样画布上绘制硬边 mask，再按精确面积平均（box）下采样得到覆盖率
  —— 边缘只有平滑的覆盖率过渡，没有 LANCZOS 振铃与半透明雾边
- 颜色直接在目标分辨率合成：圆角底覆盖率 → alpha，白色图形覆盖率按比例混合到渐变色上
- 小尺寸（≤48px）对线宽做光学补偿：线宽取分级表值（随尺寸单调递增，64px 起回到比例值），
  不随尺寸等比变细，形状与大尺寸完全一致
- ICO 含 11 帧（16/20/24/30/32/36/40/48/64/128/256），覆盖 100%–200% DPI 缩放下 Windows
  任务栏按钮（24/30/36/48px）、托盘（16/20px）的精确像素尺寸，避免系统缩放取帧导致发糊

输出：
  extension/icons/icon16.png icon32.png icon48.png icon128.png
  tray/installer/icon.ico（11 帧）
  scripts/icon.svg（基准矢量源）

用法：python scripts/gen_icons.py
"""
import io
import os
import struct

import numpy as np
from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

# ---- 几何（1000×1000 坐标系，方块占满画布） ----
CORNER_R = 156.0
# 电池外框（外轮廓）
OUT_X0, OUT_Y0, OUT_X1, OUT_Y1 = 157.0, 277.0, 902.0, 692.0
OUT_R = 63.0
OUT_STROKE = 30.3
# 正极块
POS_X0, POS_Y0, POS_X1, POS_Y1 = 95.0, 407.0, 188.0, 561.0
POS_R = 18.0
# 波形中心线（水平 → 谷 → 峰 → 谷 → 圆点）
WAVE_PTS = [(210.0, 451.0), (287.0, 451.0), (425.0, 597.0),
            (538.0, 429.0), (634.0, 510.0), (761.0, 476.0)]
WAVE_STROKE = 21.5
DOT_X, DOT_Y, DOT_R = 761.0, 476.0, 38.0

# 小尺寸线宽分级（物理 px：外框、波形、圆点半径）
# 单调递增，48px 后与 64px 的比例值（1.94 / 1.38 / 2.43）平滑衔接
SMALL_LW = {
    16: (1.20, 1.00, 1.50),
    20: (1.45, 1.15, 1.75),
    24: (1.70, 1.28, 2.00),
    30: (1.85, 1.36, 2.20),
    32: (1.90, 1.36, 2.25),
    36: (1.92, 1.37, 2.30),
    40: (1.93, 1.37, 2.35),
    48: (1.94, 1.38, 2.43),
}

# 渐变：对角 3-stop（左上青绿 → 中间青蓝 → 右下蓝）
GRAD_STOPS = [(0.0, (67, 215, 165)), (0.5, (36, 172, 181)), (1.0, (15, 127, 213))]

ICO_SIZES = [16, 20, 24, 30, 32, 36, 40, 48, 64, 128, 256]
PNG_SIZES = [16, 32, 48, 128]


def _supersample(size):
    """超采样倍数：小尺寸 16x 兜住细节，大尺寸足够抗锯齿即可（控制内存）"""
    if size <= 64:
        return 16
    if size <= 128:
        return 8
    return 6


def _grad_rgb(t):
    """向量化渐变插值：t 为 0..1 数组，返回 (..., 3) float32"""
    stops = np.array([s[0] for s in GRAD_STOPS], dtype=np.float32)
    cols = np.array([s[1] for s in GRAD_STOPS], dtype=np.float32) / 255.0
    out = np.empty(t.shape + (3,), dtype=np.float32)
    for c in range(3):
        out[..., c] = np.interp(t, stops, cols[:, c])
    return out


def _coverage(mask_img, size, ss):
    """超采样硬边 mask → 目标像素覆盖率 0..1（精确面积平均）"""
    a = np.asarray(mask_img, dtype=np.float32) / 255.0
    return a.reshape(size, ss, size, ss).mean(axis=(1, 3))


def render(size):
    """按目标像素尺寸栅格化矢量图标（返回 RGBA Image）。"""
    ss = _supersample(size)
    w = size * ss
    k = w / 1000.0
    if size in SMALL_LW:
        outer_lw, wave_lw, dot_r = (v * ss for v in SMALL_LW[size])
    else:
        outer_lw, wave_lw, dot_r = OUT_STROKE * k, WAVE_STROKE * k, DOT_R * k

    def new_mask():
        m = Image.new('L', (w, w), 0)
        return m, ImageDraw.Draw(m)

    # 1) 圆角方形底覆盖率
    m, d = new_mask()
    d.rounded_rectangle((0, 0, w - 1, w - 1), radius=CORNER_R * k, fill=255)
    bg_cov = _coverage(m, size, ss)

    # 2) 白色图形覆盖率（正极 + 电池外框 + 波形 + 圆点）
    white = Image.new('L', (w, w), 0)
    d = ImageDraw.Draw(white)
    d.rounded_rectangle((POS_X0 * k, POS_Y0 * k, POS_X1 * k, POS_Y1 * k), radius=POS_R * k, fill=255)

    # 电池外框：外轮廓圆角矩形 - 内轮廓，得到均匀描边
    outer, do = new_mask()
    do.rounded_rectangle((OUT_X0 * k, OUT_Y0 * k, OUT_X1 * k, OUT_Y1 * k), radius=OUT_R * k, fill=255)
    inner, di = new_mask()
    di.rounded_rectangle(
        (OUT_X0 * k + outer_lw, OUT_Y0 * k + outer_lw, OUT_X1 * k - outer_lw, OUT_Y1 * k - outer_lw),
        radius=max(0.01, OUT_R * k - outer_lw), fill=255)
    frame = np.where(np.asarray(inner) > 0, 0, np.asarray(outer)).astype(np.uint8)
    white.paste(255, (0, 0), Image.fromarray(frame, 'L'))

    # 波形折线（圆头端点 + 圆角拐点）与末端圆点
    pts = [(x * k, y * k) for x, y in WAVE_PTS]
    lw = max(1, int(round(wave_lw)))
    d.line(pts, fill=255, width=lw, joint='curve')
    r = lw / 2.0
    for x, y in pts:
        d.ellipse((x - r, y - r, x + r, y + r), fill=255)
    cx, cy = DOT_X * k, DOT_Y * k
    d.ellipse((cx - dot_r, cy - dot_r, cx + dot_r, cy + dot_r), fill=255)
    white_cov = _coverage(white, size, ss)

    # 3) 目标分辨率合成：渐变底 + 白色按覆盖率混合；alpha = 圆角底覆盖率
    ys, xs = np.mgrid[0:size, 0:size].astype(np.float32)
    t = ((xs + 0.5) + (ys + 0.5)) / (2.0 * size)
    rgb = _grad_rgb(t) * (1.0 - white_cov[..., None]) + white_cov[..., None]
    out = np.zeros((size, size, 4), dtype=np.uint8)
    out[..., :3] = np.clip(np.round(rgb * 255.0), 0, 255).astype(np.uint8)
    out[..., 3] = np.clip(np.round(bg_cov * 255.0), 0, 255).astype(np.uint8)
    return Image.fromarray(out, 'RGBA')


def build_svg():
    """基准矢量源（viewBox 0 0 1000 1000，大尺寸比例线宽）。"""
    pcx = (OUT_X0 + OUT_X1) / 2.0
    pcy = (OUT_Y0 + OUT_Y1) / 2.0
    rw = (OUT_X1 - OUT_X0) - OUT_STROKE
    rh = (OUT_Y1 - OUT_Y0) - OUT_STROKE
    rx = OUT_R - OUT_STROKE / 2.0
    stops = '\n'.join(
        f'      <stop offset="{int(round(t * 100))}%" stop-color="#{r:02X}{g:02X}{b:02X}"/>'
        for t, (r, g, b) in GRAD_STOPS)
    pts = ' '.join(f'{x:g},{y:g}' for x, y in WAVE_PTS)
    return f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1000 1000" width="1024" height="1024">
  <defs>
    <linearGradient id="bg" x1="0" y1="0" x2="1" y2="1">
{stops}
    </linearGradient>
  </defs>
  <rect width="1000" height="1000" rx="{CORNER_R:g}" fill="url(#bg)"/>
  <rect x="{POS_X0:g}" y="{POS_Y0:g}" width="{POS_X1 - POS_X0:g}" height="{POS_Y1 - POS_Y0:g}" rx="{POS_R:g}" fill="#fff"/>
  <rect x="{pcx - rw / 2:g}" y="{pcy - rh / 2:g}" width="{rw:g}" height="{rh:g}" rx="{rx:g}"
        fill="none" stroke="#fff" stroke-width="{OUT_STROKE:g}"/>
  <polyline points="{pts}" fill="none" stroke="#fff" stroke-width="{WAVE_STROKE:g}"
            stroke-linecap="round" stroke-linejoin="round"/>
  <circle cx="{DOT_X:g}" cy="{DOT_Y:g}" r="{DOT_R:g}" fill="#fff"/>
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
