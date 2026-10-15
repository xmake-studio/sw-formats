import filecmp
import glob
import json
import os
import struct

import pytest

from swformats import FormatError, nrbf, save, structure, swmap
from swformats.structure import Block, BlockSettings, Joint, MathData, Root, Structure

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(os.path.dirname(HERE))
SAMPLES = os.path.join(REPO, "samples")
EXPECTED = json.load(open(os.path.join(SAMPLES, "expected.json"), encoding="utf-8"))


def sample(name):
    with open(os.path.join(SAMPLES, name), "rb") as f:
        return f.read()


# --------------------------------------------------------------------------- samples

def test_structure_sample():
    e = EXPECTED["cart.structure"]
    s = structure.read(sample("cart.structure"))
    assert (s.version, len(s.roots), len(s.blocks)) == (e["version"], e["roots"], e["blocks"])
    switch = next(b for b in s.blocks if b.id == 9)
    assert switch.name == e["switchName"]
    assert switch.wires == [8, 9]
    bearing = next(b for b in s.blocks if b.id == 12)
    assert bearing.joint.target == e["jointTarget"]
    assert s.blocks[0].color == tuple(e["metalColor"])
    math_block = next(b for b in s.blocks if b.id == 129)
    assert math_block.settings.custom.expression == e["mathExpression"]
    mc = next(b for b in s.blocks if b.id == 138)
    assert mc.settings.custom.source == e["microcontrollerSource"]
    assert mc.settings.custom.data_blobs == [bytes([8, 9, 10, 11, 12])]


def test_save_sample():
    e = EXPECTED["cart-world.save"]
    s = save.read(sample("cart-world.save"))
    assert s.player.position == tuple(e["player"])
    assert s.player.selected_slot == e["selectedSlot"]
    assert s.settings.weather == e["weather"]
    assert [r.frozen for r in s.world.roots] == e["frozen"]
    assert len(s.world.blocks) == e["blocks"]
    assert s.world.version == e["buildingVersion"] and s.world.high_precision == e["highPrecision"]


def test_swmap_sample():
    e = EXPECTED["island.swmap"]
    m = swmap.read(sample("island.swmap"))
    assert (m.id, m.name, m.author, m.version) == (e["id"], e["name"], e["author"], e["version"])
    t = m.terrain
    assert (t.size_meters, t.height_res, t.alpha_res, t.layer_ids) == (e["sizeMeters"], e["heightRes"], e["alphaRes"], e["layers"])
    assert len(m.objects) == e["objects"]
    c = m.caps
    assert (c.capture_points, c.player_spawns, c.spawn_counts) == (e["capturePoints"], e["playerSpawns"], e["spawnCounts"])
    assert swmap.read_header(sample("island.swmap")).name == e["name"]


def test_samples_are_up_to_date(tmp_path):
    """samples/ must be what tools/make_samples.py writes (deterministic)."""
    import importlib.util
    spec = importlib.util.spec_from_file_location("make_samples", os.path.join(REPO, "tools", "make_samples.py"))
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    assert structure.write(mod.demo_structure()) == sample("cart.structure")
    assert save.write(mod.demo_save()) == sample("cart-world.save")
    # Deflate output may differ between zlib builds; compare the decoded map instead
    assert swmap.read(swmap.write(mod.demo_map())) == swmap.read(sample("island.swmap"))


# --------------------------------------------------------------------------- structure

def build():
    s = Structure(roots=[Root(position=(0, 0, 0)), Root(position=(5, 0, 0))])
    s.blocks = [
        Block(0, 0, position=(0, 0, 0), color=(255, 0, 0, 255)),
        Block(12, 0, position=(1, 0, 0), joint=Joint(target=2, external=True, rest_position=(0, 1, 0),
                                                      rest_rotation=(0, 0, 0, 1)), settings=BlockSettings(toggles=[True, False])),
        Block(13, 1, position=(5, 0, 0), rotation=(0, 0, 90), name="wheel"),
    ]
    return s


