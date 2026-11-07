using System.IO.Compression;
using System.Numerics;
using SchematicStudio.BlockModels;
using SchematicStudio.Core.Model;
using SchematicStudio.Renderer3D.Meshing;
using SkiaSharp;

namespace SchematicStudio.Tests;

/// <summary>Modelos y texturas con un .jar sintético (misma estructura que el oficial), para no depender del juego instalado.</summary>
public class BlockModelTests
{
    private static byte[] Png(SKColor color, bool holes = false)
    {
        using var bmp = new SKBitmap(16, 16);
        for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++)
            bmp.SetPixel(x, y, holes && (x + y) % 2 == 0 ? SKColors.Transparent : color);
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private const string Cube = """
        {"elements":[{"from":[0,0,0],"to":[16,16,16],"faces":{
          "down":{"texture":"#down","cullface":"down"},"up":{"texture":"#up","cullface":"up"},
          "north":{"texture":"#north","cullface":"north"},"south":{"texture":"#south","cullface":"south"},
          "west":{"texture":"#west","cullface":"west"},"east":{"texture":"#east","cullface":"east"}}}]}
        """;

    private static BlockModelLibrary Library()
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Text(string path, string json) { using var w = new StreamWriter(zip.CreateEntry(path).Open()); w.Write(json); }
            void Bin(string path, byte[] data) { using var s = zip.CreateEntry(path).Open(); s.Write(data); }
            const string bs = "assets/minecraft/blockstates/", m = "assets/minecraft/models/", t = "assets/minecraft/textures/";
            Bin(t + "block/stone.png", Png(SKColors.Gray));
            Bin(t + "block/furnace_front.png", Png(SKColors.Black));
            Bin(t + "block/glass.png", Png(SKColors.White, holes: true));
            Bin(t + "block/water_still.png", Png(new SKColor(200, 200, 200, 180)));
            Bin(t + "entity/chest/normal.png", Png(SKColors.SaddleBrown));
            Bin(t + "entity/conduit/base.png", Png(SKColors.Tan));
            Bin(t + "entity/copper_golem/copper_golem.png", Png(SKColors.Coral));
            Bin(t + "entity/banner/banner_base.png", Png(SKColors.White));
            Bin(t + "entity/banner/base.png", Png(SKColors.White));
            Bin(t + "entity/banner/stripe_top.png", Png(SKColors.White, holes: true));
            Bin(t + "entity/decorated_pot/decorated_pot_base.png", Png(SKColors.Peru));
            Bin(t + "entity/decorated_pot/decorated_pot_side.png", Png(SKColors.Peru));
            Bin(t + "entity/decorated_pot/angler_pottery_pattern.png", Png(SKColors.DarkRed));
            Text(m + "block/cube.json", Cube);
            Text(m + "block/cube_all.json", """{"parent":"block/cube","textures":{"down":"#all","up":"#all","north":"#all","south":"#all","west":"#all","east":"#all"}}""");
            Text(m + "block/stone.json", """{"parent":"minecraft:block/cube_all","textures":{"all":"minecraft:block/stone"}}""");
            Text(m + "block/glass.json", """{"parent":"block/cube_all","textures":{"all":"block/glass"}}""");
            Text(m + "block/furnace.json", """{"parent":"block/cube","textures":{"down":"block/stone","up":"block/stone","north":"block/furnace_front","south":"block/stone","west":"block/stone","east":"block/stone"}}""");
            Text(m + "block/post.json", """{"textures":{"t":"block/stone"},"elements":[{"from":[6,0,6],"to":[10,16,10],"faces":{"up":{"texture":"#t","cullface":"up"},"north":{"texture":"#t"}}}]}""");
            Text(m + "block/side.json", """{"textures":{"t":"block/stone"},"elements":[{"from":[7,12,0],"to":[9,15,6],"faces":{"north":{"texture":"#t","cullface":"north"}}}]}""");
            Text(bs + "stone.json", """{"variants":{"":{"model":"minecraft:block/stone"}}}""");
            Text(bs + "glass.json", """{"variants":{"":{"model":"block/glass"}}}""");
            Text(bs + "furnace.json", """{"variants":{"facing=north,lit=false":{"model":"block/furnace"},"facing=east,lit=false":{"model":"block/furnace","y":90}}}""");
            Text(bs + "oak_fence.json", """{"multipart":[{"apply":{"model":"block/post"}},{"when":{"north":"true"},"apply":{"model":"block/side"}},{"when":{"OR":[{"east":"true"},{"west":"true"}]},"apply":{"model":"block/side","y":90}}]}""");
        }
        ms.Position = 0;
        using var read = new ZipArchive(ms, ZipArchiveMode.Read);
        return BlockModelLibrary.Load(read, "prueba.jar");
    }

    private static BlockState B(string s) => BlockState.Parse(s);

    [Fact]
    public void FullCube_ResolvesParentsTexturesAndOccludes()
    {
        var lib = Library();
        Assert.Equal(4, lib.TileCount);
        var stone = lib.Get(B("stone"))!;
        Assert.Equal(6, stone.Quads.Count);
        Assert.True(stone.Occludes);
        Assert.All(stone.Quads, q => Assert.True(q.Mergeable));
        Assert.All(stone.Quads, q => Assert.Equal(lib.TileOf("block/stone"), q.Tile));
        // La cara de arriba está en y = 1 y su textura ocupa la tesela entera.
        var up = stone.Quads.Single(q => q.Normal == Face.Up);
        Assert.All(up.Positions, p => Assert.Equal(1f, p.Y));
        Assert.Equal(new Vector2(0, 0), up.Uvs[0]);
        Assert.Equal(new Vector2(1, 1), up.Uvs[2]);
    }

    [Fact]
    public void VariantRotation_TurnsTheFrontFace()
    {
        var lib = Library();
        int front = lib.TileOf("block/furnace_front");
        var north = lib.Get(B("furnace[facing=north,lit=false]"))!;
        var east = lib.Get(B("furnace[facing=east,lit=false]"))!;
        Assert.Equal(Face.North, north.Quads.Single(q => q.Tile == front).Normal);
        var eastFront = east.Quads.Single(q => q.Tile == front);
        Assert.Equal(Face.East, eastFront.Normal);
        Assert.Equal(Face.East, eastFront.CullFace);
        Assert.All(eastFront.Positions, p => Assert.Equal(1f, p.X, 4));
        Assert.False(eastFront.Mergeable); // girado: no se une con sus vecinos
        Assert.True(east.Occludes);
    }

    [Fact]
    public void Multipart_AppliesPartsByCondition()
    {
        var lib = Library();
        Assert.Equal(2, lib.Get(B("oak_fence[east=false,north=false,south=false,west=false,waterlogged=false]"))!.Quads.Count);
        Assert.Equal(3, lib.Get(B("oak_fence[east=false,north=true,south=false,west=false,waterlogged=false]"))!.Quads.Count);
        var withEast = lib.Get(B("oak_fence[east=true,north=false,south=false,west=false,waterlogged=false]"))!;
        Assert.Equal(3, withEast.Quads.Count);
        Assert.Contains(withEast.Quads, q => q.CullFace == Face.East); // la parte girada 90° mira al este
        Assert.False(withEast.Occludes);
    }

    [Fact]
    public void Transparency_AndFluids()
    {
        var lib = Library();
        var glass = lib.Get(B("glass"))!;
        Assert.All(glass.Quads, q => Assert.Equal(TextureKind.Cutout, q.Kind));
        Assert.False(glass.Occludes);
        Assert.True(glass.CullsSameBlock);
        var water = lib.Get(B("water[level=0]"))!;
        Assert.All(water.Quads, q => Assert.Equal(TextureKind.Translucent, q.Kind));
        Assert.All(water.Quads, q => Assert.Equal(0x3F76E4u, q.Tint));
        Assert.Null(lib.Get(B("ender_chest[facing=north,waterlogged=false]"))); // sin textura de entidad: caja de color
        Assert.Null(lib.Get(B("air")));
    }

    [Fact]
    public void EntityBlocks_ChestIsBuiltFromItsEntityTexture()
    {
        var lib = Library();
        var south = lib.Get(B("chest[facing=south,type=single,waterlogged=false]"))!;
        Assert.Equal(18, south.Quads.Count); // base, tapa y cerrojo
        Assert.False(south.Occludes);
        // El cerrojo sobresale por el frente: hacia el sur, y al girar el cofre hacia el este, hacia el este.
        Assert.Contains(south.Quads, q => q.Positions.All(p => p.Z == 1f));
        var east = lib.Get(B("chest[facing=east,type=single,waterlogged=false]"))!;
        Assert.Contains(east.Quads, q => q.Positions.All(p => MathF.Abs(p.X - 1f) < 1e-4f));
        // Conducto: carcasa de 6×6×6 centrada; estatua de gólem: 9 piezas (54 caras), con su textura según la oxidación.
        var conduit = lib.Get(B("conduit[waterlogged=false]"))!;
        Assert.Equal(6, conduit.Quads.Count);
        Assert.All(conduit.Quads, q => Assert.All(q.Positions, p => Assert.InRange(p.X, 5 / 16f - 1e-4f, 11 / 16f + 1e-4f)));
        Assert.Equal(54, lib.Get(B("copper_golem_statue[copper_golem_pose=standing,facing=south,waterlogged=false]"))!.Quads.Count);
        // Postura en estrella: brazos levantados por encima de la cabeza (hasta 21/16).
        var star = lib.Get(B("copper_golem_statue[copper_golem_pose=star,facing=south,waterlogged=false]"))!;
        Assert.Contains(star.Quads, q => q.Positions.Any(p => MathF.Abs(p.Y - 21 / 16f) < 1e-4f));
        var sitting = lib.Get(B("copper_golem_statue[copper_golem_pose=sitting,facing=south,waterlogged=false]"))!;
        Assert.True(sitting.Quads.Max(q => q.Positions.Max(p => p.Y)) < star.Quads.Max(q => q.Positions.Max(p => p.Y)));
        Assert.Null(lib.Get(B("oxidized_copper_golem_statue[copper_golem_pose=standing,facing=south,waterlogged=false]"))); // sin su textura
        var left = lib.Get(B("chest[facing=south,type=left,waterlogged=false]"))!;
        Assert.Contains(left.Quads, q => q.Positions.Any(p => p.X < 0.01f) && q.Normal == Face.Up); // se une con su pareja
    }

    [Fact]
    public void BannerPatternsAndPotSherds_ComeFromBlockEntityData()
    {
        var lib = Library();
        var banner = B("white_banner[rotation=0]");
        var plain = lib.Get(banner)!;
        Assert.Same(plain, lib.GetWithData(banner, new Core.Nbt.NbtCompound()));
        Assert.Contains(plain.Quads, q => q.Tint == 0xF9FFFE); // tela teñida de blanco sin dibujos

        // Formato 1.20.5+ y formato antiguo (código «ts», color 14 = rojo): mismo aspecto.
        var modern = new Core.Nbt.NbtCompound { ["patterns"] = new Core.Nbt.NbtList(Core.Nbt.NbtTagType.Compound,
            [new Core.Nbt.NbtCompound { ["pattern"] = new Core.Nbt.NbtString("minecraft:stripe_top"), ["color"] = new Core.Nbt.NbtString("red") }]) };
        var legacy = new Core.Nbt.NbtCompound { ["Patterns"] = new Core.Nbt.NbtList(Core.Nbt.NbtTagType.Compound,
            [new Core.Nbt.NbtCompound { ["Pattern"] = new Core.Nbt.NbtString("ts"), ["Color"] = new Core.Nbt.NbtInt(14) }]) };
        var patterned = lib.GetWithData(banner, modern)!;
        Assert.NotSame(plain, patterned);
        Assert.Same(patterned, lib.GetWithData(banner, legacy));
        // Las dos caras de la tela usan teselas compuestas nuevas, que ya llevan el color (sin tinte).
        Assert.Equal(2, patterned.Quads.Count(q => q.Tint == 0xFFFFFF && !plain.Quads.Any(p => p.Tile == q.Tile)));

        var pot = B("decorated_pot[cracked=false,facing=north,waterlogged=false]");
        var sherds = new Core.Nbt.NbtCompound { ["sherds"] = new Core.Nbt.NbtList(Core.Nbt.NbtTagType.String,
            [new Core.Nbt.NbtString("minecraft:brick"), new Core.Nbt.NbtString("minecraft:brick"), new Core.Nbt.NbtString("minecraft:brick"), new Core.Nbt.NbtString("minecraft:angler_pottery_sherd")]) };
        var decorated = lib.GetWithData(pot, sherds)!;
        Assert.NotSame(lib.Get(pot), decorated);
        Assert.Contains(decorated.Quads, q => q.Normal == Face.North && q.Tile != lib.Get(pot)!.Quads.First(p => p.Normal == Face.North).Tile);
    }

    [Fact]
    public void Mesher_UsesModels_CullsHiddenFaces_AndMergesTextures()
    {
        var lib = Library();
        var s = new Schematic(4, 2, 1);
        for (int x = 0; x < 3; x++) s.SetBlock(x, 0, 0, B("stone"));
        s.SetBlock(3, 0, 0, B("glass"));
        s.SetBlock(0, 1, 0, B("water[level=0]"));
        var palette = SectionMeshBuilder.ResolvePalette(s);
        var models = SectionMeshBuilder.ResolveModels(s, lib);
        var mesh = SectionMeshBuilder.Build(s, palette, Int3.Zero, greedy: true, models: models);
        Assert.All(mesh.Vertices, v => Assert.True(v.Tile >= 0));
        // Piedra: 3 bloques en fila → caras de arriba/abajo/norte/sur unidas (4) + oeste (1); el este lo tapa… el cristal no oculta.
        // El agua (translúcida) va al final.
        Assert.True(mesh.TranslucentStart < mesh.Indices.Length);
        var plain = SectionMeshBuilder.Build(s, palette, Int3.Zero, greedy: false, models: models);
        Assert.True(mesh.FaceCount < plain.FaceCount);
        // La cara de arriba de la piedra bajo el agua sigue dibujándose (el agua no oculta).
        Assert.Contains(plain.Vertices.Where((v, i) => i < plain.TranslucentStart), v => v.Y == 1f && v.X <= 1f);
    }
}
