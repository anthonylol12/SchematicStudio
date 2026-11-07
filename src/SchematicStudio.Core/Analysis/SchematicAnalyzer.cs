using SchematicStudio.Core.Model;
using SchematicStudio.Core.Versions;

namespace SchematicStudio.Core.Analysis;

public sealed record BlockTypeCount(string Name, long Count, double Percent, IReadOnlyList<int> PaletteIndices);

public sealed record BlockStateCount(BlockState State, int PaletteIndex, long Count);

public sealed record SchematicAnalysis(
    int Width,
    int Height,
    int Length,
    long Volume,
    long TotalBlocks,
    long AirCount,
    long StructureVoidCount,
    int DistinctStates,
    IReadOnlyList<BlockTypeCount> BlockTypes,
    IReadOnlyList<BlockStateCount> States,
    int BlockEntityCount,
    int EntityCount,
    string VersionDescription,
    Int3 Origin,
    Int3? WorldOrigin);

/// <summary>Analiza una construcción: dimensiones, recuento de bloques, tipos y estados.</summary>
public static class SchematicAnalyzer
{
    public static SchematicAnalysis Analyze(Schematic s, CancellationToken ct = default)
    {
        var counts = s.Blocks.CountUsage(s.Palette.Count, ct);

        long air = 0, voids = 0;
        var states = new List<BlockStateCount>();
        var byName = new Dictionary<string, (long count, List<int> indices)>();
        for (int p = 0; p < counts.Length; p++)
        {
            var state = s.Palette[p];
            if (counts[p] == 0) continue;
            if (state.IsAir) { air += counts[p]; continue; }
            if (state.Name == "minecraft:structure_void") { voids += counts[p]; continue; }
            states.Add(new BlockStateCount(state, p, counts[p]));
            if (!byName.TryGetValue(state.Name, out var entry))
            {
                entry = (0, new List<int>());
            }
            entry.count += counts[p];
            entry.indices.Add(p);
            byName[state.Name] = entry;
        }

        long total = states.Sum(x => x.Count);
        var types = byName
            .Select(kv => new BlockTypeCount(kv.Key, kv.Value.count, total == 0 ? 0 : kv.Value.count * 100.0 / total, kv.Value.indices))
            .OrderByDescending(t => t.Count)
            .ThenBy(t => t.Name, StringComparer.Ordinal)
            .ToList();

        return new SchematicAnalysis(
            s.Width, s.Height, s.Length, s.Volume, total, air, voids,
            states.Count, types, states.OrderByDescending(x => x.Count).ToList(),
            s.BlockEntities.Count, s.Entities.Count,
            MinecraftVersions.Describe(s.DataVersion, s.VersionHint),
            s.Origin, s.WorldOrigin);
    }
}
