using SchematicStudio.Core.Model;

/// <summary>
/// Casa de ejemplo propia (no procede de ningún archivo de usuario) para las capturas de la guía: casita con tejado
/// de escaleras, ventanas, puerta, chimenea, jardín con valla, estanque y un cerezo. Incluye bloques modernos
/// (cerezo, ladrillos de barro, linternas) para enseñar la conversión a versiones antiguas.
/// </summary>
internal static class DemoHouse
{
    public static Schematic Build()
    {
        var s = new Schematic(21, 14, 19) { DataVersion = 4671, Name = "Casa de ejemplo", Author = "Schematic Studio", Origin = new Int3(10, 1, 18) };
        void B(int x, int y, int z, string state) => s.SetBlock(x, y, z, BlockState.Parse(state));
        void Fill(int x0, int y0, int z0, int x1, int y1, int z1, string state)
        {
            for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++) B(x, y, z, state);
        }

        // Terreno y camino.
        Fill(0, 0, 0, 20, 0, 18, "grass_block[snowy=false]");
        for (int z = 13; z <= 18; z++) B(10, 0, z, "dirt_path");

        // Casa: cimientos, suelo, paredes con esquinas de tronco, ventanas y puerta.
        const int x0 = 4, x1 = 16, z0 = 3, z1 = 12;
        Fill(x0, 1, z0, x1, 1, z1, "stone_bricks");
        Fill(x0 + 1, 1, z0 + 1, x1 - 1, 1, z1 - 1, "spruce_planks");
        for (int y = 2; y <= 5; y++)
        {
            for (int x = x0; x <= x1; x++) { B(x, y, z0, "oak_planks"); B(x, y, z1, "oak_planks"); }
            for (int z = z0; z <= z1; z++) { B(x0, y, z, "oak_planks"); B(x1, y, z, "oak_planks"); }
            foreach (var (cx, cz) in new[] { (x0, z0), (x1, z0), (x0, z1), (x1, z1) }) B(cx, y, cz, "oak_log[axis=y]");
        }
        foreach (int x in new[] { 6, 7, 13, 14 }) for (int y = 3; y <= 4; y++)
        {
            B(x, y, z0, "glass_pane[east=true,north=false,south=false,waterlogged=false,west=true]");
            B(x, y, z1, "glass_pane[east=true,north=false,south=false,waterlogged=false,west=true]");
        }
        foreach (int z in new[] { 6, 9 }) for (int y = 3; y <= 4; y++)
        {
            B(x0, y, z, "glass_pane[east=false,north=true,south=true,waterlogged=false,west=false]");
            B(x1, y, z, "glass_pane[east=false,north=true,south=true,waterlogged=false,west=false]");
        }
        B(10, 2, z1, "oak_door[facing=south,half=lower,hinge=left,open=false,powered=false]");
        B(10, 3, z1, "oak_door[facing=south,half=upper,hinge=left,open=false,powered=false]");
        B(9, 4, z1 + 1, "lantern[hanging=false,waterlogged=false]");
        B(9, 3, z1 + 1, "oak_fence[east=false,north=true,south=false,waterlogged=false,west=false]");
        B(9, 2, z1 + 1, "oak_fence[east=false,north=true,south=false,waterlogged=false,west=false]");

        // Tejado a dos aguas de escaleras de abeto con cumbrera de losas.
        for (int k = 0; k <= 5; k++)
        {
            int zn = z0 - 1 + k, zs = z1 + 1 - k, y = 6 + k;
            if (zn > zs) break;
            for (int x = x0 - 1; x <= x1 + 1; x++)
            {
                if (zn == zs) { B(x, y, zn, "spruce_slab[type=bottom,waterlogged=false]"); continue; }
                B(x, y, zn, "spruce_stairs[facing=south,half=bottom,shape=straight,waterlogged=false]");
                B(x, y, zs, "spruce_stairs[facing=north,half=bottom,shape=straight,waterlogged=false]");
            }
            // Hastiales.
            for (int z = zn + 1; z < zs; z++) { B(x0, y, z, "oak_planks"); B(x1, y, z, "oak_planks"); }
        }
        // Chimenea de ladrillos de barro (bloque moderno).
        for (int y = 2; y <= 12; y++) B(14, y, 5, y < 6 ? "cobblestone" : "mud_bricks");
        B(14, 13, 5, "campfire[facing=north,lit=true,signal_fire=false,waterlogged=false]");

        // Interior.
        B(5, 2, 4, "chest[facing=south,type=single,waterlogged=false]");
        B(6, 2, 4, "crafting_table");
        B(7, 2, 4, "furnace[facing=south,lit=false]");
        B(15, 2, 10, "red_bed[facing=west,occupied=false,part=head]");
        B(14, 2, 10, "red_bed[facing=west,occupied=false,part=foot]");
        Fill(5, 2, 11, 7, 3, 11, "bookshelf");
        B(10, 5, 7, "lantern[hanging=true,waterlogged=false]");

        // Jardín: valla con puerta, flores, estanque y un cerezo.
        for (int x = 1; x <= 19; x++)
        {
            string f = "oak_fence[east=true,north=false,south=false,waterlogged=false,west=true]";
            if (x != 10) B(x, 1, 17, f); else B(x, 1, 17, "oak_fence_gate[facing=south,in_wall=false,open=false,powered=false]");
            B(x, 1, 1, f);
        }
        for (int z = 2; z <= 16; z++)
        {
            B(1, 1, z, "oak_fence[east=false,north=true,south=true,waterlogged=false,west=false]");
            B(19, 1, z, "oak_fence[east=false,north=true,south=true,waterlogged=false,west=false]");
        }
        foreach (var (x, z, f) in new[] { (5, 14, "poppy"), (6, 15, "dandelion"), (7, 14, "blue_orchid"), (13, 14, "oxeye_daisy"), (14, 15, "cornflower"), (15, 14, "allium") })
            B(x, 1, z, f);
        Fill(15, 0, 14, 17, 0, 15, "water[level=0]");
        for (int y = 1; y <= 4; y++) B(3, y, 14, "cherry_log[axis=y]");
        for (int y = 4; y <= 6; y++)
        for (int dz = -2; dz <= 2; dz++)
        for (int dx = -2; dx <= 2; dx++)
        {
            if (Math.Abs(dx) + Math.Abs(dz) + (y == 6 ? 2 : 0) > 3 || (dx == 0 && dz == 0 && y < 5)) continue;
            int x = 3 + dx, z = 14 + dz;
            if (x < 0 || z > 16) continue;
            B(x, y, z, "cherry_leaves[distance=1,persistent=true,waterlogged=false]");
        }
        return s;
    }
}
