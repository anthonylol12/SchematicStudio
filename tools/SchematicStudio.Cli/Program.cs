using System.Diagnostics;
using SchematicStudio.BlockMatcher;
using SchematicStudio.ConversionEngine;
using SchematicStudio.Core.Model;
using SchematicStudio.Renderer3D.Meshing;
using SchematicStudio.SchematicReader;
using SchematicStudio.VersionDatabase;

// schstudio inspect <archivo|carpeta>... [--top N]
// schstudio versions
// schstudio convert <archivo> --to <versión> [--min 60] [--from <versión>]
// schstudio match <bloque> --to <versión>
// Ninguna orden modifica los archivos de entrada.

if (args.Length == 0) return Usage();

return args[0] switch
{
    "inspect" when args.Length >= 2 => Inspect(args[1..]),
    "versions" => Versions(),
    "convert" when args.Length >= 2 => Convert(args[1..]),
    "match" when args.Length >= 2 => Match(args[1..]),
    "export" when args.Length >= 2 => Export(args[1..]),
    "states" when args.Length >= 2 => States(args[1]),
    "verifyworld" when args.Length >= 6 => VerifyWorld(args[1..]),
    "dumpchunk" when args.Length >= 4 => DumpChunk(args[1], int.Parse(args[2]), int.Parse(args[3])),
    "dumpnbt" when args.Length >= 2 => DumpNbt(args[1]),
    "legacyids" when args.Length >= 2 => LegacyIds(args[1]),
    "findlegacy" when args.Length >= 9 => FindLegacy(args[1], int.Parse(args[2]), args[3..].Select(int.Parse).ToArray()),
    "compare" when args.Length >= 3 => CompareFiles(args[1], args[2]),
    "models" => ModelsReport(args[1..]),
    "legacyplace" when args.Length >= 6 => Legacy112.Place(args[1], int.Parse(args[2]), int.Parse(args[3]), int.Parse(args[4]), args[5]),
    "verifylegacy" when args.Length >= 6 => Legacy112.Verify(args[1], args[2], int.Parse(args[3]), int.Parse(args[4]), int.Parse(args[5])),
    "shapecheck" when args.Length >= 3 => ShapeCheck(args[1], args[2]),
    "showcase" when args.Length >= 2 => Showcase(args[1]),
    "demo" when args.Length >= 2 => DemoExport(args[1]),
    "validate" when args.Length >= 2 => Validate(args[1..]),
    "transform" when args.Length >= 3 => Transform(args[1..]),
    "orientset" when args.Length >= 3 => OrientSet(args[1], int.Parse(args[2])),
    _ => Usage(),
};

// Valida archivos sin modificarlos (bloques y propiedades frente a su versión, entidades de bloque, límites).
static int Validate(string[] paths)
{
    var db = BlockDatabaseBuilder.LoadOrBuildAsync(null).GetAwaiter().GetResult();
    int invalid = 0;
    foreach (var p in paths.SelectMany(p => Directory.Exists(p) ? Directory.GetFiles(p).Where(SchematicImporter.IsSupportedExtension) : [p]))
    {
        var r = SchematicStudio.FormatConverter.SchematicValidator.Validate(p, db);
        Console.WriteLine($"{Path.GetFileName(p)} [{r.Format} · {r.Version}]: {r.Summary}");
        foreach (var e in r.Errors) Console.WriteLine("  ✘ " + e);
        foreach (var w in r.Warnings) Console.WriteLine("  ! " + w);
        if (!r.IsValid) invalid++;
    }
    return invalid == 0 ? 0 : 1;
}

// Compara dos construcciones bloque a bloque (p. ej. nuestra exportación y la que vuelve a guardar WorldEdit).
// Los nombres se normalizan (grass→short_grass...) porque WorldEdit actualiza los datos a su versión al cargar.
static int CompareFiles(string expectedPath, string actualPath)
{
    var importer = new SchematicImporter();
    var e = importer.Import(expectedPath).Schematic;
    var a = importer.Import(actualPath).Schematic;
    Console.WriteLine($"Esperado {Path.GetFileName(expectedPath)}: {e.Width}×{e.Height}×{e.Length}, DataVersion {e.DataVersion}, {e.BlockEntities.Count} entidades de bloque");
    Console.WriteLine($"Leído    {Path.GetFileName(actualPath)}: {a.Width}×{a.Height}×{a.Length}, DataVersion {a.DataVersion}, {a.BlockEntities.Count} entidades de bloque");
    if ((e.Width, e.Height, e.Length) != (a.Width, a.Height, a.Length)) { Console.WriteLine("  ✘ Dimensiones distintas"); return 1; }
    long total = 0, same = 0;
    var diffs = new Dictionary<string, long>();
    BlockState Norm(BlockState s) => new(SchematicStudio.VersionDatabase.BlockRenames.Normalize(s.Name), s.Properties);
    for (int y = 0; y < e.Height; y++)
    for (int z = 0; z < e.Length; z++)
    for (int x = 0; x < e.Width; x++)
    {
        var es = Norm(e.GetBlock(x, y, z));
        var ac = Norm(a.GetBlock(x, y, z));
        if (es.IsEmpty && ac.IsEmpty) continue;
        total++;
        if (es == ac) { same++; continue; }
        // Propiedades que WorldEdit pueda completar con su valor por defecto no cuentan como error si el resto coincide.
        if (es.Name == ac.Name && es.Properties.All(p => ac.Properties.GetValueOrDefault(p.Key) == p.Value)) { same++; continue; }
        var k = $"{es} → {ac}";
        diffs[k] = diffs.GetValueOrDefault(k) + 1;
    }
    Console.WriteLine($"  Bloques idénticos: {same:N0} de {total:N0} ({100.0 * same / Math.Max(1, total):0.000} %)");
    foreach (var (k, v) in diffs.OrderByDescending(kv => kv.Value).Take(12)) Console.WriteLine($"  DIF {v,7:N0}  {k}");
    return diffs.Count == 0 ? 0 : 1;
}

