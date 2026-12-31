#!/usr/bin/env python3
"""Generate the SunDrive app icon: assets/icon.png (1024) + assets/app.ico
(multi-size 16/32/48/64/128/256). Pure Python + Pillow.

Design: iOS-style rounded-square, system-blue (#007AFF) to cyan (#32ADE6)
diagonal gradient, white cloud with an orange sun peeking out top-right
and a blue up-arrow in the cloud (upload / drive). No text.
"""
import math
import os

from PIL import Image, ImageDraw

S = 2048  # supersample, downscaled to 1024 for smooth edges
BLUE = (0, 122, 255)
CYAN = (50, 173, 230)
ORANGE = (255, 149, 0)
YELLOW = (255, 204, 0)
WHITE = (255, 255, 255, 255)


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3))


def gradient(size):
    img = Image.new("RGB", (size, size))
    px = img.load()
    for y in range(size):
        for x in range(0, size, 4):  # step 4 then resize-smooth below
            t = (x + y) / (2 * size)
            c = lerp(BLUE, CYAN, t)
            for dx in range(4):
                if x + dx < size:
                    px[x + dx, y] = c
    return img.resize((size, size), Image.BILINEAR)


def main():
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    assets = os.path.join(root, "assets")
    os.makedirs(assets, exist_ok=True)

    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    # rounded-square gradient background (iOS squircle-ish, radius ~22%)
    bg = gradient(S).convert("RGBA")
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, S - 1, S - 1], radius=int(S * 0.225), fill=255)
    img.paste(bg, (0, 0), mask)
    d = ImageDraw.Draw(img)

    # --- sun: orange disc top-right with short rays, behind the cloud ---
    cx, cy, r = int(S * 0.685), int(S * 0.335), int(S * 0.145)
    for i in range(8):
        ang = math.radians(i * 45 + 12)
        x1, y1 = cx + math.cos(ang) * r * 1.28, cy + math.sin(ang) * r * 1.28
        x2, y2 = cx + math.cos(ang) * r * 1.62, cy + math.sin(ang) * r * 1.62
        d.line([x1, y1, x2, y2], fill=ORANGE + (255,), width=int(S * 0.045))
    d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=ORANGE + (255,))
    r2 = int(r * 0.72)
    d.ellipse([cx - r2, cy - r2, cx + r2, cy + r2], fill=YELLOW + (255,))

    # --- cloud: white, flat bottom, overlapping circles clipped to a
    # rounded-bottom silhouette so the base is clean ---
    from PIL import ImageChops, ImageFilter
    base_y = int(S * 0.735)
    cloud = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    cd = ImageDraw.Draw(cloud)
    circles = [  # (cx, cy, r) as fractions of S
        (0.335, 0.625, 0.135),
        (0.470, 0.545, 0.185),
        (0.625, 0.600, 0.150),
        (0.730, 0.660, 0.105),
    ]
    for fx, fy, fr in circles:
        x, y, rr = int(S * fx), int(S * fy), int(S * fr)
        cd.ellipse([x - rr, y - rr, x + rr, y + rr], fill=WHITE)
    cd.rounded_rectangle([int(S * 0.205), int(S * 0.605), int(S * 0.83), base_y],
                         radius=int(S * 0.065), fill=WHITE)
    clip = Image.new("L", (S, S), 0)
    ImageDraw.Draw(clip).rectangle([0, 0, S, base_y], fill=255)
    cloud.putalpha(ImageChops.darker(cloud.getchannel("A"), clip))
    # soft shadow under cloud
    shadow = Image.new("RGBA", (S, S), (0, 40, 110, 0))
    shadow.putalpha(cloud.getchannel("A").point(lambda a: a * 90 // 255))
    shadow = shadow.filter(ImageFilter.GaussianBlur(int(S * 0.012)))
    img.alpha_composite(shadow, (0, int(S * 0.018)))
    img.alpha_composite(cloud)
    d = ImageDraw.Draw(img)

    # --- up arrow in cloud (system blue) ---
    ax, top, bot = int(S * 0.515), int(S * 0.565), int(S * 0.695)
    aw = int(S * 0.052)  # shaft half-width
    head_w, head_h = int(S * 0.105), int(S * 0.095)
    d.polygon([(ax - head_w, top + head_h), (ax + head_w, top + head_h), (ax, top)],
              fill=BLUE + (255,))
    d.rectangle([ax - aw, top + head_h - 2, ax + aw, bot], fill=BLUE + (255,))

    icon = img.resize((1024, 1024), Image.LANCZOS)
    png_path = os.path.join(assets, "icon.png")
    ico_path = os.path.join(assets, "app.ico")
    icon.save(png_path)
    icon.save(ico_path, format="ICO",
              sizes=[(16, 16), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
    print(f"wrote {png_path} ({os.path.getsize(png_path)} bytes)")
    print(f"wrote {ico_path} ({os.path.getsize(ico_path)} bytes)")


if __name__ == "__main__":
    main()
