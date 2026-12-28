"""S5.1e2: Pillow 13 answers for the drawing pieces GlyphSense uses (exhaustive on its 40x40 masks).

Writes into OUT (a new folder):
  lines2.bin     for every (x0, y0, x1, y1) in 0..39: crc32 and adler32 of a 40x40 L image after
                 ImageDraw.line([(x0, y0), (x1, y1)], fill=255, width=2) (8 bytes each, little endian)
  ellipse.bin    for every (x, y) in 0..39: the 40x40 image after ellipse((x-1, y-1, x+1, y+1), fill=255)
  ops.bin        random and real masks with MaxFilter(3), MaxFilter(5), resize BILINEAR 24x24,
                 resize((20, 20)) (Pillow's default, BICUBIC), affine-style crop + BILINEAR resize
  crops.bin      every crop size 1..40 x 1..40 through BILINEAR to its affine_mask target
  orders.bin     20,000 random sizes 1..64 -> 1..64, BILINEAR and BICUBIC
Pure Pillow; no user data, no network.
"""
import random
import struct
import sys
import zlib
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter


def lines(out):
    blank = Image.new('L', (40, 40), 0)
    with (out / 'lines2.bin').open('wb') as stream:
        for x0 in range(40):
            for y0 in range(40):
                for x1 in range(40):
                    for y1 in range(40):
                        im = blank.copy()
                        ImageDraw.Draw(im).line([(x0, y0), (x1, y1)], fill=255, width=2)
                        data = im.tobytes()
                        stream.write(struct.pack('<II', zlib.crc32(data), zlib.adler32(data)))


def ellipses(out):
    with (out / 'ellipse.bin').open('wb') as stream:
        for x in range(40):
            for y in range(40):
                im = Image.new('L', (40, 40), 0)
                ImageDraw.Draw(im).ellipse((x - 1, y - 1, x + 1, y + 1), fill=255)
                stream.write(im.tobytes())


def masks(count):
    rng = random.Random(51002)
    out = []
    for n in range(count):
        kind = n % 4
        if kind == 0:   # binary ink
            data = bytes(255 if rng.random() < .2 else 0 for _ in range(1600))
        elif kind == 1:  # grey levels
            data = bytes(rng.randrange(256) for _ in range(1600))
        elif kind == 2:  # a few thick random lines
            im = Image.new('L', (40, 40), 0)
            d = ImageDraw.Draw(im)
            for _ in range(rng.randrange(1, 6)):
                d.line([(rng.randrange(40), rng.randrange(40)) for _ in range(rng.randrange(2, 6))],
                       fill=255, width=rng.choice((1, 2, 3)))
            data = im.tobytes()
        else:           # small blob somewhere (affine crops of small sizes)
            im = Image.new('L', (40, 40), 0)
            d = ImageDraw.Draw(im)
            x, y = rng.randrange(40), rng.randrange(40)
            d.rectangle((x, y, min(39, x + rng.randrange(6)), min(39, y + rng.randrange(40))), fill=255)
            data = im.tobytes()
        out.append(data)
    return out


def ops(out, count):
    with (out / 'ops.bin').open('wb') as stream:
        stream.write(struct.pack('<I', count))
        for data in masks(count):
            im = Image.frombytes('L', (40, 40), data)
            stream.write(data)
            stream.write(im.filter(ImageFilter.MaxFilter(3)).tobytes())
            stream.write(im.filter(ImageFilter.MaxFilter(5)).tobytes())
            stream.write(im.resize((24, 24), Image.Resampling.BILINEAR).tobytes())
            stream.write(im.resize((20, 20)).tobytes())
            box = im.getbbox()
            if box:
                crop = im.crop(box)
                w, h = crop.size
                tw = 32 if w >= 5 else w
                th = 32 if h >= 5 else h
                fitted = crop.resize((max(1, tw), max(1, th)), Image.Resampling.BILINEAR)
                stream.write(struct.pack('<iiiiii', *box, *fitted.size))
                stream.write(fitted.tobytes())
            else:
                stream.write(struct.pack('<iiiiii', -1, -1, -1, -1, 0, 0))


def crops(out):
    """Every crop size affine_mask can meet (1..40 x 1..40), random grey content, BILINEAR to its target."""
    rng = random.Random(51003)
    with (out / 'crops.bin').open('wb') as stream:
        for w in range(1, 41):
            for h in range(1, 41):
                data = bytes(rng.choice((0, 0, 255, rng.randrange(256))) for _ in range(w * h))
                im = Image.frombytes('L', (w, h), data)
                tw = 32 if w >= 5 else w
                th = 32 if h >= 5 else h
                stream.write(data)
                stream.write(im.resize((tw, th), Image.Resampling.BILINEAR).tobytes())


def orders(out, count=20000):
    """Random sizes through BILINEAR and BICUBIC (to find which pass Pillow runs first)."""
    rng = random.Random(51004)
    with (out / 'orders.bin').open('wb') as stream:
        stream.write(struct.pack('<I', count))
        for n in range(count):
            w, h, tw, th = (rng.randrange(1, 65) for _ in range(4))
            resample = (Image.Resampling.BILINEAR, Image.Resampling.BICUBIC)[n % 2]
            data = bytes(rng.randrange(256) for _ in range(w * h))
            im = Image.frombytes('L', (w, h), data)
            stream.write(struct.pack('<iiiii', w, h, tw, th, n % 2))
            stream.write(data)
            stream.write(im.resize((tw, th), resample).tobytes())


if __name__ == '__main__':
    target = Path(sys.argv[1])
    target.mkdir(parents=True, exist_ok=False)
    parts = sys.argv[2:] or ['lines', 'ellipse', 'ops', 'crops', 'orders']
    if 'ellipse' in parts:
        ellipses(target)
    if 'ops' in parts:
        ops(target, 4000)
    if 'crops' in parts:
        crops(target)
    if 'orders' in parts:
        orders(target)
    if 'lines' in parts:
        lines(target)
    print('ok', target)