// Diagnóstico: estructura de un archivo NBT cualquiera (o de una entrada dentro de un .jar: ruta.jar!interna).
/// <summary>Busca un id legacy en una caja de un mundo 1.12 (x0 y0 z0 x1 y1 z1) y muestra sus límites.</summary>
static int FindLegacy(string worldDir, int id, int[] b)
{
    var world = new AnvilWorld(Path.Combine(worldDir, "region"));
    int n = 0, minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
    for (int y = b[1]; y <= b[4]; y++)
    for (int z = b[2]; z <= b[5]; z++)
    for (int x = b[0]; x <= b[3]; x++)
    {
        if (world.GetLegacy(x, y, z) is not { } l || l.Id != id) continue;
        n++;
        minX = Math.Min(minX, x); minY = Math.Min(minY, y); minZ = Math.Min(minZ, z);
        maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y); maxZ = Math.Max(maxZ, z);
    }
    Console.WriteLine(n == 0 ? "ninguno" : $"{n} bloques id {id} entre ({minX},{minY},{minZ}) y ({maxX},{maxY},{maxZ})");
    return 0;
}

/// <summary>Histograma id:data de un .schematic legacy tal como lo leería WorldEdit 6.</summary>
static int LegacyIds(string path)
{
    var root = SchematicStudio.Core.Nbt.NbtSerializer.ReadFile(path).Root;
    var blocks = root.Get<SchematicStudio.Core.Nbt.NbtByteArray>("Blocks").Value;
    var data = root.Get<SchematicStudio.Core.Nbt.NbtByteArray>("Data").Value;
    byte[]? add = root.TryGet<SchematicStudio.Core.Nbt.NbtByteArray>("AddBlocks", out var a) ? a.Value : null;
    var counts = new SortedDictionary<(int, int), int>();
    for (int i = 0; i < blocks.Length; i++)
    {
        int id = blocks[i];
        if (add is not null) id |= ((i & 1) == 0 ? add[i >> 1] >> 4 : add[i >> 1] & 0x0F) << 8;
        if (id == 0) continue;
        var key = (id, (int)data[i]);
        counts[key] = counts.GetValueOrDefault(key) + 1;
    }
    foreach (var ((id, d), n) in counts)
        Console.WriteLine($"{id,4}:{d,-2} x{n,-5} {SchematicStudio.Core.Legacy.LegacyBlockMapping.Map(id, d)}");
    return 0;
}

static int DumpNbt(string spec)
{
    Stream stream;
    if (spec.Contains(".jar!"))
    {
        var parts = spec.Split(".jar!", 2);
        var zip = System.IO.Compression.ZipFile.OpenRead(parts[0] + ".jar");
        var ms = new MemoryStream();
        zip.GetEntry(parts[1])!.Open().CopyTo(ms);
        ms.Position = 0;
        stream = ms;
    }
    else stream = File.OpenRead(spec);
    var doc = SchematicStudio.Core.Nbt.NbtSerializer.Read(stream);
    Console.WriteLine($"Raíz «{doc.RootName}», compresión {doc.Compression}");
    DumpTag(doc.Root, "", 0);
    return 0;
}

static void DumpTag(SchematicStudio.Core.Nbt.NbtTag t, string indent, int depth)
{
    if (depth > 5) return;
    switch (t)
    {
        case SchematicStudio.Core.Nbt.NbtCompound c:
            foreach (var (k, v) in c.Take(25)) { Console.WriteLine($"{indent}{k}: {DescribeTag(v)}"); DumpTag(v, indent + "  ", depth + 1); }
            break;
        case SchematicStudio.Core.Nbt.NbtList l:
            foreach (var item in l.Take(depth < 2 ? 3 : 2)) { Console.WriteLine($"{indent}- {DescribeTag(item)}"); DumpTag(item, indent + "  ", depth + 1); }
            break;
    }
}

static string DescribeTag(SchematicStudio.Core.Nbt.NbtTag t) => t switch
{
    SchematicStudio.Core.Nbt.NbtString s => $"\"{s.Value}\"",
    SchematicStudio.Core.Nbt.NbtList l => $"List<{l.ElementType}>[{l.Count}]",
    SchematicStudio.Core.Nbt.NbtLongArray a => $"long[{a.Value.Length}]",
    SchematicStudio.Core.Nbt.NbtIntArray a => $"int[{a.Value.Length}]",
    SchematicStudio.Core.Nbt.NbtByteArray a => $"byte[{a.Value.Length}]",
    SchematicStudio.Core.Nbt.NbtCompound c => $"{{{c.Count}}}",
    _ when SchematicStudio.Core.Nbt.NbtTag.TryGetInteger(t, out var v) => $"{t.TagType} {v}",
    _ => t.TagType.ToString(),
};

// Diagnóstico: estructura NBT de un chunk de una región (claves y tipos, sin arrays grandes).
static int DumpChunk(string regionFile, int cx, int cz)
{
    var region = File.ReadAllBytes(regionFile);
    int idx = ((cx & 31) + (cz & 31) * 32) * 4;
    int offset = (region[idx] << 16 | region[idx + 1] << 8 | region[idx + 2]) * 4096;
    if (offset == 0) { Console.WriteLine("Chunk no guardado."); return 1; }
    int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(region.AsSpan(offset));
    Console.WriteLine($"Compresión: {region[offset + 4]}, longitud {length}");
    var root = SchematicStudio.Core.Nbt.NbtSerializer.Read(new MemoryStream(region, offset + 5, length - 1)).Root;
    void Dump(SchematicStudio.Core.Nbt.NbtTag t, string indent, int depth)
    {
        if (depth > 5) return;
        switch (t)
        {
            case SchematicStudio.Core.Nbt.NbtCompound c:
                foreach (var (k, v) in c.Take(25)) { Console.WriteLine($"{indent}{k}: {Describe(v)}"); Dump(v, indent + "  ", depth + 1); }
                break;
            case SchematicStudio.Core.Nbt.NbtList l:
                foreach (var item in l.Take(depth < 2 ? 3 : 2)) { Console.WriteLine($"{indent}- {Describe(item)}"); Dump(item, indent + "  ", depth + 1); }
                break;
        }
    }
    static string Describe(SchematicStudio.Core.Nbt.NbtTag t) => t switch
    {
        SchematicStudio.Core.Nbt.NbtString s => $"\"{s.Value}\"",
        SchematicStudio.Core.Nbt.NbtList l => $"List<{l.ElementType}>[{l.Count}]",
        SchematicStudio.Core.Nbt.NbtLongArray a => $"long[{a.Value.Length}]",
        SchematicStudio.Core.Nbt.NbtIntArray a => $"int[{a.Value.Length}]",
        SchematicStudio.Core.Nbt.NbtByteArray a => $"byte[{a.Value.Length}]",
        SchematicStudio.Core.Nbt.NbtCompound c => $"{{{c.Count}}}",
        _ when SchematicStudio.Core.Nbt.NbtTag.TryGetInteger(t, out var v) => $"{t.TagType} {v}",
        _ => t.TagType.ToString(),
    };
    Dump(root, "", 0);
    return 0;
}

