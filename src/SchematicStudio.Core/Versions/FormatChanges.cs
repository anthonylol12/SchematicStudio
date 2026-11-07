namespace SchematicStudio.Core.Versions;

/// <summary>
/// Cambios de formato de datos de Minecraft que afectan a la lectura/escritura de archivos,
/// comprobados con los archivos oficiales de cada versión.
/// </summary>
public static class FormatChanges
{
    /// <summary>
    /// En 26.3 los estados de bloque guardados como compuesto pasaron de {Name, Properties} a
    /// {id, properties} (estructuras .nbt; Litematica usa el mismo serializador del juego).
    /// Verificado en los .jar: 26.2 (DataVersion 4903) usa el formato antiguo y 26.3 (5023) el nuevo.
    /// Se desconoce la snapshot exacta del cambio, así que se usa el nuevo para todo DataVersion &gt; 4903.
    /// </summary>
    public const int LastDataVersionWithNameKeys = 4903;

    public static bool BlockStateUsesIdKeys(int dataVersion) => dataVersion > LastDataVersionWithNameKeys;
}
