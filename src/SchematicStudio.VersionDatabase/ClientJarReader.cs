using System.IO.Compression;
using System.Text.Json;
using SkiaSharp;

namespace SchematicStudio.VersionDatabase;

/// <summary>
/// Lee datos de un .jar oficial del cliente de Minecraft instalado en el equipo (solo lectura):
/// versión y DataVersion (version.json), lista de bloques (assets/minecraft/blockstates/*.json)
/// y color real de cada bloque calculado a partir de su textura.
/// No se copia ni se redistribuye ningún recurso del juego: solo se guardan los colores medios.
/// </summary>
public static class ClientJarReader
{
    public sealed record JarVersion(string Id, int DataVersion, HashSet<string> Blocks);

    /// <summary>Lee la versión y los bloques. Devuelve null si el .jar no es un cliente moderno (1.14+) válido.</summary>
    public static JarVersion? ReadVersion(string jarPath)
    {
        using var zip = ZipFile.OpenRead(jarPath);
        var versionEntry = zip.GetEntry("version.json");
        if (versionEntry is null) return null;
        using var doc = JsonDocument.Parse(versionEntry.Open());
        var root = doc.RootElement;
        if (!root.TryGetProperty("id", out var idEl) || !root.TryGetProperty("world_version", out var wvEl)) return null;

        var blocks = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in zip.Entries)
        {
            if (!e.FullName.StartsWith("assets/minecraft/blockstates/", StringComparison.Ordinal) || !e.Name.EndsWith(".json")) continue;
            blocks.Add(BlockRenames.Normalize("minecraft:" + e.Name[..^5]));
        }
        if (blocks.Count == 0) return null;
        return new JarVersion(idEl.GetString()!, wvEl.GetInt32(), blocks);
    }

    // Colores de tinte por defecto (bioma llanuras) para texturas en escala de grises.
    private static readonly (byte r, byte g, byte b) GrassTint = (0x91, 0xBD, 0x59);
    private static readonly (byte r, byte g, byte b) FoliageTint = (0x77, 0xAB, 0x2F);
    private static readonly (byte r, byte g, byte b) WaterTint = (0x3F, 0x76, 0xE4);

    private static readonly string[] TexturePreference =
        ["all", "side", "end", "top", "texture", "cross", "plant", "pattern", "wool", "front", "particle"];

    private static readonly HashSet<string> TopPreferred =
        ["grass_block", "mycelium", "podzol", "crimson_nylium", "warped_nylium", "snow", "farmland", "dirt_path"];

    /// <summary>
    /// Nombres de propiedad de cada bloque según su blockstate (claves de "variants" y condiciones "when" de "multipart").
    /// No incluye propiedades que no afectan al modelo (p. ej. waterlogged).
    /// </summary>
    public static Dictionary<string, HashSet<string>> ReadPropertyNames(string jarPath, CancellationToken ct = default)
    {
        using var zip = ZipFile.OpenRead(jarPath);
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith("assets/minecraft/blockstates/", StringComparison.Ordinal) || !entry.Name.EndsWith(".json")) continue;
            ct.ThrowIfCancellationRequested();
            var names = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                using var doc = JsonDocument.Parse(entry.Open());
                var root = doc.RootElement;
                if (root.TryGetProperty("variants", out var variants))
                    foreach (var v in variants.EnumerateObject())
                        foreach (var pair in v.Name.Split(',', StringSplitOptions.RemoveEmptyEntries))
                            if (pair.Contains('=')) names.Add(pair[..pair.IndexOf('=')]);
                if (root.TryGetProperty("multipart", out var parts))
                    foreach (var part in parts.EnumerateArray())
                        if (part.TryGetProperty("when", out var when)) CollectWhen(when, names);
            }
            catch (JsonException) { continue; }
            result[BlockRenames.Normalize("minecraft:" + entry.Name[..^5])] = names;
        }
        return result;

        static void CollectWhen(JsonElement when, HashSet<string> names)
        {
            foreach (var p in when.EnumerateObject())
            {
                if (p.Name is "OR" or "AND" && p.Value.ValueKind == JsonValueKind.Array)
                    foreach (var sub in p.Value.EnumerateArray()) CollectWhen(sub, names);
                else names.Add(p.Name);
            }
        }
    }

    /// <summary>Calcula el color medio de la textura de cada bloque del .jar.</summary>
    public static Dictionary<string, BlockVisual> ReadVisuals(string jarPath, CancellationToken ct = default)
    {
        using var zip = ZipFile.OpenRead(jarPath);
        var modelCache = new Dictionary<string, JsonElement?>();
        var textureCache = new Dictionary<string, (byte, byte, byte, float, float)?>();
        var result = new Dictionary<string, BlockVisual>(StringComparer.Ordinal);

        foreach (var entry in zip.Entries)
        {
            if (!entry.FullName.StartsWith("assets/minecraft/blockstates/", StringComparison.Ordinal) || !entry.Name.EndsWith(".json")) continue;
            ct.ThrowIfCancellationRequested();
            var block = entry.Name[..^5];
            try
            {
                var modelName = FirstModel(entry);
                if (modelName is null) continue;
                var (textures, tinted) = ResolveTextures(zip, modelName, modelCache);
                var texture = PickTexture(block, textures);
                if (texture is null) continue;

                if (!textureCache.TryGetValue(texture, out var stats))
                {
                    stats = MeasureTexture(zip, texture);
                    textureCache[texture] = stats;
                }
                if (stats is not { } s) continue;

                var (r, g, b, contrast, coverage) = s;
                // El tinte de bioma solo se aplica a texturas en escala de grises: las hojas de cerezo,
                // azalea o roble pálido declaran tintindex pero su textura ya tiene el color final.
                tinted &= Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) < 24;
                if (tinted) (r, g, b) = ApplyTint(block, r, g, b);
                var name = BlockRenames.Normalize("minecraft:" + block);
                result[name] = new BlockVisual(name, r, g, b, contrast, coverage, texture, tinted);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or KeyNotFoundException or InvalidOperationException)
            {
                // Bloque con un modelo que no sabemos interpretar: se omite y usará el color aproximado.
            }
        }
        return result;
    }

    private static string? FirstModel(ZipArchiveEntry blockstate)
    {
        using var doc = JsonDocument.Parse(blockstate.Open());
        var root = doc.RootElement;
        if (root.TryGetProperty("variants", out var variants))
        {
            foreach (var v in variants.EnumerateObject())
                return ModelOf(v.Value);
        }
        if (root.TryGetProperty("multipart", out var parts))
        {
            foreach (var part in parts.EnumerateArray())
                if (part.TryGetProperty("apply", out var apply)) return ModelOf(apply);
        }
        return null;

        static string? ModelOf(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.Array => e.EnumerateArray().Select(x => x.TryGetProperty("model", out var m) ? m.GetString() : null).FirstOrDefault(x => x is not null),
            JsonValueKind.Object => e.TryGetProperty("model", out var m) ? m.GetString() : null,
            _ => null,
        };
    }

    private static string StripNamespace(string id) => id.Contains(':') ? id[(id.IndexOf(':') + 1)..] : id;

    /// <summary>Recorre la cadena de modelos «parent» y combina sus texturas (el hijo tiene prioridad).</summary>
    private static (Dictionary<string, string> textures, bool tinted) ResolveTextures(ZipArchive zip, string model, Dictionary<string, JsonElement?> cache)
    {
        var textures = new Dictionary<string, string>(StringComparer.Ordinal);
        bool tinted = false;
        var current = StripNamespace(model);
        for (int depth = 0; depth < 16 && current is not null; depth++)
        {
            if (!cache.TryGetValue(current, out var json))
            {
                var e = zip.GetEntry($"assets/minecraft/models/{current}.json");
                if (e is null) { json = null; }
                else
                {
                    using var doc = JsonDocument.Parse(e.Open());
                    json = doc.RootElement.Clone();
                }
                cache[current] = json;
            }
            if (json is not { } m) break;

            if (m.TryGetProperty("textures", out var tex))
                foreach (var t in tex.EnumerateObject())
                {
                    // 26.x: la textura puede ser un objeto {"sprite": "...", "force_translucent": true}.
                    if (t.Value.ValueKind == JsonValueKind.String) textures.TryAdd(t.Name, t.Value.GetString()!);
                    else if (t.Value.ValueKind == JsonValueKind.Object && t.Value.TryGetProperty("sprite", out var sprite) && sprite.ValueKind == JsonValueKind.String)
                        textures.TryAdd(t.Name, sprite.GetString()!);
                }

            if (!tinted && m.TryGetProperty("elements", out var elements))
                tinted = elements.EnumerateArray().Any(el => el.TryGetProperty("faces", out var faces) &&
                    faces.EnumerateObject().Any(f => f.Value.TryGetProperty("tintindex", out _)));

            current = m.TryGetProperty("parent", out var parent) ? StripNamespace(parent.GetString()!) : null;
        }
        return (textures, tinted);
    }

    private static string? PickTexture(string block, Dictionary<string, string> textures)
    {
        string? Resolve(string? value)
        {
            for (int i = 0; i < 8 && value is not null && value.StartsWith('#'); i++)
                value = textures.GetValueOrDefault(value[1..]);
            return value is null || value.StartsWith('#') ? null : StripNamespace(value);
        }

        if (TopPreferred.Contains(block) && Resolve(textures.GetValueOrDefault("top")) is { } top) return top;
        foreach (var key in TexturePreference)
            if (textures.TryGetValue(key, out var v) && Resolve(v) is { } r) return r;
        return textures.Values.Select(Resolve).FirstOrDefault(v => v is not null);
    }

    /// <summary>Color medio de los píxeles visibles, contraste (desviación de luminancia) y cobertura.</summary>
    private static (byte, byte, byte, float, float)? MeasureTexture(ZipArchive zip, string texture)
    {
        var entry = zip.GetEntry($"assets/minecraft/textures/{texture}.png");
        if (entry is null) return null;
        using var ms = new MemoryStream();
        using (var s = entry.Open()) s.CopyTo(ms);
        using var bitmap = SKBitmap.Decode(ms.ToArray());
        if (bitmap is null) return null;

        // Las texturas animadas son tiras verticales: se usa solo el primer fotograma.
        // Media ponderada por opacidad: los cristales de colores son semitransparentes (alfa ≈ 100–170).
        int w = bitmap.Width, h = Math.Min(bitmap.Height, bitmap.Width);
        double sr = 0, sg = 0, sb = 0, sl = 0, sl2 = 0, weight = 0;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var c = bitmap.GetPixel(x, y);
            if (c.Alpha < 8) continue;
            double a = c.Alpha / 255.0;
            weight += a;
            sr += c.Red * a; sg += c.Green * a; sb += c.Blue * a;
            double l = 0.2126 * c.Red + 0.7152 * c.Green + 0.0722 * c.Blue;
            sl += l * a; sl2 += l * l * a;
        }
        if (weight < 1e-6) return null;
        double mean = sl / weight;
        float contrast = (float)Math.Sqrt(Math.Max(0, sl2 / weight - mean * mean));
        return ((byte)(sr / weight), (byte)(sg / weight), (byte)(sb / weight), contrast, (float)(weight / (w * h)));
    }

    private static (byte, byte, byte) ApplyTint(string block, byte r, byte g, byte b)
    {
        // Solo los bloques cuyo tinte conocemos con seguridad; el resto (p. ej. hojas de roble pálido)
        // se deja con el color de su textura en lugar de inventar un tinte.
        (byte r, byte g, byte b) tint = block switch
        {
            "spruce_leaves" => (0x61, 0x99, 0x61),
            "birch_leaves" => (0x80, 0xA7, 0x55),
            "lily_pad" => (0x20, 0x80, 0x30),
            "water" or "water_cauldron" or "bubble_column" => WaterTint,
            "oak_leaves" or "jungle_leaves" or "acacia_leaves" or "dark_oak_leaves" or "mangrove_leaves" or "vine" => FoliageTint,
            "grass_block" or "short_grass" or "tall_grass" or "fern" or "large_fern" or "sugar_cane" or "potted_fern" => GrassTint,
            _ => (255, 255, 255),
        };
        return ((byte)(r * tint.r / 255), (byte)(g * tint.g / 255), (byte)(b * tint.b / 255));
    }
}