@pytest.mark.parametrize("version", list(range(0, 11)))
@pytest.mark.parametrize("hp", [False, True])
def test_structure_roundtrip_every_version(version, hp):
    if hp and version < 8:
        pytest.skip("high precision needs version 8+")
    s = build()
    out = structure.read(structure.write(s, version=version, high_precision=hp))
    assert out.version == 10            # the external joint with a rest pose needs version 10
    assert [b.id for b in out.blocks] == [0, 12, 13]
    assert out.blocks[1].joint.target == 2 and out.blocks[1].joint.external
    assert out.blocks[2].name == "wheel"
    assert out.blocks[0].color == (255, 0, 0, 255)
    for a, b in zip(s.blocks, out.blocks):
        assert all(abs(x - y) < 1e-3 for x, y in zip(a.position, b.position))


@pytest.mark.parametrize("version", list(range(0, 11)))
def test_structure_plain_roundtrip(version):
    s = Structure(roots=[Root()], blocks=[
        Block(9, 0, position=(1, 2, 3), name="sw", state=1.0, wires=[1]),
        Block(129, 0, position=(2, 2, 3), settings=BlockSettings(custom=MathData(expression="A+B"))),
    ])
    out = structure.read(structure.write(s, version=version))
    assert out.version == version
    assert out.blocks[0].name == "sw" and out.blocks[0].wires == [1] and out.blocks[0].state == 1.0
    assert out.blocks[1].settings.custom.expression == "A+B"


def test_gzip_is_detected():
    data = structure.write(build(), compress=True)
    assert structure.is_gzip(data)
    assert len(structure.read(data).blocks) == 3


def test_stateless_blocks_drop_state():
    s = Structure(roots=[Root()], blocks=[Block(0, 0, name="ignored", settings=BlockSettings(values=[1.0]))])
    out = structure.read(structure.write(s))
    assert out.blocks[0].name is None and out.blocks[0].settings is None


def test_rgb565_matches_game():
    # blue in the high bits, red in the low bits; low bits replicated from the channel's own low bits
    assert structure.rgb565_to_rgba(0x001F) == (255, 0, 0, 255)
    assert structure.rgb565_to_rgba(0xF800) == (0, 0, 255, 255)
    assert structure.rgb565_to_rgba(0x07E0) == (0, 255, 0, 255)
    assert structure.rgb565_to_rgba(0x0001) == (9, 0, 0, 255)
    for c in range(0, 65536, 97):
        assert structure.rgba_to_rgb565(structure.rgb565_to_rgba(c)) == c


def test_sort_blocks_by_root_remaps_references():
    s = Structure(roots=[Root(), Root()], blocks=[
        Block(13, 1),
        Block(12, 0, joint=Joint(target=0)),
        Block(9, 0, wires=[0, 1]),
    ])
    with pytest.raises(ValueError):
        structure.write(s)
    s.sort_blocks_by_root()
    assert [b.root for b in s.blocks] == [0, 0, 1]
    assert s.blocks[0].joint.target == 2
    assert s.blocks[1].wires == [2, 0]
    structure.write(s)


def test_trailing_bytes_rejected():
    with pytest.raises(FormatError):
        structure.read(sample("cart.structure") + b"\0")


def test_script_packing():
    src = "data a = [1, 2, 0x10]\nprint(a)\ndata b=[]"
    stripped, blobs = structure.encode_script(src)
    assert stripped == "data a = [@0]\nprint(a)\ndata b=[@1]"
    assert blobs == [bytes([1, 2, 16]), b""]
    assert structure.decode_script(stripped, blobs) == "data a = [1, 2, 16]\nprint(a)\ndata b=[]"


# --------------------------------------------------------------------------- swmap

def test_swmap_roundtrip_and_alpha_version():
    m = swmap.SwMap.create("Test", 128)
    m.objects.append(swmap.MapObject(swmap.PROP, prop_id=1, position=(1, 2, 3), color=(1, 2, 3, 255)))
    assert swmap.read(swmap.write(m)).version == 1
    m.objects[0].color = (1, 2, 3, 100)
    out = swmap.read(swmap.write(m))
    assert out.version == 2 and out.objects[0].color == (1, 2, 3, 100)


