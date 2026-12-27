"""Build the Harness Overlay application icon using Pillow only."""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter
import math

HERE = Path(__file__).resolve().parent
S = 1024
img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
# Diagonal navy gradient on a rounded tile.
grad = Image.new("RGBA", (S, S))
pix = grad.load()
for y in range(S):
    for x in range(S):
        t = max(0.0, min(1.0, (x * 0.35 + y * 0.65) / S))
        r = int(28 + (10 - 28) * t)
        g = int(65 + (26 - 65) * t)
        b = int(99 + (48 - 99) * t)
        pix[x, y] = (r, g, b, 255)
mask = Image.new("L", (S, S), 0)
ImageDraw.Draw(mask).rounded_rectangle((34, 34, S - 34, S - 34), radius=232, fill=255)
img.paste(grad, (0, 0), mask)
d = ImageDraw.Draw(img)
d.rounded_rectangle((56, 56, S - 56, S - 56), radius=212, outline=(122, 224, 255, 150), width=18)

# Soft glow behind the arrow.
glow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
gd = ImageDraw.Draw(glow)
gd.line((365, 490, 722, 748), fill=(100, 217, 255, 175), width=104)
gd.ellipse((346, 471, 384, 509), fill=(100, 217, 255, 175))
glow = glow.filter(ImageFilter.GaussianBlur(42))
img.alpha_composite(glow)

# Speech bubble.
bubble_box = (166, 180, 696, 484)
shadow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
ImageDraw.Draw(shadow).rounded_rectangle((bubble_box[0], bubble_box[1] + 20, bubble_box[2], bubble_box[3] + 20), radius=88, fill=(0, 7, 18, 130))
img.alpha_composite(shadow.filter(ImageFilter.GaussianBlur(24)))
d = ImageDraw.Draw(img)
d.rounded_rectangle(bubble_box, radius=88, fill=(248, 250, 252, 255))
# Little speech tail.
d.ellipse((226, 434, 308, 518), fill=(248, 250, 252, 255))
# Three navy "text" strokes in the bubble.
for i, (x0, x1) in enumerate([(260, 588), (260, 500), (260, 430)]):
    y = 258 + i * 62
    d.rounded_rectangle((x0, y, x1, y + 28), radius=14, fill=(22, 47, 73, 255))

# Cyan pointer shaft with rounded caps.
def thick_line(draw, p0, p1, width, fill):
    draw.line((p0, p1), fill=fill, width=width)
    r = width // 2
    for (x, y) in (p0, p1):
        draw.ellipse((x - r, y - r, x + r, y + r), fill=fill)

thick_line(d, (347, 481), (712, 755), 66, (112, 223, 255, 255))
# Gold arrowhead aimed at the lower-right corner.
gold = (255, 209, 102, 255)
d.polygon([(800, 812), (652, 789), (763, 690)], fill=gold)
# Slight extra point at tip for a crisp rounded silhouette.
d.ellipse((766, 778, 834, 846), fill=gold)

final = img.resize((256, 256), Image.Resampling.LANCZOS)
final.save(HERE / "icon.png")
final.save(HERE / "icon.ico", format="ICO", sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
print("icon.ico", (HERE / "icon.ico").stat().st_size, "icon.png", (HERE / "icon.png").stat().st_size)