// Estados de bloque distintos tal como están escritos en el archivo (nombres de su versión).
static int States(string file)
{
    var s = new SchematicImporter().Import(file).Schematic;
    var counts = s.Blocks.CountUsage(s.Palette.Count);
    foreach (var (state, i) in s.Palette.Select((p, i) => (p, i)))
        if (!state.IsEmpty && counts[i] > 0) Console.WriteLine(state);
    return 0;
}

// Compara una construcción exportada con los bloques que el juego ha guardado en un mundo (región Anvil).
static int VerifyWorld(string[] a)
{
    // 26.x guarda la superficie en dimensions/minecraft/overworld/region; versiones anteriores, en region/.
    var regionDir = Directory.Exists(Path.Combine(a[0], "dimensions", "minecraft", "overworld", "region"))
        ? Path.Combine(a[0], "dimensions", "minecraft", "overworld", "region")
        : Path.Combine(a[0], "region");
    var world = new AnvilWorld(regionDir);
    var s = new SchematicImporter().Import(a[1]).Schematic;
    int ox = int.Parse(a[2]), oy = int.Parse(a[3]), oz = int.Parse(a[4]);
    // Propiedades que el juego recalcula al colocar según los vecinos (no son errores de exportación).
    var recalculated = a.Contains("--strict") ? new HashSet<string>() : new HashSet<string> { "shape", "north", "south", "east", "west", "up", "down", "distance", "snowy", "attached", "bottom", "bloom", "tip", "thickness", "hanging" };
    long checkedCount = 0, exact = 0, sameName = 0, unloaded = 0;
    var nameDiffs = new Dictionary<string, long>();
    var propDiffs = new Dictionary<string, long>();
    for (int y = 0; y < s.Height; y++)
    for (int z = 0; z < s.Length; z++)
    for (int x = 0; x < s.Width; x++)
    {
        var expected = s.GetBlock(x, y, z);
        if (expected.Name == "minecraft:structure_void") continue;
        var actual = world.GetBlock(ox + x, oy + y, oz + z);
        if (actual is null) { unloaded++; continue; }
        checkedCount++;
        if (expected == actual) { exact++; sameName++; continue; }
        if (expected.Name != actual.Name && !(expected.IsAir && actual.IsAir))
        {
            if (nameDiffs.Values.Sum() < 3) Console.WriteLine($"  ejemplo en ({ox + x} {oy + y} {oz + z}): se esperaba {expected} y el mundo tiene {actual}");
            var k = $"{expected.Name} → {actual.Name}";
            nameDiffs[k] = nameDiffs.GetValueOrDefault(k) + 1;
            continue;
        }
        sameName++;
        bool ok = true;
        foreach (var (key, value) in expected.Properties)
        {
            if (recalculated.Contains(key)) continue;
            if (actual.Properties.TryGetValue(key, out var av) && av != value)
            {
                var k = $"{expected.Path}[{key}={value}] → {av}";
                propDiffs[k] = propDiffs.GetValueOrDefault(k) + 1;
                ok = false;
            }
        }
        if (ok) exact++;
    }
    Console.WriteLine($"{Path.GetFileName(a[1])}: {checkedCount:N0} posiciones comparadas ({world.ChunksRead} chunks, {unloaded:N0} sin cargar)");
    Console.WriteLine($"  Bloque correcto: {sameName:N0} ({100.0 * sameName / Math.Max(1, checkedCount):0.000} %) · estado correcto: {exact:N0} ({100.0 * exact / Math.Max(1, checkedCount):0.000} %)");
    foreach (var (k, v) in nameDiffs.OrderByDescending(kv => kv.Value).Take(15)) Console.WriteLine($"  BLOQUE   {v,8:N0}  {k}");
    foreach (var (k, v) in propDiffs.OrderByDescending(kv => kv.Value).Take(15)) Console.WriteLine($"  PROPIED. {v,8:N0}  {k}");
    return nameDiffs.Count == 0 && propDiffs.Count == 0 ? 0 : 1;
}

