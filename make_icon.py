import math
from PIL import Image, ImageDraw, ImageFilter

SIZE = 1024

def lerp(a, b, t):
    return int(round(a + (b - a) * t))

def draw_icon():
    # 1. Background obsidian metallic gradient
    base = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    grad = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 255))
    px = grad.load()
    for y in range(SIZE):
        ty = y / (SIZE - 1)
        for x in range(SIZE):
            tx = x / (SIZE - 1)
            t = 0.65 * ty + 0.35 * tx
            r = lerp(34, 13, t)
            g = lerp(43, 17, t)
            b = lerp(54, 23, t)
            px[x, y] = (r, g, b, 255)

    # Soft radial emerald glow behind monitor
    glow = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    gdraw = ImageDraw.Draw(glow)
    gdraw.ellipse((210, 190, 814, 740), fill=(118, 185, 0, 105))
    glow = glow.filter(ImageFilter.GaussianBlur(radius=110))
    grad = Image.alpha_composite(grad, glow)

    # Subtle top specular sheen
    sheen = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    sdraw = ImageDraw.Draw(sheen)
    sdraw.ellipse((-120, -280, SIZE + 120, 420), fill=(255, 255, 255, 20))
    sheen = sheen.filter(ImageFilter.GaussianBlur(radius=40))
    grad = Image.alpha_composite(grad, sheen)

    # Mask into crisp Windows 11 / macOS style rounded square
    margin = 52
    radius = 228
    mask = Image.new("L", (SIZE, SIZE), 0)
    mdraw = ImageDraw.Draw(mask)
    mdraw.rounded_rectangle((margin, margin, SIZE - margin, SIZE - margin), radius=radius, fill=255)

    # Drop shadow behind squircle
    shadow = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    shdraw = ImageDraw.Draw(shadow)
    shdraw.rounded_rectangle((margin, margin + 16, SIZE - margin, SIZE - margin + 16), radius=radius, fill=(0, 0, 0, 130))
    shadow = shadow.filter(ImageFilter.GaussianBlur(radius=24))
    base = Image.alpha_composite(base, shadow)

    # Apply mask to squircle body
    squircle = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    squircle.paste(grad, (0, 0), mask)
    base = Image.alpha_composite(base, squircle)

    # Crisp subtle border ring (emerald-tinted metallic rim)
    rim = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    rdraw = ImageDraw.Draw(rim)
    rdraw.rounded_rectangle(
        (margin + 6, margin + 6, SIZE - margin - 6, SIZE - margin - 6),
        radius=radius - 6,
        outline=(126, 204, 24, 150),
        width=12,
    )
    rdraw.rounded_rectangle(
        (margin + 18, margin + 18, SIZE - margin - 18, SIZE - margin - 18),
        radius=radius - 18,
        outline=(255, 255, 255, 26),
        width=4,
    )
    base = Image.alpha_composite(base, rim)

    # 2. Monitor emblem with glowing green outline + stand
    mon_l, mon_t, mon_r, mon_b = 186, 232, 838, 652
    mon_rad = 44

    # Soft green glow specifically around monitor frame
    mon_glow = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    mgdraw = ImageDraw.Draw(mon_glow)
    mgdraw.rounded_rectangle((mon_l, mon_t, mon_r, mon_b), radius=mon_rad, outline=(132, 224, 0, 180), width=42)
    mon_glow = mon_glow.filter(ImageFilter.GaussianBlur(radius=34))
    base = Image.alpha_composite(base, mon_glow)

    # Screen dark interior fill
    screen_layer = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    scdraw = ImageDraw.Draw(screen_layer)
    scdraw.rounded_rectangle((mon_l + 18, mon_t + 18, mon_r - 18, mon_b - 18), radius=mon_rad - 12, fill=(10, 15, 20, 235))
    # Subtle diagonal screen gloss
    scdraw.polygon([(mon_l + 24, mon_t + 24), (mon_l + 370, mon_t + 24), (mon_l + 190, mon_b - 24), (mon_l + 24, mon_b - 24)], fill=(255, 255, 255, 13))
    base = Image.alpha_composite(base, screen_layer)

    # Monitor outer bezel (bright vibrant NVIDIA emerald gradient)
    bezel_mask = Image.new("L", (SIZE, SIZE), 0)
    bmdraw = ImageDraw.Draw(bezel_mask)
    bmdraw.rounded_rectangle((mon_l, mon_t, mon_r, mon_b), radius=mon_rad, outline=255, width=36)
    # Stand stem + base included in same vibrant gradient mask
    bmdraw.rounded_rectangle((476, mon_b - 4, 548, 756), radius=12, fill=255)
    bmdraw.rounded_rectangle((344, 738, 680, 788), radius=25, fill=255)

    green_grad = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 255))
    gpx = green_grad.load()
    for y in range(SIZE):
        ty = max(0.0, min(1.0, (y - 220) / 570.0))
        r = lerp(164, 96, ty)
        g = lerp(244, 168, ty)
        b = lerp(36, 0, ty)
        for x in range(SIZE):
            gpx[x, y] = (r, g, b, 255)

    bezel = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    bezel.paste(green_grad, (0, 0), bezel_mask)
    base = Image.alpha_composite(base, bezel)

    # 3. Inside monitor: crisp resolution expand arrows (top-right & bottom-left) + corner brackets
    sym = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    sydraw = ImageDraw.Draw(sym)
    bright = (212, 255, 92, 255)
    mid = (146, 232, 28, 255)

    # Subtle framing brackets in top-left and bottom-right corners
    w_br = 22
    # Top-left bracket
    sydraw.line([(278, 356), (278, 304), (336, 304)], fill=mid, width=w_br, joint="curve")
    # Bottom-right bracket
    sydraw.line([(746, 528), (746, 580), (688, 580)], fill=mid, width=w_br, joint="curve")

    # Bold diagonal expand double-arrow (bottom-left <-> top-right)
    # Main diagonal shaft
    x1, y1 = 328, 558
    x2, y2 = 696, 326
    sydraw.line([(x1, y1), (x2, y2)], fill=bright, width=30)

    # Top-right arrowhead (sharp L-corner at (x2, y2))
    sydraw.line([(x2 - 96, y2 - 2), (x2 + 2, y2 - 2), (x2 + 2, y2 + 92)], fill=bright, width=30, joint="curve")
    # Round caps at tips
    for cx, cy in [(x2 - 96, y2 - 2), (x2 + 2, y2 + 92), (x2 + 2, y2 - 2)]:
        sydraw.ellipse((cx - 15, cy - 15, cx + 15, cy + 15), fill=bright)

    # Bottom-left arrowhead (sharp L-corner at (x1, y1))
    sydraw.line([(x1 + 96, y1 + 2), (x1 - 2, y1 + 2), (x1 - 2, y1 - 92)], fill=bright, width=30, joint="curve")
    for cx, cy in [(x1 + 96, y1 + 2), (x1 - 2, y1 - 92), (x1 - 2, y1 + 2)]:
        sydraw.ellipse((cx - 15, cy - 15, cx + 15, cy + 15), fill=bright)

    # Subtle glow on symbol
    sym_glow = sym.filter(ImageFilter.GaussianBlur(radius=16))
    base = Image.alpha_composite(base, sym_glow)
    base = Image.alpha_composite(base, sym)

    return base

if __name__ == "__main__":
    img = draw_icon()
    out_dir = r"d:\AIWorkSpace\agy\work\projects\NVCustomRes"
    preview_path = out_dir + r"\icon_preview.png"
    ico_path = out_dir + r"\app.ico"

    img.resize((512, 512), Image.Resampling.LANCZOS).save(preview_path, "PNG")
    img.save(
        ico_path,
        format="ICO",
        sizes=[(256, 256), (128, 128), (64, 64), (48, 48), (32, 32), (24, 24), (16, 16)],
    )
    print("Saved:", preview_path)
    print("Saved:", ico_path)
