#!/usr/bin/env python3
"""Generate the Augur icon: a drawn crystal ball on a stand, with a sparkle.

Every other project in the monorepo has a hand drawn icon - ink outline, flat
fills, one recognisable object. This draws the Augur ball the same way so it
sits next to the scissors, the jacket, the duck and the icicles instead of
looking like a rendered gradient.

The art is a list of polygons in 128 unit space, rasterised at 4x with scanline
fills and averaged back down for anti aliasing. Pure standard library.

Usage:
  python3 make-icon.py [outdir]
"""
import math
import os
import struct
import zlib

CANVAS = 128
PAD = 6
SS = 4
SIZE = CANVAS * SS

INK = (32, 36, 42, 255)
GLASS = (203, 227, 243, 255)
SHADE = (126, 167, 214, 255)
WHITE = (252, 254, 255, 255)
STAND = (60, 96, 146, 255)
STAND_SHADE = (40, 66, 104, 255)
GOLD = (247, 200, 92, 255)


def circle(cx, cy, r, steps=128):
    return [
        (cx + r * math.cos(2 * math.pi * i / steps),
         cy + r * math.sin(2 * math.pi * i / steps))
        for i in range(steps)
    ]


def ellipse(cx, cy, rx, ry, rotation=0.0, steps=64):
    cosr, sinr = math.cos(rotation), math.sin(rotation)
    return [
        (cx + rx * math.cos(a) * cosr - ry * math.sin(a) * sinr,
         cy + rx * math.cos(a) * sinr + ry * math.sin(a) * cosr)
        for a in (2 * math.pi * i / steps for i in range(steps))
    ]


def star(cx, cy, arm, waist):
    """A four point sparkle pointing north, east, south and west."""
    return [
        (cx, cy - arm),
        (cx + waist, cy - waist),
        (cx + arm, cy),
        (cx + waist, cy + waist),
        (cx, cy + arm),
        (cx - waist, cy + waist),
        (cx - arm, cy),
        (cx - waist, cy - waist),
    ]


def rounded(poly, corner, steps=6):
    """Cut the corners of a convex polygon with quarter circles."""
    n = len(poly)
    out = []
    for i in range(n):
        p = poly[i]
        prev = poly[i - 1]
        nxt = poly[(i + 1) % n]

        def unit(a, b):
            dx, dy = b[0] - a[0], b[1] - a[1]
            d = math.hypot(dx, dy) or 1.0
            return dx / d, dy / d

        ux, uy = unit(p, prev)
        vx, vy = unit(p, nxt)
        a = (p[0] + ux * corner, p[1] + uy * corner)
        b = (p[0] + vx * corner, p[1] + vy * corner)
        out.append(a)
        ang1 = math.atan2(a[1] - p[1], a[0] - p[0])
        ang2 = math.atan2(b[1] - p[1], b[0] - p[0])
        if ang2 < ang1:
            ang2 += 2 * math.pi
        for s in range(1, steps):
            ang = ang1 + (ang2 - ang1) * s / steps
            out.append((p[0] + corner * math.cos(ang), p[1] + corner * math.sin(ang)))
    return out


def fit(shapes):
    """Scale and centre the art the way scripts/normalise-icons.py would.

    The monorepo icons all sit in the same box: trimmed, longest side 116px,
    centred on a 128px canvas with 6px of padding. Doing it on the geometry
    keeps the outlines crisp instead of resampling a raster.
    """
    xs = [p[0] for polys, _ in shapes for poly in polys for p in poly]
    ys = [p[1] for polys, _ in shapes for poly in polys for p in poly]
    minx, maxx, miny, maxy = min(xs), max(xs), min(ys), max(ys)
    scale = (CANVAS - 2 * PAD) / max(maxx - minx, maxy - miny)
    dx = (CANVAS - (maxx - minx) * scale) / 2 - minx * scale
    dy = (CANVAS - (maxy - miny) * scale) / 2 - miny * scale
    return [
        ([[ (x * scale + dx, y * scale + dy) for x, y in poly] for poly in polys], colour)
        for polys, colour in shapes
    ]


