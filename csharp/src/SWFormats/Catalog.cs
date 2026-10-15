using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace SWFormats
{
    public enum BlockKind : byte { Block, Part, Tool }

    /// <summary>Trailer a block appends after its settings.</summary>
    public enum CustomData : byte { None, Math, Microcontroller }

    /// <summary>The facts about one block ID that the .structure format depends on.</summary>
    public sealed class BlockInfo
    {
        public int Id { get; }
        public string Name { get; }
        public string InternalName { get; }
        public BlockKind Kind { get; }
        /// <summary>Never stores name, state, joint, wires, extra ints or settings.</summary>
        public bool Stateless { get; }
        /// <summary>Settings vectors use the compact custom-shape encoding.</summary>
        public bool CustomShape { get; }
        public CustomData CustomData { get; }
        /// <summary>Added to the block's position on save (in the block's local axes).</summary>
        public Vec3 PivotOffset { get; }

        public BlockInfo(int id, string name, string internalName, BlockKind kind, bool stateless, bool customShape,
            CustomData customData, Vec3 pivotOffset)
        {
            Id = id; Name = name; InternalName = internalName; Kind = kind; Stateless = stateless;
            CustomShape = customShape; CustomData = customData; PivotOffset = pivotOffset;
        }

        public override string ToString() => $"{Id}: {Name}";
    }

    /// <summary>Per-block-ID facts. <see cref="Default"/> matches the game version this library was built for.</summary>
    public partial class BlockCatalog : IEnumerable<BlockInfo>
    {
        private readonly Dictionary<int, BlockInfo> byId;

        public BlockCatalog(IEnumerable<BlockInfo> blocks)
        {
            byId = blocks.ToDictionary(b => b.Id);
        }

        private static BlockCatalog defaultCatalog;
        public static BlockCatalog Default => defaultCatalog ??= new BlockCatalog(DefaultBlocks());

        public bool Contains(int id) => byId.ContainsKey(id);

        public BlockInfo this[int id] => byId.TryGetValue(id, out var b)
            ? b
            : throw new KeyNotFoundException($"unknown block id {id} (is the catalog older than the file?)");

        public bool TryGet(int id, out BlockInfo info) => byId.TryGetValue(id, out info);

        public int Count => byId.Count;

        public IEnumerator<BlockInfo> GetEnumerator() => byId.Values.OrderBy(b => b.Id).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public enum MapPropCategory : byte { Trees, Rocks, Buildings, Roads, Bridges, Props, Shapes, Background }

    public sealed class PropInfo
    {
        public ushort Id { get; }
        public string Name { get; }
        public MapPropCategory Category { get; }
        public bool Hidden { get; }
        public bool AllowFreeScale { get; }
        public bool HasFloors { get; }
        public int DefaultFloors { get; }
        public bool Colorable { get; }
        public bool Glowable { get; }
        public bool Transparent { get; }
        public bool HiddenInGame { get; }
        public bool Destroyable { get; }
        public Vec3 BoundsCenter { get; }
        public Vec3 BoundsSize { get; }

        public PropInfo(int id, string name, MapPropCategory category, bool hidden, bool allowFreeScale, bool hasFloors,
            int defaultFloors, bool colorable, bool glowable, bool transparent, bool hiddenInGame, bool destroyable,
            Vec3 boundsCenter, Vec3 boundsSize)
        {
            Id = (ushort)id; Name = name; Category = category; Hidden = hidden; AllowFreeScale = allowFreeScale;
            HasFloors = hasFloors; DefaultFloors = defaultFloors; Colorable = colorable; Glowable = glowable;
            Transparent = transparent; HiddenInGame = hiddenInGame; Destroyable = destroyable;
            BoundsCenter = boundsCenter; BoundsSize = boundsSize;
        }

        public override string ToString() => $"{Id}: {Name}";
    }

    public sealed class LayerInfo
    {
        public ushort Id { get; }
        public string Name { get; }
        /// <summary>Grass grows on this layer by itself.</summary>
        public bool Grass { get; }
        public bool Hidden { get; }

        public LayerInfo(int id, string name, bool grass, bool hidden)
        {
            Id = (ushort)id; Name = name; Grass = grass; Hidden = hidden;
        }

        public override string ToString() => $"{Id}: {Name}";
    }

    /// <summary>Map editor catalog: props and terrain layers referenced by id from .swmap files.</summary>
    public partial class MapCatalog
    {
        public IReadOnlyDictionary<ushort, PropInfo> Props { get; }
        public IReadOnlyDictionary<ushort, LayerInfo> Layers { get; }
        /// <summary>Layers a new map starts with in the editor.</summary>
        public IReadOnlyList<ushort> NewMapLayers { get; }
        public ushort EdgeWallPropId { get; }

        public MapCatalog(IEnumerable<PropInfo> props, IEnumerable<LayerInfo> layers, IReadOnlyList<ushort> newMapLayers,
            ushort edgeWallPropId)
        {
            Props = props.ToDictionary(p => p.Id);
            Layers = layers.ToDictionary(l => l.Id);
            NewMapLayers = newMapLayers;
            EdgeWallPropId = edgeWallPropId;
        }

        private static MapCatalog defaultCatalog;
        public static MapCatalog Default => defaultCatalog ??=
            new MapCatalog(DefaultProps(), DefaultLayers(), DefaultNewMapLayers, DefaultEdgeWallPropId);
    }
}
