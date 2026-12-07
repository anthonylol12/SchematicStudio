using System.Diagnostics;
using System.Text.Json;
using SchematicStudio.Core.Model;

namespace SchematicStudio.VersionDatabase;

/// <summary>
/// Catálogo oficial de bloques de una versión: propiedades, valores válidos y estado por defecto.
/// Se obtiene del generador de informes del propio juego (net.minecraft.data.Main --reports).
/// </summary>
public sealed class BlockSchema
{
    public required string VersionId { get; init; }
    public required Dictionary<string, Dictionary<string, string[]>> Properties { get; init; }
    public required Dictionary<string, Dictionary<string, string>> Defaults { get; init; }

    public bool Contains(string block) => Properties.ContainsKey(block);

    /// <summary>
    /// Ajusta el estado a esta versión: quita propiedades que el bloque no tiene y sustituye valores no
    /// válidos por el valor por defecto. Devuelve el mismo estado si no hay nada que cambiar.
    /// </summary>
    public BlockState Sanitize(BlockState state, ICollection<string>? changes = null)
    {
        if (!Properties.TryGetValue(state.Name, out var defs) || state.Properties.Count == 0) return state;
        bool changed = false;
        var result = new List<KeyValuePair<string, string>>();
        foreach (var (k, v) in state.Properties)
        {
            if (!defs.TryGetValue(k, out var allowed))
            {
                changed = true;
                changes?.Add($"sin «{k}»");
                continue;
            }
            if (!allowed.Contains(v))
            {
                var def = Defaults.GetValueOrDefault(state.Name)?.GetValueOrDefault(k) ?? allowed[0];
                changed = true;
                changes?.Add($"{k}={v}→{def}");
                result.Add(new(k, def));
                continue;
            }
            result.Add(new(k, v));
        }
        return changed ? new BlockState(state.Name, result) : state;
    }

    /// <summary>
    /// Completa las propiedades que le faltan al estado con los valores por defecto de esta versión
    /// (p. ej. «bone_block» → «bone_block[axis=y]»). Las que ya tiene no se tocan.
    /// </summary>
    public BlockState WithDefaults(BlockState state)
    {
        if (!Defaults.TryGetValue(state.Name, out var defaults) || defaults.Count == 0) return state;
        var missing = defaults.Where(d => !state.Properties.ContainsKey(d.Key)).ToList();
        return missing.Count == 0 ? state : new BlockState(state.Name, state.Properties.Concat(missing));
    }
}

/// <summary>Genera (y guarda en caché) los informes oficiales de bloques con el Java y las librerías del launcher.</summary>
public static class BlockReports
{
    public const int CacheFormat = 1;

    public static string CacheDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SchematicStudio", "reports");

    private sealed record CacheFile(int Format, string VersionId, Dictionary<string, Dictionary<string, string[]>> Properties, Dictionary<string, Dictionary<string, string>> Defaults);

    public static BlockSchema? TryLoadCached(string versionId)
    {
        var path = Path.Combine(CacheDirectory, Sanitize(versionId) + ".json");
        // Si el archivo está ocupado un momento (antivirus, otra generación reemplazándolo) se reintenta:
        // devolver null aquí hacía que se regenerase un catálogo que ya existía.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string text;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream))
                    text = reader.ReadToEnd();
                var file = JsonSerializer.Deserialize<CacheFile>(text);
                if (file is null || file.Format != CacheFormat) return null;
                return new BlockSchema { VersionId = file.VersionId, Properties = file.Properties, Defaults = file.Defaults };
            }
            catch (IOException) when (attempt < 4) { Thread.Sleep(150); }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>Ejecuta el generador de informes del juego para la versión. Lanza si no es posible.</summary>
    public static BlockSchema Generate(GameVersion version, CancellationToken ct = default)
    {
        if (version.IsLegacy) throw new InvalidOperationException("Las versiones legacy no tienen generador de informes.");
        var jar = version.Source;
        var versionDir = Path.GetDirectoryName(jar)!;
        var json = Path.Combine(versionDir, Path.GetFileNameWithoutExtension(jar) + ".json");
        if (!File.Exists(json)) throw new FileNotFoundException("No se encuentra el .json de la versión.", json);
        var installRoot = Path.GetFullPath(Path.Combine(versionDir, "..", ".."));
        var librariesRoot = Path.Combine(installRoot, "libraries");

        using var doc = JsonDocument.Parse(File.ReadAllText(json));
        var root = doc.RootElement;
        var classpath = new List<string> { jar };
        foreach (var lib in root.GetProperty("libraries").EnumerateArray())
        {
            if (!lib.TryGetProperty("downloads", out var dl) || !dl.TryGetProperty("artifact", out var art)) continue;
            if (lib.TryGetProperty("rules", out var rules) && !AllowedOnWindows(rules)) continue;
            var path = Path.Combine(librariesRoot, art.GetProperty("path").GetString()!.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path)) classpath.Add(path);
        }
        string? component = null;
        int major = 17;
        if (root.TryGetProperty("javaVersion", out var jv))
        {
            component = jv.TryGetProperty("component", out var c) ? c.GetString() : null;
            major = jv.TryGetProperty("majorVersion", out var m) ? m.GetInt32() : major;
        }
        var java = FindJava(component, installRoot)
                   ?? throw new InvalidOperationException($"No se encontró Java {major} ({component}). Abre esa versión una vez desde el launcher.");