def scanline_mask(polys):
    """Even-odd mask of the union of the polygons, at raster resolution."""
    mask = bytearray(SIZE * SIZE)
    for row in range(SIZE):
        y = (row + 0.5) / SS
        xs = []
        for poly in polys:
            n = len(poly)
            for i in range(n):
                x1, y1 = poly[i]
                x2, y2 = poly[(i + 1) % n]
                if (y1 > y) != (y2 > y):
                    t = (y - y1) / (y2 - y1)
                    xs.append(x1 + t * (x2 - x1))
        if not xs:
            continue
        xs.sort()
        base = row * SIZE
        for i in range(0, len(xs) - 1, 2):
            x0 = max(0, int(round(xs[i] * SS)))
            x1 = min(SIZE, int(round(xs[i + 1] * SS)))
            for x in range(x0, x1):
                mask[base + x] = 1
    return mask


def composite(shapes):
    """Paint each (polygons, colour) in order onto a transparent canvas."""
    canvas = bytearray(SIZE * SIZE * 4)
    for polys, colour in shapes:
        mask = scanline_mask(polys)
        packed = bytes(colour)
        for i, covered in enumerate(mask):
            if covered:
                canvas[i * 4:i * 4 + 4] = packed
    return canvas


def downsample(canvas, out_size):
    """Average the supersampled canvas down to out_size pixels.

    When out_size divides the canvas evenly the blocks line up and the plain
    block average is exact. 48 does not divide 512, so the ICO frames use the
    splat version, which keeps the art centred instead of cropping the last
    eighth of it.
    """
    if SIZE % out_size == 0:
        return block_average(canvas, out_size)
    return area_average(canvas, out_size)


def block_average(canvas, out_size):
    step = SIZE // out_size
    raw = bytearray()
    for y in range(out_size):
        for x in range(out_size):
            r = g = b = a = 0
            for dy in range(step):
                for dx in range(step):
                    i = ((y * step + dy) * SIZE + x * step + dx) * 4
                    r += canvas[i]
                    g += canvas[i + 1]
                    b += canvas[i + 2]
                    a += canvas[i + 3]
            n = step * step
            alpha = a / n
            if alpha <= 0:
                raw.extend(b"\x00\x00\x00\x00")
            else:
                raw.extend(bytes((
                    min(255, int(r / n / (alpha / 255.0))),
                    min(255, int(g / n / (alpha / 255.0))),
                    min(255, int(b / n / (alpha / 255.0))),
                    int(round(alpha)),
                )))
    return bytes(raw)


def area_average(canvas, out_size):
    """Splat every source pixel across the cells it overlaps."""
    acc = [0.0] * (out_size * out_size * 4)
    for sy in range(SIZE):
        y0, y1 = sy * out_size / SIZE, (sy + 1) * out_size / SIZE
        for sx in range(SIZE):
            x0, x1 = sx * out_size / SIZE, (sx + 1) * out_size / SIZE
            i = (sy * SIZE + sx) * 4
            r, g, b, a = canvas[i], canvas[i + 1], canvas[i + 2], canvas[i + 3]
            if a == 0:
                continue
            for oy in range(int(y0), min(out_size, int(y1) + (1 if y1 > int(y1) else 0))):
                wy = min(y1, oy + 1) - max(y0, oy)
                if wy <= 0:
                    continue
                for ox in range(int(x0), min(out_size, int(x1) + (1 if x1 > int(x1) else 0))):
                    wx = min(x1, ox + 1) - max(x0, ox)
                    if wx <= 0:
                        continue
                    weight = wx * wy * a
                    j = (oy * out_size + ox) * 4
                    acc[j] += r * weight
                    acc[j + 1] += g * weight
                    acc[j + 2] += b * weight
                    acc[j + 3] += weight
    raw = bytearray()
    for i in range(0, len(acc), 4):
        alpha = acc[i + 3]
        if alpha <= 0:
            raw.extend(b"\x00\x00\x00\x00")
        else:
            raw.extend(bytes((
                min(255, round(acc[i] / alpha)),
                min(255, round(acc[i + 1] / alpha)),
                min(255, round(acc[i + 2] / alpha)),
                min(255, round(alpha)),
            )))
    return bytes(raw)


def write_png(path, size, raw):
    def chunk(tag, data):
        crc = zlib.crc32(tag + data) & 0xFFFFFFFF
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", crc)

    ihdr = struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)
    filtered = bytearray()
    for y in range(size):
        filtered.append(0)  # every scanline is unfiltered
        filtered.extend(raw[y * size * 4:(y + 1) * size * 4])
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n")
        f.write(chunk(b"IHDR", ihdr))
        f.write(chunk(b"IDAT", zlib.compress(bytes(filtered), 9)))
        f.write(chunk(b"IEND", b""))


