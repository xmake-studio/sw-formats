"""Repaint a building: every block painted in one color gets another.

    python examples/recolor.py Tank.structure "#525052" "#1f6e3a" Tank-green.structure

Colors are stored as 16-bit RGB (5-6-5 bits), so "close enough" colors match:
the comparison is done after both are rounded the way the file stores them.
"""

import sys

from swformats import structure


def parse(hex_color: str):
    h = hex_color.lstrip("#")
    return (int(h[0:2], 16), int(h[2:4], 16), int(h[4:6], 16), 255)


def main(src: str, old: str, new: str, dst: str) -> None:
    s = structure.Structure.load(src)
    old_key = structure.rgba_to_rgb565(parse(old))
    changed = 0
    for b in s.blocks:
        if b.color is not None and structure.rgba_to_rgb565(b.color) == old_key:
            b.color = parse(new)
            changed += 1
    s.save(dst, version=s.version)     # keep the file's version so older game builds still read it
    print("repainted %d of %d blocks -> %s" % (changed, len(s.blocks), dst))


if __name__ == "__main__":
    if len(sys.argv) != 5:
        sys.exit(__doc__)
    main(*sys.argv[1:])
