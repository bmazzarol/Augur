#!/usr/bin/env python3
"""Generate the Augur crystal-ball icon as PNG without any third-party libs.

Draws a sphere with a radial gradient, a specular highlight and a rim,
with a small sparkle above it. Rendered at 512x512, transparent outside.
"""
import math
import struct
import zlib


def clamp(v):
    return max(0, min(255, int(v)))


def sphere(size, scale=0.92):
    cx = cy = size / 2.0
    r = size / 2.0 * scale
    pixels = bytearray()

    for y in range(size):
        row = bytearray()
        for x in range(size):
            dx = x + 0.5 - cx
            dy = y + 0.5 - cy
            d2 = dx * dx + dy * dy
            if d2 > r * r:
                row.extend(b"\x00\x00\x00\x00")
                continue
            d = math.sqrt(d2)
            t = d / r  # 0 at centre, 1 at rim

            # base radial gradient: pale indigo core to deep blue edge
            base_r = 235 - 185 * t
            base_g = 214 - 150 * t
            base_b = 255 - 120 * t

            # specular highlight at upper-left
            hx, hy = cx - 0.42 * r, cy - 0.45 * r
            hd2 = (x + 0.5 - hx) ** 2 + (y + 0.5 - hy) ** 2
            glow = max(0.0, 1.0 - hd2 / (0.34 * r) ** 2)
            base_r += 60 * glow
            base_g += 72 * glow
            base_b += 48 * glow

            # rim shading (a darker ring at the very edge)
            if t > 0.93:
                s = (t - 0.93) / 0.07
                base_r -= 60 * s
                base_g -= 50 * s
                base_b -= 30 * s

            alpha = clamp(255 * max(0.0, 1.0 - (t - 0.97) / 0.03))
            row.extend(bytes((clamp(base_r), clamp(base_g), clamp(base_b), alpha)))
        pixels.append(0)  # filter byte
        pixels.extend(row)
    return pixels


def sparkle(size, cx, cy, arms):
    """Add a four-point sparkle over the canvas pixels."""
    r = size / 2.0
    for y in range(size):
        for x in range(size):
            dx = abs(x + 0.5 - cx)
            dy = abs(y + 0.5 - cy)
            if dx > arms or dy > arms:
                continue
            v = max(0.0, 1.0 - dx / arms) * max(0.0, 1.0 - dy / arms)
            if v <= 0:
                continue
            i = y * (size + 1) + x * 4 + 1
            a = v * 235
            white_r = 250
            white_g = 253
            white_b = 255
            # blend with existing pixel
            er, eg, eb, ea = pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]
            if ea == 0:
                pixels[i] = clamp(white_r * v)
                pixels[i + 1] = clamp(white_g * v)
                pixels[i + 2] = clamp(white_b * v)
                pixels[i + 3] = clamp(a)
            else:
                f = a / 255.0
                pixels[i] = clamp(er * (1 - f) + white_r * f)
                pixels[i + 1] = clamp(eg * (1 - f) + white_g * f)
                pixels[i + 2] = clamp(eb * (1 - f) + white_b * f)
                pixels[i + 3] = clamp(max(ea, a))


def write_png(path, size, raw):
    compressed = zlib.compress(bytes(raw), 9)

    def chunk(tag, data):
        c = struct.pack(">I", len(data)) + tag + data
        crc = zlib.crc32(tag + data) & 0xFFFFFFFF
        return c + struct.pack(">I", crc)

    ihdr = struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n")
        f.write(chunk(b"IHDR", ihdr))
        f.write(chunk(b"IDAT", compressed))
        f.write(chunk(b"IEND", b""))


def main():
    size = 512
    global pixels
    pixels = sphere(size)
    # sparkle inside the upper-left of the ball, like light caught in the glass
    sparkle(size, size * 0.30, size * 0.30, size * 0.10)
    write_png("augur-icon.png", size, pixels)

    # a 128x128 nearest-neighbour copy for the small icon
    small = 128
    step = size // small
    small_raw = bytearray()
    for y in range(small):
        small_raw.append(0)
        for x in range(small):
            i = (y * step) * (size + 1) + (x * step) * 4 + 1
            small_raw.extend(pixels[i:i + 4])
    write_png("augur-icon-small.png", small, small_raw)
    print("wrote augur-icon.png and augur-icon-small.png")


if __name__ == "__main__":
    main()