def bmp_entry(size, raw):
    """Turn RGBA scanlines into a DIB, the format the other favicons in the repo use.

    The image is stored bottom up as BGRA, followed by the one bit per pixel AND
    mask that every Windows icon needs.
    """
    header = struct.pack("<IiiHHIIiiII", 40, size, size * 2, 1, 32, 0, 0, 0, 0, 0, 0)
    pixels = bytearray()
    for y in range(size - 1, -1, -1):
        for x in range(size):
            r, g, b, a = raw[y * size * 4 + x * 4:y * size * 4 + x * 4 + 4]
            pixels.extend(bytes((b, g, r, a)))
    mask_bytes = ((size + 31) // 32) * 4  # mask rows are DWORD aligned
    mask = bytearray(mask_bytes * size)
    for y in range(size):
        for x in range(size):
            if raw[y * size * 4 + x * 4 + 3] == 0:
                mask[y * mask_bytes + x // 8] |= 1 << (7 - x % 8)
    return header + bytes(pixels) + bytes(mask)


def write_ico(path, sizes, raws):
    """A multi size ICO, one DIB per size."""
    entries = b""
    offset = 6 + 16 * len(sizes)
    for size, raw in zip(sizes, raws):
        image = bmp_entry(size, raw)
        # ICONDIRENTRY is width byte, height byte, colour count byte, reserved
        # byte, planes WORD, bit count WORD, size DWORD, offset DWORD. Packing
        # the size as a WORD writes a zero in the height byte, which reads as
        # 256 and makes browsers discard the icon.
        entries += struct.pack("<BBBBHHII", size, size, 0, 0, 1, 32, len(image), offset)
        offset += len(image)
    with open(path, "wb") as f:
        f.write(struct.pack("<HHH", 0, 1, len(sizes)) + entries + b"".join(
            bmp_entry(size, raw) for size, raw in zip(sizes, raws)
        ))


def art():
    cx, cy, r = 52, 50, 38
    ink = 4

    shapes = []

    # The stand, drawn first so the ball rests in front of it.
    stand = rounded([(30, 88), (74, 88), (86, 102), (84, 116), (20, 116), (18, 102)], 5)
    shapes.append(([stand], INK))
    shapes.append(([rounded([(33, 92), (71, 92), (82, 102), (80, 112), (24, 112), (22, 102)], 4)], STAND))
    shapes.append(([rounded([(33, 92), (52, 92), (50, 112), (24, 112), (22, 102)], 4)], STAND_SHADE))

    # The sparkle, clear of the glass at the top right.
    shapes.append(([star(108, 28, 16, 6.0)], INK))
    shapes.append(([star(108, 28, 12.0, 4.2)], GOLD))
    shapes.append(([star(108, 28, 6.0, 2.2)], WHITE))

    # The ball.
    shapes.append(([circle(cx, cy, r)], INK))
    shapes.append(([circle(cx, cy, r - ink)], GLASS))

    # Glass shading: the lower left of the sphere is the deep part.
    shapes.append(([circle(cx - 7, cy + 7, r - ink - 6)], SHADE))
    shapes.append(([circle(cx + 4, cy - 4, r - ink - 12)], GLASS))

    # The highlight caught in the upper right of the glass.
    shapes.append(([ellipse(cx + 12, cy - 14, 10, 4.5, -0.62)], WHITE))

    # A sparkle inside the glass, the thing the augur is seeing.
    shapes.append(([star(cx - 12, cy + 10, 7, 2.3)], WHITE))

    return shapes


def main():
    canvas = composite(fit(art()))

    write_png("augur-icon.png", 128, downsample(canvas, 128))
    write_png("augur-icon-small.png", 64, downsample(canvas, 64))
    write_ico(
        "Augur.Docs/images/favicon.ico",
        (16, 32, 48),
        [downsample(canvas, size) for size in (16, 32, 48)],
    )
    print("wrote augur-icon.png, augur-icon-small.png and Augur.Docs/images/favicon.ico")


if __name__ == "__main__":
    main()
