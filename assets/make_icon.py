# App icon: the blond quiff colour (#ffc629) as a rounded tile with partition bars.
from PIL import Image, ImageDraw
def tile(s):
    im = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    r = max(2, s // 5)
    d.rounded_rectangle([0, 0, s - 1, s - 1], radius=r, fill=(255, 198, 41, 255))
    ink = (28, 28, 30, 255)
    m = s * 0.2; w = s - 2 * m; h = max(1, round(s * 0.11)); g = max(1, round(s * 0.06))
    rows = [(0.27, [(0, .55), (.62, 1)]), (0.45, [(0, 1)]), (0.63, [(0, .3), (.38, 1)])]
    for y, segs in rows:
        yy = s * y
        for a, b in segs:
            d.rounded_rectangle([m + w * a, yy, m + w * b - (0 if b == 1 else 0), yy + h], radius=max(0, h // 3), fill=ink)
    return im
sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
big = tile(256)
big.save("assets/app.ico", sizes=[(s, s) for s in sizes], append_images=[tile(s) for s in sizes])
big.save("assets/app-256.png")
