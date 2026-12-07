"""Draws assets/goblin.ico: a DECK plate (cut corner) holding a bone chevron and a phosphor cursor."""
from pathlib import Path
from PIL import Image, ImageDraw

BG, STROKE, INK, PHOS = (4, 7, 10, 255), (79, 106, 98, 255), (226, 233, 228, 255), (99, 247, 166, 255)


def draw(n: int) -> Image.Image:
    s = 4  # supersample
    N = n * s
    im = Image.new("RGBA", (N, N), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    m, cut = N * 0.04, N * 0.22
    plate = [(m + cut, m), (N - m, m), (N - m, N - m), (m, N - m), (m, m + cut)]
    d.polygon(plate, fill=BG)
    w = max(s, round(N * (0.05 if n <= 24 else 0.035)))
    d.line(plate + [plate[0]], fill=STROKE, width=w, joint="curve")
    # chevron
    lw = max(s * 2, round(N * 0.095))
    x0, y0 = N * 0.25, N * 0.33
    d.line([(x0, y0), (x0 + N * 0.20, N * 0.5), (x0, N - y0)], fill=INK, width=lw, joint="curve")
    # cursor block
    d.rectangle([N * 0.53, N * 0.60, N * 0.76, N * 0.60 + lw * 1.15], fill=PHOS)
    return im.resize((n, n), Image.LANCZOS)


if __name__ == "__main__":
    out = Path(__file__).resolve().parent.parent / "assets" / "goblin.ico"
    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    imgs = [draw(n) for n in sizes]
    imgs[-1].save(out, sizes=[(n, n) for n in sizes], append_images=imgs[:-1])
    imgs[-1].save(out.with_suffix(".png"))
    print(out)
