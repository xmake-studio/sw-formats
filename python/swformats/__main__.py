"""Command line: ``python -m swformats info FILE`` / ``python -m swformats json FILE``."""

from __future__ import annotations

import argparse
import base64
import dataclasses
import json
import sys

from . import save, structure, swmap
from .catalog import BlockCatalog


def _load(path: str):
    with open(path, "rb") as f:
        data = f.read()
    low = path.lower()
    if low.endswith(".swmap") or data[:4] == b"SWMP":
        return "swmap", swmap.read(data)
    # Version 0 buildings share their first byte with the NRBF stream header.
    if low.endswith(".save") or (not low.endswith(".structure") and data[:1] == b"\x00"):
        return "save", save.read(data)
    return "structure", structure.read(data)


def _plain(o):
    if dataclasses.is_dataclass(o):
        return {f.name: _plain(getattr(o, f.name)) for f in dataclasses.fields(o)}
    if isinstance(o, (list, tuple)):
        return [_plain(v) for v in o]
    if isinstance(o, (bytes, bytearray)):
        return base64.b64encode(bytes(o)).decode("ascii")
    if isinstance(o, dict):
        return {k: _plain(v) for k, v in o.items()}
    return o


def _info_structure(s: structure.Structure, indent: str = "") -> None:
    cat = BlockCatalog.default()
    print("%sversion %d%s, %d roots, %d blocks" % (
        indent, s.version, " (high precision)" if s.high_precision else "", len(s.roots), len(s.blocks)))
    counts = {}
    for b in s.blocks:
        counts[b.id] = counts.get(b.id, 0) + 1
    for bid, n in sorted(counts.items(), key=lambda kv: -kv[1])[:15]:
        info = cat.get(bid)
        print("%s  %5d x %s" % (indent, n, info.name if info else "id %d" % bid))
    if len(counts) > 15:
        print("%s  ... %d more block types" % (indent, len(counts) - 15))


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(prog="swformats", description="Inspect Sandbox World files.")
    ap.add_argument("command", choices=("info", "json"))
    ap.add_argument("file")
    ap.add_argument("--skip-terrain", action="store_true", help="json: omit heights and splat of maps")
    a = ap.parse_args(argv)
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")

    kind, obj = _load(a.file)
    if a.command == "json":
        d = _plain(obj)
        if kind == "swmap" and a.skip_terrain:
            d["terrain"].pop("heights")
            d["terrain"].pop("splat")
        json.dump({"format": kind, "data": d}, sys.stdout, ensure_ascii=False, indent=1)
        print()
        return 0

    if kind == "swmap":
        m = obj
        t = m.terrain
        print("map %r by %r (id %s, format version %d)" % (m.name, m.author, m.id, m.version))
        print("modified %s" % m.modified.isoformat())
        print("terrain %g m, heightmap %d^2, paint %d^2, layers %s" % (
            t.size_meters, t.height_res, t.alpha_res, t.layer_ids))
        c = m.caps
        print("%d objects: %d capture points, %d player spawns, vehicle spawns %s" % (
            len(m.objects), c.capture_points, c.player_spawns, c.spawn_counts))
        print("preview: %s" % ("%d bytes" % len(m.preview_jpeg) if m.preview_jpeg else "none"))
    elif kind == "save":
        s = obj
        p = s.player
        print("player at (%.1f, %.1f, %.1f)" % p.position)
        if s.settings:
            st = s.settings
            where = ("custom map " + st.custom_map_id) if st.custom_map_id else (
                "heightmap %r" % st.height_map_name if st.height_map_name else "map id %d" % st.height_map_id)
            print("world on %s, weather %d, destruction %s" % (
                where, st.weather, "off" if st.disable_destruction else "on"))
        if s.world:
            _info_structure(s.world)
            print("frozen roots: %d" % sum(r.frozen for r in s.world.roots))
    else:
        _info_structure(obj)
    return 0


if __name__ == "__main__":
    sys.exit(main())