@pytest.mark.parametrize("mutate", [
    lambda b: b"XXXX" + b[4:],                    # magic
    lambda b: b + b"\0",                          # trailing byte
    lambda b: b[:-1],                             # truncated
    lambda b: b[:6] + bytes(16) + b[22:],         # empty id
])
def test_swmap_rejects_bad_files(mutate):
    with pytest.raises(FormatError):
        swmap.read(mutate(sample("island.swmap")))


def test_swmap_header_caps_must_match():
    b = bytearray(sample("island.swmap"))
    h = swmap.read_header(bytes(b))
    caps_offset = 4 + 2 + 16 + 1 + len(h.name.encode()) + 1 + len(h.author.encode()) + 8 + 4
    b[caps_offset + 9] ^= 1                       # capture point count
    with pytest.raises(FormatError):
        swmap.read(bytes(b))


def test_clean_text():
    assert swmap.clean_text("  <b>hi</b>​ ", 48) == "‹b›hi‹/b›"
    assert swmap.clean_text("x" * 60, 48) == "x" * 48
    assert swmap.clean_text("a\U0001F600", 2) == "a"          # never keep half a surrogate pair


def test_heights_units():
    assert swmap.units_to_sample(-200) == 0
    assert swmap.units_to_sample(800) == 65535
    assert abs(swmap.sample_to_units(swmap.units_to_sample(4.0)) - 4.0) < 0.01


# --------------------------------------------------------------------------- nrbf / save

def test_nrbf_roundtrip():
    cls = nrbf.Class("Ns+Thing", "Lib, Version=1.0.0.0", [
        ("a", nrbf.prim(nrbf.PT_INT32)), ("s", nrbf.string_type()), ("arr", nrbf.prim_array(nrbf.PT_SINGLE)),
        ("child", nrbf.class_type("Ns+Thing")), ("names", nrbf.string_array()),
    ])
    child = nrbf.Instance(cls, {"a": 2, "s": None, "arr": None, "child": None, "names": None})
    root = nrbf.Instance(cls, {"a": 1, "s": "hello", "arr": nrbf.PrimitiveArray(nrbf.PT_SINGLE, [1.5, 2.5]),
                               "child": child, "names": nrbf.StringArray(["x", None, None, None, "y"])})
    out = nrbf.read(nrbf.write(root))
    assert out.class_name == "Ns+Thing" and out.library == "Lib, Version=1.0.0.0"
    assert out["a"] == 1 and out["s"] == "hello" and out["arr"].items == [1.5, 2.5]
    assert out["child"]["a"] == 2 and out["child"]["child"] is None
    assert out["names"] == ["x", None, None, None, "y"]


def test_save_roundtrip():
    s = save.read(sample("cart-world.save"))
    assert save.write(s) == sample("cart-world.save")


def test_save_without_settings():
    s = save.SaveFile(settings=None)
    out = save.read(save.write(s))
    assert out.settings is None and out.world is not None and len(out.world.blocks) == 0


def test_not_a_save():
    with pytest.raises(FormatError):
        save.read(b"\x01\x02")


# --------------------------------------------------------------------------- data

def test_package_data_matches_repository_data():
    for name in ("blocks.json", "map-props.json", "map-layers.json"):
        assert filecmp.cmp(os.path.join(REPO, "data", name),
                           os.path.join(REPO, "python", "swformats", "data", name), shallow=False), \
            "run tools/sync_data.py"


# --------------------------------------------------------------------------- your own files

CORPUS = os.environ.get("SW_CORPUS")


@pytest.mark.skipif(not CORPUS, reason="set SW_CORPUS to a folder of game files to test them")
def test_corpus():
    """Reads every .structure/.save/.swmap below $SW_CORPUS (e.g. the game's data folder)."""
    failures = []
    for path in glob.glob(os.path.join(CORPUS, "**", "*"), recursive=True):
        ext = os.path.splitext(path)[1].lower()
        reader = {".structure": structure.read, ".save": save.read, ".swmap": swmap.read}.get(ext)
        if reader is None:
            continue
        try:
            reader(open(path, "rb").read())
        except Exception as e:  # noqa: BLE001
            failures.append("%s: %r" % (path, e))
    assert not failures, "\n".join(failures[:20])