// orientset <salida.nbt> <dataVersion>: estructura de prueba con bloques orientables en todas sus variantes,
// cada uno sobre su soporte, para comparar los giros y reflejos con los de Minecraft.
static int OrientSet(string output, int dataVersion)
{
    var dirs = new[] { "north", "east", "south", "west" };
    var states = new List<(string State, string? Behind, bool Upper)>();
    void Add(string s, string? behind = null) => states.Add((s, behind, false));
    foreach (var f in dirs)
    {
        foreach (var half in new[] { "bottom", "top" })
        foreach (var shape in new[] { "straight", "inner_left", "inner_right", "outer_left", "outer_right" })
            Add($"oak_stairs[facing={f},half={half},shape={shape},waterlogged=false]");
        foreach (var hinge in new[] { "left", "right" })
            states.Add(($"oak_door[facing={f},half=lower,hinge={hinge},open=false,powered=false]", null, true));
        Add($"chest[facing={f},type=single,waterlogged=false]");
        states.Add(($"chest[facing={f},type=left,waterlogged=false]", "pair", false)); // con su mitad derecha al lado
        Add($"oak_wall_sign[facing={f},waterlogged=false]", f);
        Add($"ladder[facing={f},waterlogged=false]", f);
        Add($"wall_torch[facing={f}]", f);
        Add($"white_wall_banner[facing={f}]", f);
        Add($"lever[face=wall,facing={f},powered=false]", f);
        Add($"lever[face=floor,facing={f},powered=false]");
        Add($"stone_button[face=wall,facing={f},powered=false]", f);
        Add($"oak_button[face=wall,facing={f},powered=false]", f);
        Add($"repeater[delay=1,facing={f},locked=false,powered=false]");
        Add($"comparator[facing={f},mode=compare,powered=false]");
        Add($"oak_fence_gate[facing={f},in_wall=false,open=false,powered=false]");
        Add($"oak_trapdoor[facing={f},half=bottom,open=true,powered=false,waterlogged=false]");
        Add($"bell[attachment=floor,facing={f},powered=false]");
        Add($"anvil[facing={f}]");
        Add($"hopper[enabled=true,facing={f}]");
        Add($"red_bed[facing={f},occupied=false,part=foot]");
        Add($"jigsaw[orientation={f}_up]");
        Add($"carved_pumpkin[facing={f}]");
        Add($"furnace[facing={f},lit=false]");
        Add($"observer[facing={f},powered=false]");
        Add($"oak_log[axis={(f is "north" or "south" ? "z" : "x")}]");
    }
    for (int r = 0; r < 16; r++) { Add($"oak_sign[rotation={r},waterlogged=false]"); Add($"skeleton_skull[powered=false,rotation={r}]"); Add($"white_banner[rotation={r}]"); }
    foreach (var shape in new[] { "north_south", "east_west", "ascending_east", "ascending_west", "ascending_north", "ascending_south", "south_east", "south_west", "north_west", "north_east" })
        Add($"rail[shape={shape},waterlogged=false]");
    Add("oak_fence[east=true,north=true,south=false,west=false,waterlogged=false]");
    Add("glass_pane[east=false,north=true,south=false,west=true,waterlogged=false]");
    Add("cobblestone_wall[east=low,north=tall,south=none,up=true,west=none,waterlogged=false]");
    Add("redstone_wire[east=side,north=up,power=0,south=none,west=none]");
    Add("vine[east=false,north=true,south=false,up=false,west=false]", "north");
    Add("end_rod[facing=up]"); Add("end_rod[facing=east]");

    const int step = 3;
    int perRow = 16, rows = (states.Count + perRow - 1) / perRow;
    var s = new Schematic(perRow * step + 2, 4, rows * step + 2) { DataVersion = dataVersion };
    var stone = BlockState.Parse("stone");
    for (int x = 0; x < s.Width; x++) for (int z = 0; z < s.Length; z++) s.SetBlock(x, 0, z, stone);
    for (int i = 0; i < states.Count; i++)
    {
        int x = 1 + (i % perRow) * step, z = 1 + (i / perRow) * step;
        var (state, behind, upper) = states[i];
        var parsed = BlockState.Parse(state);
        s.SetBlock(x, 1, z, parsed);
        if (upper) s.SetBlock(x, 2, z, new BlockState(parsed.Name, parsed.Properties.Select(p => p.Key == "half" ? new KeyValuePair<string, string>("half", "upper") : p)));
        if (behind == "pair")
        {
            // Cofre doble: la mitad «right» está en la dirección horaria respecto a la orientación de la mitad «left».
            var facing = parsed.Properties["facing"];
            var (px, pz) = facing switch { "north" => (1, 0), "east" => (0, 1), "south" => (-1, 0), _ => (0, -1) };
            s.SetBlock(x + px, 1, z + pz, new BlockState(parsed.Name, parsed.Properties.Select(p => p.Key == "type" ? new KeyValuePair<string, string>("type", "right") : p)));
        }
        else if (behind is not null)
        {
            var (dx, dz) = behind switch { "north" => (0, 1), "south" => (0, -1), "east" => (-1, 0), _ => (1, 0) };
            s.SetBlock(x + dx, 1, z + dz, stone);
        }
    }
    var db = LoadDb();
    var version = db.ForDataVersion(dataVersion)!;
    var plan = SchematicStudio.FormatConverter.SchematicExporter.Plan(new SchematicStudio.FormatConverter.ExportRequest
    {
        Source = s, SourceVersion = version, TargetVersion = version, Format = SchematicStudio.FormatConverter.ExportFormat.StructureNbt,
    }, db);
    foreach (var w in plan.Warnings) Console.WriteLine("  AVISO: " + w);
    var result = SchematicStudio.FormatConverter.SchematicExporter.Export(plan, output);
    Console.WriteLine($"{states.Count} estados → {Path.GetFileName(result.Path)} {s.Width}×{s.Height}×{s.Length} ({version.Id}) · {(result.Verified ? "VERIFICADO" : "DIFERENCIAS")}");
    return 0;
}

