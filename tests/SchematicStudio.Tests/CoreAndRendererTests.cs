using System.Numerics;
using SchematicStudio.Core.Analysis;
using SchematicStudio.Core.Model;
using SchematicStudio.Core.Versions;
using SchematicStudio.Renderer3D.Camera;
using SchematicStudio.Renderer3D.Meshing;
using SchematicStudio.Renderer3D.Picking;

namespace SchematicStudio.Tests;

public class BlockStateTests
{
    [Fact]
    public void Parse_SortsPropertiesAndAddsNamespace()
    {
        var s = BlockState.Parse("oak_stairs[half=top,facing=north]");
        Assert.Equal("minecraft:oak_stairs", s.Name);
        Assert.Equal("minecraft:oak_stairs[facing=north,half=top]", s.ToString());
        Assert.Equal(s, BlockState.Parse("minecraft:oak_stairs[facing=north,half=top]"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("stone[facing")]
    [InlineData("stone[=x]")]
    public void Parse_Invalid_Throws(string text) => Assert.Throws<FormatException>(() => BlockState.Parse(text));

    [Fact]
    public void Versions_DescribeKnownAndUnknown()
    {
        Assert.StartsWith("1.12.2", MinecraftVersions.Describe(1343));
        Assert.Contains("Posterior a 26.3", MinecraftVersions.Describe(9999));
        Assert.StartsWith("1.21.11", MinecraftVersions.Describe(4671));
        Assert.Equal("legacy", MinecraftVersions.Describe(0, "legacy"));
    }
}

public class BlockStorageTests
{
    [Fact]
    public void Unwritten_ChunksUseDefaultAndAllocateNothing()
    {
        var b = new BlockStorage(100, 50, 70);
        b.Set(5, 5, 5, 0); // escribir el valor por defecto no asigna
        Assert.Equal(0, b.AllocatedChunks);
        b.Set(99, 49, 69, 3);
        Assert.Equal(1, b.AllocatedChunks);
        Assert.Equal(3, b.Get(99, 49, 69));
        Assert.Equal(0, b.Get(98, 49, 69));
    }

    [Fact]
    public void CountUsage_IgnoresPaddingOutsideBounds()
    {
        // 17×1×1: el segundo chunk solo tiene 1 posición válida.
        var b = new BlockStorage(17, 1, 1);
        b.Set(16, 0, 0, 2);
        b.Set(0, 0, 0, 1);
        var counts = b.CountUsage(3);
        Assert.Equal(15, counts[0]);
        Assert.Equal(1, counts[1]);
        Assert.Equal(1, counts[2]);
    }

    [Fact]
    public void NonZeroDefault_FillsNewChunks()
    {
        var b = new BlockStorage(20, 20, 20, defaultIndex: 7);
        b.Set(0, 0, 0, 0);
        Assert.Equal(0, b.Get(0, 0, 0));
        Assert.Equal(7, b.Get(1, 0, 0));
        Assert.Equal(7, b.Get(19, 19, 19));
        Assert.Equal(7999, b.CountUsage(8)[7]);
    }

    [Fact]
    public void Find_ReturnsMatchingPositions()
    {
        var b = new BlockStorage(40, 40, 40);
        b.Set(1, 2, 3, 5);
        b.Set(35, 36, 37, 5);
        b.Set(10, 10, 10, 4);
        Assert.Equal(new[] { new Int3(1, 2, 3), new Int3(35, 36, 37) }, b.Find(v => v == 5).OrderBy(p => p.X).ToArray());
    }
}

public class AnalyzerTests
{
    [Fact]
    public void Analyze_CountsTypesAndStates()
    {
        var s = new Schematic(4, 1, 1);
        s.SetBlock(0, 0, 0, BlockState.Parse("oak_stairs[facing=north]"));
        s.SetBlock(1, 0, 0, BlockState.Parse("oak_stairs[facing=south]"));
        s.SetBlock(2, 0, 0, BlockState.Parse("stone"));
        var a = SchematicAnalyzer.Analyze(s);
        Assert.Equal(3, a.TotalBlocks);
        Assert.Equal(1, a.AirCount);
        Assert.Equal(2, a.BlockTypes.Count);
        Assert.Equal(3, a.DistinctStates);
        var stairs = a.BlockTypes.First();
        Assert.Equal("minecraft:oak_stairs", stairs.Name);
        Assert.Equal(2, stairs.Count);
        Assert.Equal(2, stairs.PaletteIndices.Count);
    }
}

public class RendererTests
{
    [Fact]
    public void Mesh_SolidCube_EmitsOnlyOuterFaces()
    {
        var s = new Schematic(3, 3, 3);
        for (int x = 0; x < 3; x++)
        for (int y = 0; y < 3; y++)
        for (int z = 0; z < 3; z++)
            s.SetBlock(x, y, z, BlockState.Parse("stone"));
        var mesh = SectionMeshBuilder.Build(s, SectionMeshBuilder.ResolvePalette(s), Int3.Zero, greedy: false);
        Assert.Equal(6 * 9, mesh.FaceCount);
        // Mallado voraz: cada lado del cubo es un solo rectángulo de 3×3.
        var merged = SectionMeshBuilder.Build(s, SectionMeshBuilder.ResolvePalette(s), Int3.Zero, greedy: true);
        Assert.Equal(6, merged.FaceCount);
        Assert.Equal(0f, merged.Vertices.Min(v => v.X));
        Assert.Equal(3f, merged.Vertices.Max(v => v.Y));
    }

    [Fact]
    public void Mesh_Greedy_CoversSameAreaAndKeepsColorsApart()
    {
        // Suelo de 20×20 con un tablero de dos colores en la mitad: el área total de caras debe coincidir.
        var s = new Schematic(20, 2, 20);
        for (int x = 0; x < 20; x++)
        for (int z = 0; z < 20; z++)
            s.SetBlock(x, 0, z, BlockState.Parse(x < 10 && (x + z) % 2 == 0 ? "orange_wool" : "stone"));
        s.SetBlock(5, 1, 5, BlockState.Parse("glass"));
        s.SetBlock(6, 1, 5, BlockState.Parse("oak_slab[type=bottom,waterlogged=false]"));
        var palette = SectionMeshBuilder.ResolvePalette(s);
        var plain = SectionMeshBuilder.Build(s, palette, Int3.Zero, greedy: false);
        var merged = SectionMeshBuilder.Build(s, palette, Int3.Zero, greedy: true);
        Assert.True(merged.FaceCount < plain.FaceCount / 1.5, $"{merged.FaceCount} vs {plain.FaceCount}"); // el tablero no se puede unir
        Assert.Equal(Area(plain), Area(merged), 3);
        // Área por color: no se mezclan caras de colores distintos.
        foreach (var color in plain.Vertices.Select(v => v.Rgba).Distinct())
            Assert.Equal(Area(plain, color), Area(merged, color), 3);
    }

    private static double Area(SectionMesh m, uint? color = null)
    {
        double total = 0;
        for (int i = 0; i < m.Indices.Length; i += 6)
        {
            var a = m.Vertices[m.Indices[i]]; var b = m.Vertices[m.Indices[i + 1]]; var c = m.Vertices[m.Indices[i + 2]];
            if (color is not null && a.Rgba != color) continue;
            var ab = new System.Numerics.Vector3(b.X - a.X, b.Y - a.Y, b.Z - a.Z);
            var ac = new System.Numerics.Vector3(c.X - a.X, c.Y - a.Y, c.Z - a.Z);
            total += System.Numerics.Vector3.Cross(ab, ac).Length(); // quad = 2 triángulos iguales
        }
        return total;
    }

    [Fact]
    public void Mesh_GlassNextToGlass_HidesSharedFace()
    {
        var s = new Schematic(2, 1, 1);
        s.SetBlock(0, 0, 0, BlockState.Parse("glass"));
        s.SetBlock(1, 0, 0, BlockState.Parse("glass"));
        var mesh = SectionMeshBuilder.Build(s, SectionMeshBuilder.ResolvePalette(s), Int3.Zero, greedy: false);
        Assert.Equal(10, mesh.FaceCount);
    }

    [Fact]
    public void Mesh_HiddenPaletteIndex_IsNotRendered()
    {
        var s = new Schematic(2, 1, 1);
        s.SetBlock(0, 0, 0, BlockState.Parse("stone"));
        s.SetBlock(1, 0, 0, BlockState.Parse("dirt"));
        int dirt = s.GetPaletteIndex(1, 0, 0);
        var mesh = SectionMeshBuilder.Build(s, SectionMeshBuilder.ResolvePalette(s, new HashSet<int> { dirt }), Int3.Zero);
        Assert.Equal(6, mesh.FaceCount);
    }

    [Fact]
    public void Mesh_HiddenPositions_AreNotDrawnAndExposeNeighbours()
    {
        var s = new Schematic(3, 1, 1);
        for (int x = 0; x < 3; x++) s.SetBlock(x, 0, 0, BlockState.Parse("stone"));
        var palette = SectionMeshBuilder.ResolvePalette(s);
        Assert.Equal(14, SectionMeshBuilder.Build(s, palette, Int3.Zero, greedy: false).FaceCount);       // 3 cubos unidos
        var hidden = new HashSet<int> { s.IndexOf(1, 0, 0) };
        // Se oculta el del centro: quedan 2 cubos sueltos con todas sus caras (6 + 6).
        Assert.Equal(12, SectionMeshBuilder.Build(s, palette, Int3.Zero, hidden, greedy: false).FaceCount);
    }

    [Fact]
    public void Mesh_StructureVoidAndAir_AreInvisible()
    {
        var s = new Schematic(2, 1, 1);
        s.SetBlock(0, 0, 0, BlockState.StructureVoid);
        var mesh = SectionMeshBuilder.Build(s, SectionMeshBuilder.ResolvePalette(s), Int3.Zero);
        Assert.True(mesh.IsEmpty);
    }

    [Fact]
    public void Sections_CoverWholeVolume()
    {
        var s = new Schematic(65, 32, 33);
        Assert.Equal(3 * 1 * 2, SectionMeshBuilder.EnumerateSections(s).Count());
    }

    [Fact]
    public void Sections_EmptyAirSectionsAreSkipped()
    {
        var s = new Schematic(100, 100, 100);
        s.SetBlock(70, 40, 5, BlockState.Parse("stone"));
        var sections = SectionMeshBuilder.EnumerateSections(s, SectionMeshBuilder.ResolvePalette(s)).ToList();
        Assert.Equal(new Int3(2, 1, 0), Assert.Single(sections));
        Assert.Equal(6, SectionMeshBuilder.Build(s, SectionMeshBuilder.ResolvePalette(s), sections[0]).FaceCount);
    }

    [Fact]
    public void Mesh_CullsAcrossChunkAndSectionBoundaries()
    {
        // Dos bloques a ambos lados del límite x=31/32 (secciones distintas): la cara compartida no se dibuja.
        var s = new Schematic(64, 1, 1);
        s.SetBlock(31, 0, 0, BlockState.Parse("stone"));
        s.SetBlock(32, 0, 0, BlockState.Parse("stone"));
        var palette = SectionMeshBuilder.ResolvePalette(s);
        int faces = SectionMeshBuilder.EnumerateSections(s, palette).Sum(sec => SectionMeshBuilder.Build(s, palette, sec).FaceCount);
        Assert.Equal(10, faces);
    }

    [Fact]
    public void Raycast_HitsFirstSolidBlockWithFaceNormal()
    {
        bool Solid(int x, int y, int z) => x == 3 && y == 0 && z == 0;
        var hit = VoxelRaycaster.Raycast(new Vector3(-5, 0.5f, 0.5f), Vector3.UnitX, 5, 1, 1, Solid);
        Assert.NotNull(hit);
        Assert.Equal(new Int3(3, 0, 0), hit!.Value.Block);
        Assert.Equal(new Int3(-1, 0, 0), hit.Value.Normal);
        Assert.Equal(8f, hit.Value.Distance, 3);
    }

    [Fact]
    public void Raycast_MissesWhenOutsideBox()
    {
        var hit = VoxelRaycaster.Raycast(new Vector3(-5, 5, 0.5f), Vector3.UnitX, 5, 1, 1, (_, _, _) => true);
        Assert.Null(hit);
    }

    [Fact]
    public void Camera_CenterRayPointsAtTarget()
    {
        var cam = new OrbitCamera();
        cam.Frame(Vector3.Zero, new Vector3(10, 10, 10));
        cam.SetView(ViewPreset.Isometric);
        var (origin, dir) = cam.ScreenRay(400, 300, 800, 600);
        var toTarget = Vector3.Normalize(cam.Target - origin);
        Assert.True(Vector3.Dot(dir, toTarget) > 0.9999f);
    }

    [Fact]
    public void Camera_FrontViewLooksFromSouth()
    {
        var cam = new OrbitCamera { Target = Vector3.Zero, Distance = 10 };
        cam.SetView(ViewPreset.Front);
        Assert.True(cam.Position.Z > 9.9f);
    }
}
