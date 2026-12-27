"""Regenerate the files in samples/ (deterministic). Run: python tools/make_samples.py

The samples are written by the Python library, read by both libraries' tests,
and double as small, readable examples of each format.
"""

import json
import math
import os
import struct
import sys
import zlib

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(ROOT, "python"))

from swformats import save, structure, swmap  # noqa: E402
from swformats.structure import (Block, BlockSettings, Joint, MathData,  # noqa: E402
                                 MicrocontrollerData, Root, Structure)

OUT = os.path.join(ROOT, "samples")

METAL, SWITCH, BEARING, WHEEL, ENGINE = 0, 9, 12, 13, 15
CUSTOM_METAL, MATH, MICROCONTROLLER = 109, 129, 138

PROGRAM = """# draws a small gradient
data palette = [8, 9, 10, 11, 12]
clear(0, 0, 16)
for x in range(width):
    pixel(x, 0, palette[x % 5])
"""


def demo_structure() -> Structure:
    """A tiny cart: a chassis root with a bearing holding a wheel on a second root."""
    s = Structure(roots=[
        Root(position=(0.0, 1.0, 0.0)),
        Root(position=(1.5, 0.5, 0.0), rotation=(0.0, 0.0, 90.0)),
    ])
    gray = (82, 80, 82, 255)
    for x in range(3):
        for z in range(2):
            s.blocks.append(Block(METAL, 0, position=(float(x), 1.0, float(z)), color=gray))
    # a named switch wired to the engine (block 8) and the math block (block 9)
    s.blocks.append(Block(SWITCH, 0, position=(0.0, 2.0, 0.0), name="Ignition", state=1.0, wires=[8, 9]))
    # the bearing (block 7) holds the wheel, which is block 12 on root 1
    s.blocks.append(Block(BEARING, 0, position=(1.0, 1.0, -1.0), rotation=(0.0, 90.0, 0.0),
                          joint=Joint(target=12), settings=BlockSettings(toggles=[True, False])))
    s.blocks.append(Block(ENGINE, 0, position=(2.0, 2.0, 0.0), color=(192, 159, 100, 255),
                          settings=BlockSettings(toggles=[True], values=[30.0, 30.0])))
    s.blocks.append(Block(MATH, 0, position=(1.0, 2.0, 1.0), name="Throttle", settings=BlockSettings(
        custom=MathData(expression="(B-0.5)/8+A*(1-C)+0.5*C", slot_block_indices=bytes([2, 1]), slot_ids=bytes([1, 2])))))
    mc = MicrocontrollerData()
    mc.source = PROGRAM
    s.blocks.append(Block(MICROCONTROLLER, 0, position=(2.0, 2.0, 1.0),
                          settings=BlockSettings(toggles=[True], values=[1.0], dropdowns=[1], custom=mc)))
    # a custom-shape block: top center, top size, bottom center, bottom size
    s.blocks.append(Block(CUSTOM_METAL, 0, position=(0.0, 1.0, 2.0), color=(54, 85, 9, 255), settings=BlockSettings(
        vectors=[(0.0, -0.25, 0.0), (2.0, 0.0, 0.5), (0.0, -0.5, 0.0), (2.0, 0.0, 0.5)])))
    s.blocks.append(Block(WHEEL, 1, position=(1.0, 1.0, -1.5), rotation=(0.0, 0.0, 90.0)))
    return s


def demo_save() -> save.SaveFile:
    world = demo_structure()
    world.roots[1].frozen = True
    return save.SaveFile(
        player=save.Player(position=(4.0, 3.0, -6.0), rotation=(0.0, 315.0, 0.0), camera_rotation=(12.5, 0.0, 0.0),
                           hotbar=[0, 1, 5, 15, 10, 11, 12, 14, 27, 33, 34, 35] + [0] * 13, selected_slot=2),
        world=world,
        settings=save.WorldSettings(height_map_name="Default", weather=2, disable_destruction=False),
    )


