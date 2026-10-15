"""Build a custom map procedurally: rolling hills, sandy valleys, two team bases.

    python examples/make_map.py Hills.swmap

Put the file into the game's CustomMaps folder (next to your other .swmap
files). The game names map files after their id, so it may rename it.
"""

import math
import sys

from swformats import swmap


def height_at(x: float, z: float) -> float:
    """World units; 0 is the water surface."""
    return 12 + 10 * math.sin(x / 70) * math.cos(z / 55) + 4 * math.sin((x + z) / 23)


def main(path: str) -> None:
    m = swmap.SwMap.create("Rolling hills", size_meters=512, layer_ids=(2, 5, 9))  # grass, sand, cliff
    m.author = "swformats example"
    t = m.terrain

    res = t.height_res
    for zi in range(res):
        for xi in range(res):
            x = (xi / (res - 1) - 0.5) * t.world_size
            z = (zi / (res - 1) - 0.5) * t.world_size
            t.set_height_units(xi, zi, height_at(x, z))

    # paint: sand low, cliff where steep, grass elsewhere (weights per texel sum to 255)
    ares, layers = t.alpha_res, t.layer_count
    step = t.world_size / (ares - 1)
    for zi in range(ares):
        for xi in range(ares):
            x = (xi / (ares - 1) - 0.5) * t.world_size
            z = (zi / (ares - 1) - 0.5) * t.world_size
            h = height_at(x, z)
            slope = abs(height_at(x + step, z) - h) + abs(height_at(x, z + step) - h)
            sand = 255 if h < 6 else 0
            cliff = 0 if sand else min(255, int(slope * 120))
            i = (zi * ares + xi) * layers
            t.splat[i:i + layers] = bytes([255 - sand - cliff, sand, cliff])

    for team, x, yaw in ((swmap.TEAM_RED, -200, 90), (swmap.TEAM_BLUE, 200, 270)):
        for k in range(3):
            o = swmap.MapObject(swmap.SPAWN, position=(x, height_at(x, k * 20.0) + 1, k * 20.0), team=team)
            o.yaw = yaw
            m.objects.append(o)
    for letter, x in enumerate((-80, 0, 80)):
        m.objects.append(swmap.MapObject(swmap.CAPTURE_POINT, position=(x, height_at(x, 0) + 1, 0.0),
                                         scale=(25.0, 25.0, 25.0), letter=letter))
    for k in range(40):   # pine trees on a ring
        a = k / 40 * math.tau
        x, z = 150 * math.cos(a), 150 * math.sin(a)
        m.objects.append(swmap.MapObject(swmap.PROP, prop_id=4, position=(x, height_at(x, z), z)))

    data = m.to_bytes()
    with open(path, "wb") as f:
        f.write(data)
    online = "fits" if len(data) <= swmap.MAX_ONLINE_FILE_BYTES else "is too big for"
    print("wrote %s: %d bytes (%s the 1 MB online limit), %d objects" % (path, len(data), online, len(m.objects)))


if __name__ == "__main__":
    main(sys.argv[1] if len(sys.argv) > 1 else "Hills.swmap")
