"""Turn everything built in a singleplayer world into one spawnable building.

    python examples/world_to_building.py MyWorld.save Everything.structure

A .save stores its roots and blocks in the same encoding as a .structure, in
world coordinates and high precision. A building file is centered on the
average root position and quantized, which is what the game does when you
save a building yourself.
"""

import sys

from swformats import save


def main(src: str, dst: str) -> None:
    world = save.SaveFile.load(src)
    s = world.world
    if s is None or not s.blocks:
        sys.exit("the world has no blocks")

    n = len(s.roots)
    cx = sum(r.position[0] for r in s.roots) / n
    cy = sum(r.position[1] for r in s.roots) / n
    cz = sum(r.position[2] for r in s.roots) / n

    def shift(p):
        return (p[0] - cx, p[1] - cy, p[2] - cz)

    for r in s.roots:
        r.position = shift(r.position)
        r.frozen = False          # .structure files cannot store it anyway
    for b in s.blocks:
        b.position = shift(b.position)

    s.sort_blocks_by_root()
    s.save(dst)                   # latest version, quantized positions
    print("wrote %s: %d roots, %d blocks" % (dst, len(s.roots), len(s.blocks)))


if __name__ == "__main__":
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    main(*sys.argv[1:])