def demo_map() -> swmap.SwMap:
    m = swmap.SwMap.create("Sample island", size_meters=256, layer_ids=(2, 4, 5, 9))
    m.id = "5357666f726d61747353616d706c6531"   # fixed id so the file is deterministic
    m.author = "sw-formats"
    m.modified_ticks = 639_000_000_000_000_000
    m.env.weather = 0
    m.env.time = 1.2
    m.env.fog = True
    m.env.fog_distance = 900

    t = m.terrain
    res = t.height_res
    half = t.world_size / 2
    for z in range(res):
        for x in range(res):
            wx = (x / (res - 1) - 0.5) * t.world_size
            wz = (z / (res - 1) - 0.5) * t.world_size
            d = math.hypot(wx, wz) / half
            t.heights[z * res + x] = swmap.units_to_sample(-20 + 45 * max(0.0, 1 - d * d))
    n = t.layer_count
    ares = t.alpha_res
    for z in range(ares):
        for x in range(ares):
            d = math.hypot(x / (ares - 1) - 0.5, z / (ares - 1) - 0.5) * 2
            sand = max(0, min(255, int((d - 0.55) * 4 * 255)))
            i = (z * ares + x) * n
            t.splat[i:i + n] = bytes([255 - sand, 0, sand, 0])

    m.objects += [
        swmap.MapObject(swmap.PROP, prop_id=4, position=(20.0, 15.5, -10.0), scale=(1.5, 1.5, 1.5)),
        swmap.MapObject(swmap.PROP, prop_id=90, position=(0.0, 30.0, 0.0), scale=(4.0, 1.0, 2.0),
                        color=(80, 160, 255, 120), glow=True, collision=swmap.COLLISION_OFF),
        swmap.MapObject(swmap.PROP, prop_id=8, position=(-30.0, 10.0, 25.0),
                        rotation=(0.1305262, 0.0, 0.0, 0.9914449)),
        swmap.MapObject(swmap.SPAWN, position=(-60.0, 12.0, 0.0), team=swmap.TEAM_RED),
        swmap.MapObject(swmap.SPAWN, position=(60.0, 12.0, 0.0), team=swmap.TEAM_BLUE),
        swmap.MapObject(swmap.SPAWN, position=(0.0, 1.0, 120.0), team=swmap.TEAM_BLUE,
                        spawn_type=swmap.SPAWN_WATER, reserve=True),
        swmap.MapObject(swmap.CAPTURE_POINT, position=(0.0, 25.0, 0.0), scale=(30.0, 30.0, 30.0), letter=0),
        swmap.MapObject(swmap.PLAYER_SPAWN, position=(10.0, 24.0, 10.0)),
    ]
    m.objects[3].yaw = 90
    m.objects[4].yaw = 270
    return m


def legacy_map():
    """An early v1 map built from the old layout, independent of the current writer."""
    guid = b"00112233445566778899aabbccddeeff"
    header = (b"SWMP\x01\x00\x20" + guid + b"\x04Flat\x04Demo\x03uid"
              + struct.pack("<qqf", 100, 200, 128.0)
              + bytes(9) + b"\x01\x01" + bytes(4))  # caps, no preview
    body = (struct.pack("<BfBfi", 5, 0.85, 1, 128.0, 129)
            + bytes(129 * 129 * 2)  # flat heights
            + struct.pack("<iBH", 128, 1, 2)  # one layer, no splat planes
            + b"\x02"  # two objects
            + bytes.fromhex("02 01 00 00 00 0000 01 00")  # capture point B
            + bytes.fromhex("03 01 00 00 00 0000 00 00")  # player spawn
            + b"\x00")  # no embedded models
    enc = zlib.compressobj(9, wbits=-15)
    compressed = enc.compress(body) + enc.flush()
    return header + struct.pack("<i", len(compressed)) + compressed


def main():
    os.makedirs(OUT, exist_ok=True)
    files = {
        "cart.structure": structure.write(demo_structure()),
        "cart-world.save": save.write(demo_save()),
        "island.swmap": swmap.write(demo_map()),
        "legacy-flat.swmap": legacy_map(),
    }
    for name, data in files.items():
        with open(os.path.join(OUT, name), "wb") as f:
            f.write(data)
    expected = {
        "cart.structure": {"version": 10, "roots": 2, "blocks": 13, "switchName": "Ignition",
                           "mathExpression": "(B-0.5)/8+A*(1-C)+0.5*C", "jointTarget": 12,
                           "metalColor": [82, 80, 82, 255], "microcontrollerSource": PROGRAM},
        "cart-world.save": {"player": [4.0, 3.0, -6.0], "selectedSlot": 2, "weather": 2, "frozen": [False, True],
                            "blocks": 13, "buildingVersion": 10, "highPrecision": True},
        "island.swmap": {"id": "5357666f726d61747353616d706c6531", "name": "Sample island", "author": "sw-formats",
                         "version": 2, "sizeMeters": 256, "heightRes": 129, "alphaRes": 128, "layers": [2, 4, 5, 9],
                         "objects": 8, "capturePoints": 1, "playerSpawns": 1,
                         "spawnCounts": [0, 0, 0, 1, 0, 0, 1, 1, 0]},
        "legacy-flat.swmap": {"id": "00112233445566778899aabbccddeeff", "name": "Flat",
                              "author": "Demo", "modifiedTicks": 200, "layers": [2], "objects": 2},
    }
    with open(os.path.join(OUT, "expected.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump(expected, f, indent=2)
        f.write("\n")
    for name, data in files.items():
        print("%-18s %7d bytes" % (name, len(data)))


if __name__ == "__main__":
    main()
