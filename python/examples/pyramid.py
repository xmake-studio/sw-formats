"""Generate a building from code: a stepped pyramid of painted metal blocks.

    python examples/pyramid.py Pyramid.structure

Copy the output into the game's data folder (the folder with your other
.structure files) and it shows up in the building list.
"""

import colorsys
import sys

from swformats.structure import Block, Root, Structure

METAL_BLOCK = 0          # see data/blocks.json for every id
LAYERS = 8


def main(path: str) -> None:
    s = Structure(roots=[Root(position=(0.0, 0.0, 0.0))])
    for level in range(LAYERS):
        size = LAYERS - level
        r, g, b = colorsys.hsv_to_rgb(level / LAYERS, 0.7, 1.0)
        color = (int(r * 255), int(g * 255), int(b * 255), 255)
        for x in range(-size + 1, size):
            for z in range(-size + 1, size):
                # one block = 1 world unit (0.5 m); positions are world space
                s.blocks.append(Block(METAL_BLOCK, root=0, position=(float(x), level + 0.5, float(z)), color=color))
    s.save(path)
    print("wrote %s: %d blocks" % (path, len(s.blocks)))


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "Pyramid.structure")
