using SchematicStudio.BlockModels;

namespace SchematicStudio.Renderer3D;

/// <summary>Modelos y texturas del juego para el visor (se cargan del .jar instalado al arrancar; null = solo colores).</summary>
public static class BlockModelProvider
{
    public static BlockModelLibrary? Library { get; set; }
}