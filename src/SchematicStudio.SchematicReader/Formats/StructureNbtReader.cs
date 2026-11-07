using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;

namespace SchematicStudio.SchematicReader.Formats;

/// <summary>
/// Estructura de Minecraft (.nbt, bloque de estructuras / plantillas de Jigsaw).
/// Las posiciones que no aparecen en "blocks" no se colocan al cargar la estructura:
/// se representan con <c>minecraft:structure_void</c> para no confundirlas con aire.
/// </summary>
public sealed class StructureNbtReader : ISchematicFormatReader
{
    public string FormatName => "Estructura";
    public IReadOnlyList<string> Extensions { get; } = [".nbt"];

    public bool CanRead(NbtDocument document) =>
        document.Root.TryGet<NbtList>("size", out _) &&
        document.Root.TryGet<NbtList>("blocks", out _) &&
        (document.Root.Contains("palette") || document.Root.Contains("palettes"));

    public Schematic Read(NbtDocument document, ImportContext ctx)
    {
        var root = document.Root;
        var size = NbtHelpers.ReadInt3(root["size"], "size");
        var schem = new Schematic(size.X, size.Y, size.Z)
        {
            SourceFormat = SchematicFormat.StructureNbt,
            DataVersion = root.TryGetInt("DataVersion") ?? 0,
            Author = root.TryGetString("author"),
        };

        NbtList paletteTag;
        if (root.TryGet<NbtList>("palette", out var single))
        {
            paletteTag = single;
        }
        else
        {
            var palettes = root.Get<NbtList>("palettes");
            if (palettes.Count == 0 || palettes[0] is not NbtList first)
                throw new NbtFormatException("La estructura no contiene paletas.");
            paletteTag = first;
            if (palettes.Count > 1)
                ctx.Warn($"La estructura tiene {palettes.Count} paletas alternativas; se usa la primera.");
        }

        var map = new int[paletteTag.Count];
        int i = 0;
        foreach (var entry in paletteTag)
            map[i++] = schem.AddToPalette(NbtHelpers.ReadPaletteState((NbtCompound)entry));

        // Las posiciones no listadas son structure_void: se usa como valor por defecto de los chunks.
        int voidIndex = schem.AddToPalette(BlockState.StructureVoid);
        schem.Blocks.DefaultIndex = voidIndex;

        var blocks = root.Get<NbtList>("blocks");
        int n = 0;
        foreach (var tag in blocks)
        {
            if ((n++ & 0x3FFF) == 0)
            {
                ctx.ThrowIfCancelled();
                ctx.Report("Leyendo bloques", (double)n / Math.Max(1, blocks.Count));
            }
            var b = (NbtCompound)tag;
            int state = b.GetInt("state");
            if (state < 0 || state >= map.Length)
                throw new NbtFormatException($"Bloque con estado {state} fuera de la paleta ({map.Length}).");
            var pos = NbtHelpers.ReadInt3(b["pos"], "pos");
            if (!schem.Contains(pos.X, pos.Y, pos.Z))
            {
                ctx.Warn($"Bloque fuera de los límites en {pos}: se ignora.");
                continue;
            }
            schem.SetPaletteIndex(pos.X, pos.Y, pos.Z, map[state]);
            if (b.TryGet<NbtCompound>("nbt", out var nbt))
                schem.BlockEntities.Add(new BlockEntityData(pos, nbt.TryGetString("id") ?? "desconocido", nbt));
        }

        if (root.TryGet<NbtList>("entities", out var entities))
        {
            foreach (var e in entities.OfTagType<NbtCompound>())
            {
                var pos = NbtHelpers.TryReadDouble3(e["pos"]) ?? default;
                var data = e.TryGet<NbtCompound>("nbt", out var d) ? d : new NbtCompound();
                schem.Entities.Add(new EntityData(pos, data.TryGetString("id") ?? "desconocido", data));
            }
        }

        long voids = schem.Blocks.CountUsage(schem.Palette.Count)[voidIndex];
        if (voids > 0)
            ctx.Warn($"{voids:N0} posiciones no definidas (structure void): no sustituyen bloques al colocar la estructura.");

        return schem;
    }
}
