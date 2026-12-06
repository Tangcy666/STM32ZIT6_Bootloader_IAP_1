#!/usr/bin/env python3
"""生成应用图标 app.ico。

设计：蓝底圆角方块 + 白色上传箭头 + 底部托盘线。
含义为"固件上传/更新"，在 16×16 下仍能辨认轮廓。

每个尺寸单独超采样绘制再缩小，避免整体缩放导致的边缘发虚。
重新生成：python tools/IapGui/make_icon.py
"""
from pathlib import Path

from PIL import Image, ImageDraw

# 与 Theme.xaml 的主色保持接近
TOP = (90, 160, 238)      # #5AA0EE
BOTTOM = (42, 108, 196)   # #2A6CC4
WHITE = (255, 255, 255, 255)

SS = 8                    # 超采样倍数
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]


def draw_icon(px: int) -> Image.Image:
    s = px * SS
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))

    # --- 圆角背景（垂直渐变）---
    grad = Image.new("RGBA", (1, s))
    for y in range(s):
        t = y / max(1, s - 1)
        grad.putpixel((0, y), (
            round(TOP[0] + (BOTTOM[0] - TOP[0]) * t),
            round(TOP[1] + (BOTTOM[1] - TOP[1]) * t),
            round(TOP[2] + (BOTTOM[2] - TOP[2]) * t),
            255,
        ))
    grad = grad.resize((s, s))

    mask = Image.new("L", (s, s), 0)
    radius = 0.18 if px <= 24 else 0.22      # 小尺寸减小圆角，留更多绘制空间
    ImageDraw.Draw(mask).rounded_rectangle(
        [0, 0, s - 1, s - 1], radius=int(s * radius), fill=255)
    img.paste(grad, (0, 0), mask)

    d = ImageDraw.Draw(img)

    # 尺寸相关的几何参数。
    # 16-24 px 时把箭头加粗、缩短，并把托盘下移，保证两者之间留有清晰间隙；
    # 否则缩到 16px 后箭头与托盘会粘连成一团。
    if px <= 24:
        shaft_k, shaft_top_k, shaft_bot_k = 0.22, 0.26, 0.54
        head_half_k, head_apex_k = 0.22, 0.10
        tray_k, tray_h_k = 0.76, 0.10
    else:
        shaft_k, shaft_top_k, shaft_bot_k = 0.15, 0.30, 0.60
        head_half_k, head_apex_k = 0.20, 0.13
        tray_k, tray_h_k = 0.72, 0.075

    # --- 上传箭头 ---
    shaft_w = s * shaft_k
    shaft_top = s * shaft_top_k
    shaft_bot = s * shaft_bot_k
    d.rectangle([s * 0.5 - shaft_w / 2, shaft_top,
                 s * 0.5 + shaft_w / 2, shaft_bot], fill=WHITE)

    # 箭头头部（三角）
    head_half = s * head_half_k
    head_apex = s * head_apex_k
    d.polygon(
        [(s * 0.5, head_apex),
         (s * 0.5 - head_half, shaft_top + s * 0.02),
         (s * 0.5 + head_half, shaft_top + s * 0.02)],
        fill=WHITE)

    # --- 底部托盘线 ---
    tray_h = s * tray_h_k
    tray_top = s * tray_k
    tray_l = s * 0.24
    tray_r = s * 0.76
    d.rounded_rectangle([tray_l, tray_top, tray_r, tray_top + tray_h],
                        radius=tray_h / 2, fill=WHITE)

    return img.resize((px, px), Image.LANCZOS)


def main() -> None:
    out = Path(__file__).with_name("app.ico")
    frames = [draw_icon(sz) for sz in SIZES]
    # 以最大尺寸为主，其余作为附加尺寸写入
    frames[-1].save(out, format="ICO", sizes=[(s, s) for s in SIZES],
                    append_images=frames[:-1])
    print(f"已生成 {out}（{len(SIZES)} 个尺寸：{', '.join(map(str, SIZES))}）")

    # 同时导出 PNG，便于在文档或商店页使用
    png = out.with_name("app-256.png")
    frames[-1].save(png)
    print(f"已导出 {png}")


if __name__ == "__main__":
    main()