        var output = Path.Combine(Path.GetTempPath(), "SchematicStudio-reports-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var psi = new ProcessStartInfo(java)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetTempPath(),
            };
            psi.ArgumentList.Add("-cp");
            psi.ArgumentList.Add(string.Join(Path.PathSeparator, classpath));
            psi.ArgumentList.Add("net.minecraft.data.Main");
            psi.ArgumentList.Add("--reports");
            psi.ArgumentList.Add("--output");
            psi.ArgumentList.Add(output);
            using var p = Process.Start(psi)!;
            p.OutputDataReceived += (_, _) => { };
            p.ErrorDataReceived += (_, _) => { };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            var deadline = DateTime.UtcNow.AddMinutes(5);
            while (!p.WaitForExit(250))
            {
                if (ct.IsCancellationRequested || DateTime.UtcNow > deadline)
                {
                    p.Kill(entireProcessTree: true);
                    ct.ThrowIfCancellationRequested();
                    throw new TimeoutException("El generador de informes no terminó en 5 minutos.");
                }
            }
            var blocks = Path.Combine(output, "reports", "blocks.json");
            if (!File.Exists(blocks)) throw new InvalidOperationException($"El juego no generó blocks.json (código {p.ExitCode}).");
            var schema = Parse(version.Id, blocks);
            Save(schema);
            return schema;
        }
        finally
        {
            try { if (Directory.Exists(output)) Directory.Delete(output, recursive: true); } catch (IOException) { }
        }
    }

    private static BlockSchema Parse(string versionId, string blocksJson)
    {
        using var stream = File.OpenRead(blocksJson);
        using var doc = JsonDocument.Parse(stream);
        var props = new Dictionary<string, Dictionary<string, string[]>>(StringComparer.Ordinal);
        var defaults = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var block in doc.RootElement.EnumerateObject())
        {
            var p = new Dictionary<string, string[]>(StringComparer.Ordinal);
            if (block.Value.TryGetProperty("properties", out var pe))
                foreach (var prop in pe.EnumerateObject())
                    p[prop.Name] = prop.Value.EnumerateArray().Select(v => v.GetString()!).ToArray();
            var name = BlockRenames.Normalize(block.Name);
            props[name] = p;
            if (block.Value.TryGetProperty("states", out var states))
                foreach (var st in states.EnumerateArray())
                    if (st.TryGetProperty("default", out var d) && d.GetBoolean() && st.TryGetProperty("properties", out var sp))
                        defaults[name] = sp.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.GetString()!);
        }
        return new BlockSchema { VersionId = versionId, Properties = props, Defaults = defaults };
    }

    private static void Save(BlockSchema schema)
    {
        Directory.CreateDirectory(CacheDirectory);
        var path = Path.Combine(CacheDirectory, Sanitize(schema.VersionId) + ".json");
        // Nombre temporal único: dos generaciones a la vez (p. ej. la validación y el informe de exportación)
        // escribían el mismo «.json.tmp» y una fallaba con «being used by another process».
        var tmp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(new CacheFile(CacheFormat, schema.VersionId, schema.Properties, schema.Defaults)));
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static bool AllowedOnWindows(JsonElement rules)
    {
        bool allowed = false;
        foreach (var r in rules.EnumerateArray())
        {
            var action = r.GetProperty("action").GetString() == "allow";
            if (!r.TryGetProperty("os", out var os)) { allowed = action; continue; }
            if (os.TryGetProperty("name", out var n) && n.GetString() == "windows") allowed = action;
        }
        return allowed;
    }

    /// <summary>Busca el Java que instala el launcher para esa versión (o uno del sistema como último recurso).</summary>
    public static string? FindJava(string? component, string installRoot)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (component is not null)
        {
            string[] runtimes =
            [
                Path.Combine(local, "Packages", "Microsoft.4297127D64EC6_8wekyb3d8bbwe", "LocalCache", "Local", "runtime"),
                Path.Combine(roaming, ".minecraft", "runtime"),
                Path.Combine(installRoot, "runtime"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "curseforge", "minecraft", "Install", "runtime"),
            ];
            foreach (var r in runtimes)
            {
                var exe = Path.Combine(r, component, "windows-x64", component, "bin", "java.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        var home = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (home is not null && File.Exists(Path.Combine(home, "bin", "java.exe"))) return Path.Combine(home, "bin", "java.exe");
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d => Path.Combine(d, "java.exe")).FirstOrDefault(File.Exists);
    }

    private static string Sanitize(string id) => string.Concat(id.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}