// transform <entrada> <salida.nbt> [--rotate 1|2|3] [--mirror X|Z]: aplica el reflejo y después el giro (como Minecraft)
// y escribe una estructura .nbt en la misma versión que el original.
static int Transform(string[] a)
{
    var db = LoadDb();
    var s = new SchematicImporter().Import(a[0]).Schematic;
    if (Option(a, "--mirror") is { } m) s = SchematicStudio.TransformEngine.SchematicTransform.Mirror(s, m.ToUpperInvariant() == "Z" ? SchematicStudio.TransformEngine.MirrorAxis.Z : SchematicStudio.TransformEngine.MirrorAxis.X);
    if (Option(a, "--rotate") is { } r) s = SchematicStudio.TransformEngine.SchematicTransform.Rotate(s, int.Parse(r));
    var version = db.ForDataVersion(s.DataVersion)!;
    var plan = SchematicStudio.FormatConverter.SchematicExporter.Plan(new SchematicStudio.FormatConverter.ExportRequest
    {
        Source = s, SourceVersion = version, TargetVersion = version, Format = SchematicStudio.FormatConverter.ExportFormat.StructureNbt,
    }, db);
    var result = SchematicStudio.FormatConverter.SchematicExporter.Export(plan, a[1]);
    Console.WriteLine($"{Path.GetFileName(a[0])} → {Path.GetFileName(result.Path)}: {s.Width}×{s.Height}×{s.Length} ({version.Id}) · {(result.Verified ? "VERIFICADO" : "DIFERENCIAS")}");
    return result.Verified ? 0 : 1;
}

static int Export(string[] a)
{
    var db = LoadDb();
    var s = new SchematicImporter().Import(a[0]).Schematic;
    var target = db.Find(Option(a, "--to") ?? "") ?? throw new ArgumentException("Versión de destino desconocida.");
    var format = Enum.Parse<SchematicStudio.FormatConverter.ExportFormat>(Option(a, "--format") ?? "SpongeV3", ignoreCase: true);
    var output = Option(a, "--out") ?? throw new ArgumentException("Falta --out.");
    var source = Option(a, "--from") is { } f ? db.Find(f)! : db.ForDataVersion(s.DataVersion)!;
    // --origin x,y,z: punto de pegado relativo a la esquina de la construcción.
    if (Option(a, "--origin") is { } o)
    {
        var p = o.Split(',').Select(int.Parse).ToArray();
        s.Origin = new Int3(p[0], p[1], p[2]);
    }
    var request = new SchematicStudio.FormatConverter.ExportRequest
    {
        Source = s, SourceVersion = source, TargetVersion = target, Format = format,
        IncludeAir = !a.Contains("--no-air"),
        ApproximateUnmatched = !a.Contains("--no-approx"),
        // --rules archivo.json: reglas de sustitución (por defecto, las del usuario).
        ConversionOptions = new ConversionOptions { MinSimilarity = double.Parse(Option(a, "--min") ?? "60") / 100, Rules = SubstitutionRuleSet.Load(Option(a, "--rules")) },
    };
    var sw = Stopwatch.StartNew();
    var plan = SchematicStudio.FormatConverter.SchematicExporter.Plan(request, db);
    foreach (var e in plan.Errors) Console.WriteLine($"  ERROR: {e}");
    if (!plan.CanExport) return 1;
    var result = SchematicStudio.FormatConverter.SchematicExporter.Export(plan, output);
    Console.WriteLine($"{Path.GetFileName(a[0])} ({source.Id}) → {Path.GetFileName(result.Path)} [{format}, {target.Id}] {result.FileSize / 1024.0:N0} KB en {sw.ElapsedMilliseconds:N0} ms · " +
                      (result.Verified ? "VERIFICADO" : $"{result.Mismatches:N0} DIFERENCIAS") + $" · perdidos {plan.LostBlocks:N0}");
    foreach (var i in plan.Info) Console.WriteLine($"    {i}");
    foreach (var w in plan.Warnings) Console.WriteLine($"    AVISO: {w}");
    if (!result.Verified) foreach (var n in result.VerificationNotes) Console.WriteLine($"    {n}");
    return result.Verified ? 0 : 1;
}

static int Usage()
{
    Console.WriteLine("""
        Uso:
          schstudio inspect <archivo|carpeta>... [--top N]
          schstudio versions
          schstudio convert <archivo> --to <versión> [--min 60] [--from <versión>]
          schstudio match <bloque> --to <versión>
        """);
    return 2;
}

static string? Option(string[] a, string name) { int i = Array.IndexOf(a, name); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }

static BlockDatabase LoadDb()
{
    var sw = Stopwatch.StartNew();
    var db = BlockDatabaseBuilder.LoadOrBuild(new Progress<DatabaseBuildProgress>(p => Console.Error.WriteLine($"  {p.Stage}")));
    db.RegisterVersionNames();
    Console.Error.WriteLine($"Base de datos: {db.Versions.Count} versiones, {db.Visuals.Count} colores ({db.VisualsSource}) en {sw.ElapsedMilliseconds} ms");
    return db;
}

static int Versions()
{
    var db = LoadDb();
    foreach (var v in db.Versions)
        Console.WriteLine($"  {v.Id,-16} DataVersion {v.DataVersion,5}  {v.Blocks.Count,5} bloques  {(v.IsLegacy ? "legacy" : "")}  {v.Source}");
    return 0;
}

static int Match(string[] a)
{
    var db = LoadDb();
    var target = db.Find(Option(a, "--to") ?? "") ?? throw new ArgumentException("Versión de destino desconocida.");
    var name = BlockState.NormalizeName(a[0]);
    var v = db.Visual(name);
    Console.WriteLine($"{name}: {(v is null ? "sin datos visuales" : $"{v.Hex} contraste {v.Contrast:0.0} ({v.Texture})")} · forma {BlockShape.Classify(name)} · existe en {target.Id}: {target.Contains(name)}");
    foreach (var c in new BlockSimilarity(db).FindCandidates(name, target, 12))
        Console.WriteLine($"  {c.Percent,3} %  ΔE {c.DeltaE,5:0.0}  {c.Name,-40} {db.Visual(c.Name)?.Hex}");
    return 0;
}

