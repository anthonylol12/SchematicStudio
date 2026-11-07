using System.Numerics;
using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;

namespace SchematicStudio.SchematicReader.Formats;

/// <summary>
/// Formato .litematic (mod Litematica). Cada región tiene su propia paleta y un array de longs
/// empaquetado de forma continua (las entradas pueden cruzar el límite entre dos longs).
/// Las regiones se combinan en un único volumen que abarca a todas.
/// </summary>
public sealed class LitematicaReader : ISchematicFormatReader
{
    public string FormatName => "Litematica";
    public IReadOnlyList<string> Extensions { get; } = [".litematic"];

    public bool CanRead(NbtDocument document) => document.Root.TryGet<NbtCompound>("Regions", out _);

    private sealed record Region(string Name, NbtCompound Tag, Int3 Min, Int3 Size);

    public Schematic Read(NbtDocument document, ImportContext ctx)
    {
        var root = document.Root;
        int version = root.TryGetInt("Version") ?? 0;
        if (version is < 1 or > 7) ctx.Warn($"Versión de Litematica {version} no verificada; se intenta leer igualmente.");

        var regionsTag = root.Get<NbtCompound>("Regions");
        var regions = new List<Region>();
        foreach (var (name, tag) in regionsTag)
        {
            if (tag is not NbtCompound rc) continue;
            var pos = NbtHelpers.ReadInt3(rc["Position"], $"{name}.Position");
            var size = NbtHelpers.ReadInt3(rc["Size"], $"{name}.Size");
            if (size.X == 0 || size.Y == 0 || size.Z == 0)
            {
                ctx.Warn($"La región '{name}' tiene tamaño 0 y se ignora.");
                continue;
            }
            // Un tamaño negativo indica que la región se extiende hacia coordenadas menores.
            var min = new Int3(
                pos.X + (size.X < 0 ? size.X + 1 : 0),
                pos.Y + (size.Y < 0 ? size.Y + 1 : 0),
                pos.Z + (size.Z < 0 ? size.Z + 1 : 0));
            regions.Add(new Region(name, rc, min, new Int3(Math.Abs(size.X), Math.Abs(size.Y), Math.Abs(size.Z))));
        }
        if (regions.Count == 0) throw new NbtFormatException("El archivo .litematic no contiene regiones válidas.");

        var gMin = new Int3(regions.Min(r => r.Min.X), regions.Min(r => r.Min.Y), regions.Min(r => r.Min.Z));
        var gMax = new Int3(
            regions.Max(r => r.Min.X + r.Size.X - 1),
            regions.Max(r => r.Min.Y + r.Size.Y - 1),
            regions.Max(r => r.Min.Z + r.Size.Z - 1));

        var schem = new Schematic(gMax.X - gMin.X + 1, gMax.Y - gMin.Y + 1, gMax.Z - gMin.Z + 1)
        {
            SourceFormat = SchematicFormat.Litematica,
            DataVersion = root.TryGetInt("MinecraftDataVersion") ?? 0,
            // Las posiciones de las regiones son relativas al origen de la construcción.
            Origin = new Int3(-gMin.X, -gMin.Y, -gMin.Z),
        };
        if (schem.DataVersion == 0) schem.VersionHint = "Desconocida (Litematica v" + version + " sin MinecraftDataVersion)";

        if (root.TryGet<NbtCompound>("Metadata", out var meta))
        {
            schem.Name = meta.TryGetString("Name");
            schem.Author = meta.TryGetString("Author");
        }

        if (regions.Count > 1)
            ctx.Warn($"El archivo contiene {regions.Count} regiones; se han combinado en un único volumen de {schem.Width}x{schem.Height}x{schem.Length}.");

        for (int r = 0; r < regions.Count; r++)
        {
            var region = regions[r];
            var origin = region.Min - gMin;
            ReadRegionBlocks(schem, region, origin, ctx, r, regions.Count);

            if (region.Tag.TryGet<NbtList>("TileEntities", out var tes))
            {
                foreach (var t in tes.OfTagType<NbtCompound>())
                {
                    if (t.TryGetInt("x") is not int x || t.TryGetInt("y") is not int y || t.TryGetInt("z") is not int z)
                    {
                        ctx.Warn($"Entidad de bloque sin coordenadas en la región '{region.Name}'.");
                        continue;
                    }
                    var id = t.TryGetString("id") ?? "desconocido";
                    schem.BlockEntities.Add(new BlockEntityData(origin + new Int3(x, y, z), id, NbtHelpers.CopyWithout(t, "x", "y", "z")));
                }
            }

            if (region.Tag.TryGet<NbtList>("Entities", out var ents))
            {
                foreach (var e in ents.OfTagType<NbtCompound>())
                {
                    var p = NbtHelpers.TryReadDouble3(e["Pos"]) ?? default;
                    var pos = new Double3(p.X + origin.X, p.Y + origin.Y, p.Z + origin.Z);
                    schem.Entities.Add(new EntityData(pos, e.TryGetString("id") ?? "desconocido", e));
                }
            }

            if (region.Tag.TryGet<NbtList>("PendingBlockTicks", out var bt) && bt.Count > 0 ||
                region.Tag.TryGet<NbtList>("PendingFluidTicks", out var ft) && ft.Count > 0)
                ctx.Warn($"La región '{region.Name}' tiene ticks pendientes: no se conservan.");
        }

        return schem;
    }

    private static void ReadRegionBlocks(Schematic schem, Region region, Int3 origin, ImportContext ctx, int regionIndex, int regionCount)
    {
        var paletteTag = region.Tag.Get<NbtList>("BlockStatePalette");
        if (paletteTag.Count == 0) throw new NbtFormatException($"La región '{region.Name}' tiene la paleta vacía.");
        var map = new int[paletteTag.Count];
        int i = 0;
        foreach (var entry in paletteTag)
        {
            if (entry is not NbtCompound c) throw new NbtFormatException("Entrada de paleta no válida.");
            map[i++] = schem.AddToPalette(NbtHelpers.ReadPaletteState(c));
        }

        var states = region.Tag.Get<NbtLongArray>("BlockStates").Value;
        int bits = BitsFor(paletteTag.Count);
        var size = region.Size;
        long volume = (long)size.X * size.Y * size.Z;
        long requiredLongs = (volume * bits + 63) / 64;
        if (states.Length < requiredLongs)
            throw new NbtFormatException($"La región '{region.Name}' tiene {states.Length} longs; se necesitan {requiredLongs}.");

        var unpacker = new PackedLongArray(states, bits);
        long index = 0;
        for (int y = 0; y < size.Y; y++)
        {
            ctx.ThrowIfCancelled();
            ctx.Report($"Leyendo región {regionIndex + 1}/{regionCount}", (regionIndex + (double)y / size.Y) / regionCount);
            for (int z = 0; z < size.Z; z++)
            {
                for (int x = 0; x < size.X; x++, index++)
                {
                    int value = unpacker.Get(index);
                    if (value >= map.Length)
                        throw new NbtFormatException($"La región '{region.Name}' referencia el índice de paleta {value} (tamaño {map.Length}).");
                    int target = map[value];
                    if (target == 0) continue; // el aire no sobrescribe otras regiones
                    schem.SetPaletteIndex(origin.X + x, origin.Y + y, origin.Z + z, target);
                }
            }
        }
    }

    /// <summary>Bits por entrada que usa Litematica: mínimo 2.</summary>
    internal static int BitsFor(int paletteSize) => PackedLongArray.LitematicaBits(paletteSize);
}