static int Convert(string[] a)
{
    var db = LoadDb();
    var result = new SchematicImporter().Import(a[0]);
    var s = result.Schematic;
    var target = db.Find(Option(a, "--to") ?? "") ?? throw new ArgumentException("Versión de destino desconocida. Usa «schstudio versions».");
    var source = Option(a, "--from") is { } f ? db.Find(f)! : db.ForDataVersion(s.DataVersion)!;
    double min = double.Parse(Option(a, "--min") ?? "60") / 100;

    if (!target.IsLegacy) db.EnsureSchema(target, out _);
    var sw = Stopwatch.StartNew();
    var conv = VersionConversion.Run(s, source, target, db, new ConversionOptions { MinSimilarity = min, Rules = SubstitutionRuleSet.Load() });
    var sum = conv.Summary();
    Console.WriteLine($"{Path.GetFileName(a[0])}: {source.Id} (DataVersion {s.DataVersion}) → {target.Id} · similitud mínima {min:P0} · {sw.ElapsedMilliseconds} ms");
    Console.WriteLine($"  {sum.TotalBlocks:N0} bloques · conservados {sum.Kept:N0} · sustituidos {sum.Replaced:N0} · sin equivalencia {sum.NoEquivalent:N0} · {sum.ConvertedPercent:0.0} % convertido");
    foreach (var e in conv.Entries.Where(e => e.Changed))
        Console.WriteLine($"  {e.Status,-13} {e.Count,9:N0}  {e.Original,-38} → {e.Replacement ?? "(revisar)",-38} {e.Note}");

    // Verificación: todo bloque de la construcción convertida existe en el destino o está marcado para revisión.
    var pending = conv.Entries.Where(e => e.NeedsReview).Select(e => e.Original).ToHashSet();
    var invalid = conv.Converted.Palette.Where(p => !p.IsEmpty && !target.Contains(p.Name) && !pending.Contains(p.Name)).ToList();
    Console.WriteLine(invalid.Count == 0
        ? "  ✔ Todos los bloques resultantes existen en la versión de destino (salvo los marcados para revisión)."
        : $"  ✘ Bloques inválidos en el resultado: {string.Join(", ", invalid)}");
    return invalid.Count == 0 ? 0 : 1;
}

static int Inspect(string[] a)
{
    int top = int.Parse(Option(a, "--top") ?? "8");
    var inputs = a.Where((x, i) => x != "--top" && (i == 0 || a[i - 1] != "--top")).ToList();
    var files = inputs.SelectMany(p => Directory.Exists(p)
            ? Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).Where(SchematicImporter.IsSupportedExtension)
            : [p]).ToList();

    try { LoadDb(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // nombres de versión instalados
    var importer = new SchematicImporter();
    int failures = 0;
    foreach (var file in files)
    {
        Console.WriteLine(new string('─', 80));
        Console.WriteLine(file);
        try
        {
            var r = importer.Import(file);
            var s = r.Schematic;
            var an = r.Analysis;
            Console.WriteLine($"  Formato:     {SchematicFormatInfo.DisplayName(s.SourceFormat)} ({r.Compression})");
            Console.WriteLine($"  Versión:     {an.VersionDescription}");
            Console.WriteLine($"  Dimensiones: {an.Width} × {an.Height} × {an.Length}  (volumen {an.Volume:N0})");
            Console.WriteLine($"  Bloques:     {an.TotalBlocks:N0} · aire {an.AirCount:N0} · void {an.StructureVoidCount:N0}");
            Console.WriteLine($"  Tipos/estados: {an.BlockTypes.Count} / {an.DistinctStates}");
            Console.WriteLine($"  Importación: {r.Duration.TotalMilliseconds:N0} ms");
            var sw = Stopwatch.StartNew();
            var palette = SectionMeshBuilder.ResolvePalette(s);
            long faces = 0; int sections = 0;
            foreach (var sec in SectionMeshBuilder.EnumerateSections(s, palette)) { faces += SectionMeshBuilder.Build(s, palette, sec).FaceCount; sections++; }
            Console.WriteLine($"  Malla: {sections:N0} secciones, {faces:N0} caras en {sw.ElapsedMilliseconds:N0} ms (1 hilo)");
            foreach (var t in an.BlockTypes.Take(top)) Console.WriteLine($"    {t.Count,10:N0}  {t.Percent,5:0.0}%  {t.Name}");
            foreach (var w in r.Warnings) Console.WriteLine($"  AVISO: {w}");
        }
        catch (Exception ex)
        {
            failures++;
            Console.WriteLine($"  ERROR ({ex.GetType().Name}): {ex.Message}");
        }
    }
    Console.WriteLine(new string('─', 80));
    Console.WriteLine($"{files.Count - failures}/{files.Count} archivos importados correctamente.");
    return failures == 0 ? 0 : 1;
}

// models [estado...]: carga los modelos del .jar más reciente e indica qué bloques no tienen modelo (se dibujan como caja).
static int ModelsReport(string[] states)
{
    var jars = BlockDatabaseBuilder.FindClientJars();
    var db = LoadDb();
    var jar = jars.FirstOrDefault(j => Path.GetFileNameWithoutExtension(j) == db.VisualsSource) ?? jars[0];
    var lib = SchematicStudio.BlockModels.BlockModelLibrary.Load(jar);
    Console.WriteLine($"{lib.Source}: {lib.BlockStateCount} bloques, {lib.ModelCount} modelos, {lib.TileCount} teselas");
    if (states.Length > 0)
    {
        foreach (var s in states.Where(x => !x.StartsWith("--")))
        {
            var m = lib.Get(BlockState.Parse(s));
            Console.WriteLine($"  {s}: {(m is null ? "SIN MODELO" : $"{m.Quads.Count} caras, ocluye={m.Occludes}")}");
            if (m is not null && states.Contains("--quads"))
                foreach (var q in m.Quads)
                    Console.WriteLine($"     {q.Normal,-5} tesela {q.Tile,4} {q.Kind,-11} y {q.Positions.Min(p => p.Y):0.###}..{q.Positions.Max(p => p.Y):0.###}  x {q.Positions.Min(p => p.X):0.###}..{q.Positions.Max(p => p.X):0.###}  z {q.Positions.Min(p => p.Z):0.###}..{q.Positions.Max(p => p.Z):0.###}");
        }
        return 0;
    }
    var version = db.Versions.Where(v => !v.IsLegacy).MaxBy(v => v.DataVersion)!;
    var missing = version.Blocks.Where(b => !b.EndsWith("air") && b != "minecraft:structure_void" && lib.Get(BlockState.Parse(b)) is null).OrderBy(b => b).ToList();
    Console.WriteLine($"Sin modelo ({missing.Count}): {string.Join(", ", missing)}");
    return 0;
}

// showcase <salida.schem>: bloques que el juego dibuja como entidad (cofres, shulker, cabezas, estandartes…) para revisarlos en el visor.
static int Showcase(string output)
{
    var s = new Schematic(20, 4, 14) { DataVersion = 4671 };
    var stone = BlockState.Parse("stone_bricks");
    for (int x = 0; x < s.Width; x++) for (int z = 0; z < s.Length; z++) s.SetBlock(x, 0, z, stone);
    string[] dirs = ["north", "east", "south", "west"];
    for (int i = 0; i < 4; i++)
    {
        s.SetBlock(1 + i * 2, 1, 1, BlockState.Parse($"chest[facing={dirs[i]},type=single,waterlogged=false]"));
        s.SetBlock(1 + i * 2, 1, 3, BlockState.Parse($"{(i % 2 == 0 ? "trapped_chest" : "ender_chest")}[facing={dirs[i]},type=single,waterlogged=false]"));
        s.SetBlock(1 + i * 2, 1, 5, BlockState.Parse($"{new[] { "copper_chest", "exposed_copper_chest", "weathered_copper_chest", "oxidized_copper_chest" }[i]}[facing=south,type=single,waterlogged=false]"));
    }
    s.SetBlock(10, 1, 1, BlockState.Parse("chest[facing=south,type=left,waterlogged=false]"));
    s.SetBlock(11, 1, 1, BlockState.Parse("chest[facing=south,type=right,waterlogged=false]"));
    string[] colors = ["", "red_", "blue_", "lime_", "black_", "white_"];
    string[] facings = ["up", "north", "east", "down", "south", "west"];
    for (int i = 0; i < colors.Length; i++) s.SetBlock(1 + i * 2, 1, 7, BlockState.Parse($"{colors[i]}shulker_box[facing={facings[i]}]"));
    string[] heads = ["skeleton_skull", "wither_skeleton_skull", "zombie_head", "creeper_head", "player_head", "piglin_head"];
    for (int i = 0; i < heads.Length; i++)
    {
        s.SetBlock(1 + i * 2, 1, 9, BlockState.Parse($"{heads[i]}[powered=false,rotation={i * 2}]"));
        var wall = heads[i].Replace("_skull", "_wall_skull").Replace("_head", "_wall_head");
        s.SetBlock(1 + i * 2, 2, 13, stone);
        s.SetBlock(1 + i * 2, 2, 12, BlockState.Parse($"{wall}[facing=north,powered=false]"));
    }
    string[] dyes = ["white", "red", "blue", "yellow", "lime", "black"];
    for (int i = 0; i < dyes.Length; i++)
    {
        s.SetBlock(14, 1, 1 + i * 2, BlockState.Parse($"{dyes[i]}_banner[rotation={i * 2}]"));
        s.SetBlock(19, 3, 1 + i * 2, stone);
        s.SetBlock(18, 3, 1 + i * 2, BlockState.Parse($"{dyes[i]}_wall_banner[facing=west]"));
    }
    s.SetBlock(16, 1, 12, BlockState.Parse("decorated_pot[cracked=false,facing=north,waterlogged=false]"));
    s.SetBlock(12, 1, 3, BlockState.Parse("oak_sign[rotation=0,waterlogged=false]"));
    s.SetBlock(12, 1, 5, BlockState.Parse("red_bed[facing=south,occupied=false,part=foot]"));
    s.SetBlock(12, 1, 6, BlockState.Parse("red_bed[facing=south,occupied=false,part=head]"));
    s.SetBlock(16, 1, 3, BlockState.Parse("conduit[waterlogged=false]"));
    s.SetBlock(16, 1, 6, BlockState.Parse("dragon_head[powered=false,rotation=0]"));
    s.SetBlock(16, 1, 9, BlockState.Parse("copper_golem_statue[copper_golem_pose=standing,facing=south,waterlogged=false]"));
    s.SetBlock(17, 1, 9, BlockState.Parse("oxidized_copper_golem_statue[copper_golem_pose=standing,facing=south,waterlogged=false]"));
    s.SetBlock(12, 1, 8, BlockState.Parse("copper_golem_statue[copper_golem_pose=sitting,facing=south,waterlogged=false]"));
    s.SetBlock(17, 1, 4, BlockState.Parse("exposed_copper_golem_statue[copper_golem_pose=running,facing=south,waterlogged=false]"));
    s.SetBlock(17, 1, 6, BlockState.Parse("weathered_copper_golem_statue[copper_golem_pose=star,facing=south,waterlogged=false]"));
    // Dibujos de estandartes (formato 1.20.5+) y fragmentos de vasija, guardados en la entidad de bloque.
    SchematicStudio.Core.Nbt.NbtCompound Pattern(string p, string c) => new() { ["pattern"] = new SchematicStudio.Core.Nbt.NbtString("minecraft:" + p), ["color"] = new SchematicStudio.Core.Nbt.NbtString(c) };
    void Patterns(int x, int y, int z, string id, params SchematicStudio.Core.Nbt.NbtCompound[] list) =>
        s.BlockEntities.Add(new BlockEntityData(new Int3(x, y, z), id, new SchematicStudio.Core.Nbt.NbtCompound { ["patterns"] = new SchematicStudio.Core.Nbt.NbtList(SchematicStudio.Core.Nbt.NbtTagType.Compound, list) }));
    Patterns(14, 1, 3, "minecraft:banner", Pattern("stripe_top", "black"), Pattern("cross", "yellow"));
    Patterns(14, 1, 5, "minecraft:banner", Pattern("creeper", "lime"), Pattern("border", "black"));
    Patterns(18, 3, 1, "minecraft:banner", Pattern("half_horizontal", "blue"), Pattern("circle", "red"));
    Patterns(18, 3, 7, "minecraft:banner", Pattern("triangles_bottom", "red"), Pattern("skull", "white"));
    s.BlockEntities.Add(new BlockEntityData(new Int3(16, 1, 12), "minecraft:decorated_pot", new SchematicStudio.Core.Nbt.NbtCompound
    {
        ["sherds"] = new SchematicStudio.Core.Nbt.NbtList(SchematicStudio.Core.Nbt.NbtTagType.String,
            [new SchematicStudio.Core.Nbt.NbtString("minecraft:heart_pottery_sherd"), new SchematicStudio.Core.Nbt.NbtString("minecraft:skull_pottery_sherd"),
             new SchematicStudio.Core.Nbt.NbtString("minecraft:prize_pottery_sherd"), new SchematicStudio.Core.Nbt.NbtString("minecraft:angler_pottery_sherd")]),
    }));
    // Agua y cristal tintado para comprobar el orden de lo translúcido.
    for (int x = 8; x < 13; x++) for (int z = 9; z < 13; z++) s.SetBlock(x, 1, z, BlockState.Parse("water[level=0]"));
    string[] glass = ["red", "lime", "blue", "yellow"];
    for (int i = 0; i < 4; i++) s.SetBlock(9 + i, 2, 10, BlockState.Parse($"{glass[i]}_stained_glass"));
    var db = LoadDb();
    var version = db.ForDataVersion(s.DataVersion)!;
    var plan = SchematicStudio.FormatConverter.SchematicExporter.Plan(new SchematicStudio.FormatConverter.ExportRequest
    {
        Source = s, SourceVersion = version, TargetVersion = version, Format = SchematicStudio.FormatConverter.ExportFormat.SpongeV3,
    }, db);
    var result = SchematicStudio.FormatConverter.SchematicExporter.Export(plan, output);
    Console.WriteLine($"{Path.GetFileName(result.Path)} · {(result.Verified ? "VERIFICADO" : "DIFERENCIAS")}");
    return 0;
}

// shapecheck <esperado> <leído>: en vallas, paneles, muros, redstone, escaleras y cofres con el mismo nombre,
// cuántas propiedades que dependen de los vecinos coinciden (para comprobar el cálculo de las formas legacy).
static int ShapeCheck(string expectedPath, string actualPath)
{
    var importer = new SchematicImporter();
    var e = importer.Import(expectedPath).Schematic;
    var a = importer.Import(actualPath).Schematic;
    string[] keys = ["north", "east", "south", "west", "up", "shape", "type"];
    bool Interesting(string n) => n.EndsWith("_fence") || n.EndsWith("glass_pane") || n == "minecraft:iron_bars" || (n.EndsWith("_wall") && !n.Contains("sign") && !n.Contains("banner") && !n.Contains("torch"))
        || n == "minecraft:redstone_wire" || n.EndsWith("_stairs") || n is "minecraft:chest" or "minecraft:trapped_chest";
    var stats = new SortedDictionary<string, (long Ok, long Total)>();
    var examples = new Dictionary<string, long>();
    int shown = 0;
    for (int y = 0; y < e.Height; y++)
    for (int z = 0; z < e.Length; z++)
    for (int x = 0; x < e.Width; x++)
    {
        var x1 = e.GetBlock(x, y, z);
        if (!Interesting(x1.Name)) continue;
        var y1 = a.GetBlock(x, y, z);
        if (y1.Name != x1.Name) continue;
        var family = x1.Name.EndsWith("_stairs") ? "escaleras" : x1.Name.EndsWith("_fence") ? "vallas" : x1.Name.Contains("pane") || x1.Name.EndsWith("bars") ? "paneles" : x1.Name.EndsWith("_wall") ? "muros" : x1.Name.EndsWith("wire") ? "redstone" : "cofres";
        bool ok = true;
        foreach (var k in keys)
        {
            if (!x1.Properties.TryGetValue(k, out var ev)) continue;
            var av = y1.Properties.GetValueOrDefault(k, "(falta)");
            if (av != ev) { ok = false; var ex = $"{family} {k}: {ev} → {av}"; examples[ex] = examples.GetValueOrDefault(ex) + 1;
                if (shown++ < 6 && k is "north" or "east" or "south" or "west") { var (dx, dz) = k switch { "north" => (0, -1), "south" => (0, 1), "east" => (1, 0), _ => (-1, 0) }; Console.WriteLine($"    ({x},{y},{z}) {x1.Path} {k}={ev}, vecino: {(e.Contains(x + dx, y, z + dz) ? e.GetBlock(x + dx, y, z + dz).ToString() : "fuera")}"); } }
        }
        var s = stats.GetValueOrDefault(family);
        stats[family] = (s.Ok + (ok ? 1 : 0), s.Total + 1);
    }
    foreach (var (k, (ok, total)) in stats) Console.WriteLine($"  {k,-10} {ok,8:N0} de {total,8:N0} correctos ({100.0 * ok / Math.Max(1, total):0.0} %)");
    foreach (var (k, v) in examples.OrderByDescending(kv => kv.Value).Take(14)) Console.WriteLine($"    {v,7:N0}  {k}");
    return 0;
}

// demo <salida.schem>: casa de ejemplo para la guía.
static int DemoExport(string output)
{
    var s = DemoHouse.Build();
    var db = LoadDb();
    var version = db.ForDataVersion(s.DataVersion)!;
    var plan = SchematicStudio.FormatConverter.SchematicExporter.Plan(new SchematicStudio.FormatConverter.ExportRequest
    {
        Source = s, SourceVersion = version, TargetVersion = version, Format = SchematicStudio.FormatConverter.ExportFormat.SpongeV3,
    }, db);
    var result = SchematicStudio.FormatConverter.SchematicExporter.Export(plan, output);
    Console.WriteLine($"{Path.GetFileName(result.Path)} · {(result.Verified ? "VERIFICADO" : "DIFERENCIAS")}");
    return 0;
}
