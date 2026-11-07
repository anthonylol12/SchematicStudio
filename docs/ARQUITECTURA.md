# Arquitectura de Schematic Studio

## Tecnologías (verificadas en noviembre de 2026)

| Componente | Elección | Motivo |
|---|---|---|
| Runtime | .NET 8 (LTS), C# 12 | Versión de soporte prolongado instalada en el equipo. |
| UI | Avalonia **11.3.22** | Última versión estable de la rama 11. La 12.x existe, pero cambia APIs; migrar más adelante es una decisión aparte. |
| OpenGL | Silk.NET.OpenGL **2.23.0** | Equivalente a OpenTK. Se conecta directamente a `OpenGlControlBase` de Avalonia mediante `GL.GetApi(gl.GetProcAddress)`. Licencia MIT. |
| MVVM | CommunityToolkit.Mvvm 8.4.2 | Generadores de código `[ObservableProperty]` / `[RelayCommand]`. MIT. |
| NBT | Implementación propia (`Core/Nbt`) | Las bibliotecas populares (fNbt) no admiten `TAG_Long_Array`, que necesita Litematica. |
| Pruebas | xUnit 2.9.3 | |
| SQLite | — | Se incorporará en la Fase 2 (base de datos de bloques). |

Todas las dependencias tienen licencia MIT, compatible con cualquier licencia del proyecto.

## Proyectos

```
src/
  SchematicStudio.Core            Modelo común, NBT, versiones, análisis (sin dependencias)
  SchematicStudio.SchematicReader Lectores de formatos + detección + traducción legacy
  SchematicStudio.Renderer3D      Apariencia, mallas, cámara, raycast, control OpenGL
  SchematicStudio.VersionDatabase Versiones, bloques, colores y catálogo oficial de propiedades
  SchematicStudio.BlockMatcher    Similitud de bloques (color, textura, forma, material)
  SchematicStudio.ConversionEngine Conversión de versión, reglas de sustitución
  SchematicStudio.SchematicWriter Escritores de los 5 formatos
  SchematicStudio.FormatConverter Plan de exportación, validación y verificación
  SchematicStudio.BlockEditor     Selección, operaciones y deshacer/rehacer
  SchematicStudio.MaterialLibrary Biblioteca de bloques por categorías
  SchematicStudio.TransformEngine Rotar, reflejar, recortar, origen
  SchematicStudio.ProjectManager  Proyectos .ssproj (modelo, decisiones de conversión e historial)
  SchematicStudio.BlockModels     Modelos y texturas de bloque del .jar instalado (visor)
  SchematicStudio.UI              Aplicación Avalonia (MVVM)
tools/
  SchematicStudio.Cli             Herramienta de línea de comandos (pruebas y diagnóstico)
tests/
  SchematicStudio.Tests           195 pruebas
```

Bloques dibujados como entidad (`EntityBlocks.cs`): cofres, cajas de shulker, cabezas, estandartes y vasijas se reconstruyen con cajas y el desplegado estándar de las texturas de entidad (cada zona se copia a una tesela propia; las del cofre, modelo con Y hacia arriba, se invierten en vertical). Los dibujos de los estandartes (`patterns` desde 1.20.5 o `Patterns` con códigos antiguos) y los fragmentos de las vasijas (`sherds`) se leen de la entidad de bloque: `GetWithData` crea un modelo por combinación (teselas compuestas: base teñida + capas teñidas superpuestas por transparencia) y el mallador lo usa en esa posición (`ResolvePositionModels`). Carteles y camas tienen modelo de bloque desde 26.x. `EntityBlocksExtra.cs`: conducto (carcasa 6×6×6), cabeza de dragón (cráneo y hocico a escala 0,75) y estatuas de gólem de cobre (9 piezas; posturas de pie, sentada, corriendo y en estrella aproximadas con piezas rectas). Con esto todos los bloques visibles de la versión instalada tienen modelo (`cli models`).

## Modelo interno (`Core/Model`)

- `BlockState`: identificador con espacio de nombres más propiedades ordenadas. Inmutable, se compara por su forma canónica `minecraft:oak_stairs[facing=north,half=top]`.
- `BlockStorage`: índices de paleta (`ushort`) en chunks dispersos de 16³. Un chunk sin escribir no ocupa memoria y vale `DefaultIndex` (aire, o `structure_void` en las estructuras). Con `world.schem` (475 millones de posiciones, el 98 % aire) la memoria pasó de 2,5 GB (array denso de `int`) a unos 0,4 GB.
- `Schematic`: paleta + `BlockStorage`. El índice lineal (`IndexOf`) sigue el orden **Y → Z → X**, el mismo que usan Sponge y Litematica. La paleta[0] es siempre aire. Incluye entidades de bloque, entidades, `Origin` (punto de pegado, relativo a la esquina mínima), `WorldOrigin` (posición en el mundo de ese origen, si el formato la guarda), `DataVersion` y las advertencias de importación.
- `structure_void` representa las posiciones que una estructura `.nbt` no define, para no confundirlas con aire. Así se podrán exportar sin pérdidas.

Todos los formatos se traducen a este modelo. La conversión de formatos (Fase 3) consistirá en lector → `Schematic` → escritor, nunca en cambiar la extensión.

## Importación (`SchematicReader`)

1. `NbtSerializer.Read` detecta GZip, ZLib o datos sin comprimir por la cabecera y valida la profundidad y el tamaño de los arrays.
2. `SchematicImporter.DetectReader` elige el lector por la **estructura** del NBT: `Regions` → Litematica, `size`+`blocks` → estructura, `Schematic{Version}` o `Palette`+`BlockData` → Sponge, `Blocks`+`Data` → MCEdit.
3. El lector rellena el `Schematic`, informa del progreso y comprueba la cancelación en cada capa Y.
4. `SchematicAnalyzer` calcula las estadísticas.

Detalles de cada formato:
- **Sponge**: `BlockData` en VarInt; v3 anida los datos en `Schematic.Blocks{Palette, Data, BlockEntities}`.
- **Litematica**: los longs están empaquetados de forma continua (una entrada puede ocupar dos longs). Los bits por entrada son max(2, ⌈log₂ paleta⌉). Un tamaño negativo indica que la región crece hacia coordenadas menores.
- **MCEdit**: ID = `Blocks[i]` + nibble de `AddBlocks` (alto en índices impares, bajo en pares, como hace WorldEdit). Data = nibble bajo.

## Renderizado (`Renderer3D`)

- `BlockAppearanceProvider`: color, forma y tipo (invisible, opaco o translúcido) en el modo simplificado.
- `SectionMeshBuilder`: secciones de dibujo de 32³ (2×2×2 chunks). Las secciones cuyos chunks están todos vacíos ni se generan. Una cara solo se emite si el vecino no la oculta; entre bloques translúcidos iguales (cristal con cristal) se omite. Vértice de 16 bytes: posición (3 floats) + color RGBA8 con el sombreado por orientación ya aplicado.
- Carga progresiva: las mallas se generan en paralelo y se encolan. Un `DispatcherTimer` en el hilo de la interfaz pide fotogramas mientras queden mallas pendientes, y cada fotograma sube mallas durante unos 12 ms como máximo. Avalonia solo atiende las peticiones de fotograma hechas desde el hilo de la UI.
- `SchematicViewport` (Panel) recibe la entrada y genera las mallas en paralelo (`Parallel.ForEach`), empezando por las secciones más cercanas al centro. Las mallas se encolan con un número de generación, de modo que una regeneración más reciente invalida las anteriores.
- `SchematicGlSurface` (`OpenGlControlBase`) sube como máximo 64 secciones por fotograma (carga progresiva sin bloquear la UI) y dibuja las líneas de cuadrícula, ejes, contorno y resaltado. Elige la cabecera GLSL según el contexto: `#version 300 es` (ANGLE) o `330 core`.
- `VoxelRaycaster`: algoritmo de Amanatides–Woo para seleccionar bloques.
- `OrbitCamera`: matrices de System.Numerics (vectores fila), que se suben a GLSL sin trasponer.

## Base de datos de versiones (`VersionDatabase`)

- `BlockDatabaseBuilder` busca los `.jar` en `%APPDATA%\.minecraft\versions` y en `curseforge\minecraft\Install\versions`. Pone primero los oficiales; los de OptiFine, Fabric o Forge repiten versión y se descartan.
- `ClientJarReader` (solo lectura) obtiene:
  - la versión y el DataVersion de `version.json`;
  - la lista de bloques de `assets/minecraft/blockstates/*.json`;
  - el color de cada bloque, resolviendo blockstate → modelo → cadena de `parent` → textura. Admite también el formato 26.x `{"sprite": …}`.
- Las texturas PNG se decodifican con SkiaSharp 2.88.9, la misma versión que usa Avalonia.
- No se guarda ni redistribuye ningún recurso del juego, solo los colores medios.
- `LegacyVersions` deriva 1.8.9–1.12.2 de la tabla de IDs según el ID máximo de cada versión, y añade las variantes guardadas como entidad de bloque (camas, estandartes y cabezas).
- `BlockRenames` contiene los renombrados verificados comparando los `.jar`. Internamente siempre se usa el nombre más reciente.
- `BlockDatabase` se guarda en caché JSON y se invalida si cambian los `.jar` (ruta, tamaño y fecha) o el formato de la caché. Al cargarse, registra los nombres de versión en `MinecraftVersions`. SQLite queda pendiente; de momento basta con un JSON de unos 300 KB.

## Sustitución (`BlockMatcher`) y conversión (`ConversionEngine`)

- `BlockShape.Classify`: familia de forma o función (escalera, losa, muro, valla, panel, puerta, planta, coral, funcional, técnico…). Solo se proponen candidatos de la misma familia, con reservas explícitas: cartel colgante → cartel, muro → valla.
- En las familias Funcional, Otro y Técnico se exige además un nombre relacionado, para no sustituir una hoguera por un observador.
- `BlockSimilarity` puntúa cada candidato así:
  - color: 60 %, ΔE2000 en CIELAB, nulo a partir de ΔE 40;
  - textura: 13 %, diferencia de contraste y de opacidad;
  - familia de material: 15 % (madera, piedra, lana, hormigón…);
  - tokens del nombre: 12 %.
- `VersionConversion` agrupa los estados por bloque y aplica, en este orden:
  1. conservar el bloque si existe en el destino (o renombrarlo);
  2. regla personalizada;
  3. mejor candidato por encima de la similitud mínima;
  4. «sin equivalencia», que conserva el original en el modelo y lo marca para revisión.
- Al cambiar de bloque se copian las propiedades si es de la misma familia, y se quita `waterlogged` al ir a versiones legacy.
- `SetReplacement` y `ResetEntry` permiten editar a mano, y `Rebuild` regenera la construcción con `Schematic.WithPalette`, que copia chunk a chunk con la paleta traducida.
- `SubstitutionRuleSet`: reglas en `%APPDATA%\SchematicStudio\rules.json`, con guardado atómico y exportación/importación.

## Exportación (`SchematicWriter` y `FormatConverter`)

- **`SchematicWriter`:** un escritor por formato. Reciben un `WriterInput`, que contiene la construcción, el estado exacto a escribir por cada índice de paleta (`null` = vacío), el DataVersion y, para `.schematic`, los id:data.
  - `SpongeSchematicWriter`:
    - v2: raíz «Schematic» con `Palette`, `BlockData` VarInt y `BlockEntities` en línea.
    - v3: raíz «» → `Schematic.Blocks{Palette, Data, BlockEntities[{Pos, Id, Data}]}`.
    - En ambas versiones: aire en el índice 0, `Offset` y `Metadata.WEOffset*`.
  - `McEditSchematicWriter`: `Blocks`/`Data` (+ `AddBlocks` si id > 255), `Materials=Alpha`, `TileEntities` con x/y/z, `WEOrigin*`/`WEOffset*`.
  - `LitematicaWriter`:
    - una región con paleta {Name, Properties} (aire en 0) y longs empaquetados en continuo;
    - `Metadata` completo (EnclosingSize, TotalBlocks…);
    - `Version` 6 desde DataVersion 3837 (1.20.5), si no 5.
  - `StructureNbtWriter`: `size`, `palette`, `blocks[{state, pos, nbt}]`, `entities[{pos, blockPos, nbt}]`; las posiciones vacías no se escriben y el aire es opcional.
- **`LegacyShapes`** (al importar `.schematic`): 1.12 no guarda las propiedades que dependen de los vecinos; se calculan como en el juego: conexiones de vallas (madera con madera, ladrillo del Nether aparte, puertas de valla en línea, bloques con cara completa incluidos cristal, hojas y hielo), paneles y barrotes, muros (con poste salvo en tramos rectos; lados «tall» si encima hay un bloque completo u otro muro), redstone (lado, subida a bloques y bajada; un solo lado se prolonga en línea), forma de escaleras (algoritmo de `StairBlock`) y cofres dobles (pareja en sentido horario = «left»). Se calculan sobre los estados originales y se escriben al final. Los raíles toman su forma del `data` legacy. Comprobado con `cli shapecheck`.
- **`LegacyBlockReverseMapping`:** inversa exacta de `LegacyBlockMapping`; una prueba recorre todos los id:data vanilla.
  - Para estados modernos con propiedades nuevas, elige la variante legacy cuyas propiedades estén todas presentes y coincidan en mayor número.
  - Preferencias: agua y lava quietas, hojas que no se descomponen y antorcha con data 5.
  - En cofres, hornos, escaleras de mano, carteles y estandartes de pared y tolvas, la orientación es data 2–5; los estados que también salen de 0/1 se escriben con 2–5 (1.12 corrige 0/1 a 2 al guardar). Comprobado en un servidor 1.12.2 con `cli legacyplace` y `cli verifylegacy`.
- **`SchematicExporter.Plan`:**
  1. Convierte de versión si hace falta: reutiliza la conversión revisada si el destino coincide; si no, convierte con las reglas y la similitud actuales.
  2. Aproxima los bloques «sin equivalencia» con el mejor candidato de su familia (opcional), sin modificar la conversión revisada.
  3. Calcula el estado final de cada entrada de paleta:
     - nombres de la versión de destino (`BlockRenames.NameInVersion`);
     - IDs legacy;
     - aire, con aviso, para lo que no existe.
  4. Valida la compatibilidad formato ↔ versión, el límite de 65535 por eje, el límite de 48 del bloque de estructuras, etc.
- **`SchematicExporter.Export`:**
  1. Serializa (GZip) a un archivo temporal.
  2. Lo **vuelve a leer** con `SchematicImporter` y compara las dimensiones, cada posición, el DataVersion y el número de entidades.
  3. Hace una copia `.bak` si el destino ya existe y lo mueve a su sitio.
  4. Se niega a escribir sobre el archivo original.
- `ConversionEngine.TransferState` solo conserva las propiedades que el bloque de destino tiene según sus blockstates (`BlockDatabase.Properties`, leído de los `.jar`).

## Editor 3D (`BlockEditor`) y biblioteca (`MaterialLibrary`)

- **`Selection`:** posiciones con bloque guardadas como índices lineales (`HashSet<int>`), con bloque principal (el del último clic). Selección por bloque, alternar, caja entre dos esquinas (solo bloques, no aire) o condición sobre el estado (mismo tipo, todo).
- **`EditSession`:** cada operación es una lista de `BlockChange(posición, estado anterior, estado nuevo, entidad anterior, entidad nueva)`.
  - Se guardan **estados, no índices de paleta**, para que el historial siga siendo válido cuando la construcción convertida se regenera con otra paleta.
  - Deshacer y rehacer aplican la lista invertida o la original.
  - Las entidades de bloque se conservan si el tipo no cambia, se eliminan si cambia y viajan con copiar/pegar.
  - `Applied` informa de las posiciones cambiadas.
- **Ediciones sobre la conversión:** `VersionConversion.SetBlockOverride` guarda cada corrección bloque a bloque y `Rebuild` la vuelve a aplicar tras regenerar. También guarda la entidad de bloque que queda en cada posición (`EntityOverrides`), así que un cofre pegado o un cartel cambiado en la vista convertida conserva su contenido.
- **Redibujado parcial:** `SchematicViewport.UpdatePositions` regenera solo las secciones de 32³ que contienen posiciones cambiadas y sus vecinas, y conserva la generación de mallas; la surface sustituye cada sección por clave. A partir de 200.000 posiciones se regenera todo.
- **Ocultar bloques concretos:** `SectionMeshBuilder.Build(…, hiddenPositions)` no dibuja esos bloques y deja visibles las caras de sus vecinos.
- **`BlockLibrary`:** bloques de una versión (sin los técnicos), con categoría deducida de la forma (`BlockShape`), el material (`BlockSimilarity.MaterialOf`) y el nombre, color medido y versión de introducción. El pincel conserva las propiedades del bloque reemplazado solo si son de la misma familia y el destino las tiene (catálogo oficial o blockstates).

## Transformaciones (`TransformEngine`)

- **Origen unificado:** cada lector traduce su forma de guardar el origen a `Origin`/`WorldOrigin` y cada escritor hace lo inverso:
  - Sponge v3: `Offset` = −Origin; `Metadata.WorldEdit.Origin` = WorldOrigin.
  - Sponge v1/v2: `Offset` = posición en el mundo de la esquina mínima (WorldOrigin − Origin); `Metadata.WEOffset*` = −Origin.
  - `.schematic`: `WEOrigin*` = WorldOrigin; `WEOffset*` = −Origin.
  - `.litematic`: `Position` de la región = −Origin. `.nbt`: no guarda origen.
  - `SchematicExporter.VerifyOrigin` comprueba al volver a leer que el origen y la posición se han conservado.
- **`SchematicTransform`:** devuelve siempre una construcción nueva (la original no se toca).
  - `Rotate(s, k)`: giro horario visto desde arriba; posición (x, z) → (L−1−z, x); dimensiones X/Z intercambiadas; el origen se transforma con la misma fórmula, así que la construcción gira alrededor del origen y `WorldOrigin` no cambia.
  - `Mirror(s, X|Z)`: x → W−1−x o z → L−1−z.
  - `Crop(s)`: recorta a la caja de bloques no vacíos; `Origin −= mín` para que nada se mueva en el mundo. Descarta entidades de bloque que queden fuera.
  - Entidades: posición continua (x → W−x…) y `Rotation[0]` (yaw: +90° por giro; −yaw al reflejar en X; 180°−yaw en Z).
- **`BlockStateTransform`:** `facing`/`horizontal_facing` (solo direcciones horizontales), `axis` x↔z en giros impares, `rotation` de 16 pasos (+4 por giro; 16−r en X; 8−r en Z), conexiones `north/east/south/west` (vallas, paneles, muros, redstone, enredaderas), formas de raíl normalizadas a los nombres válidos (`north_south`, `south_east`…), `orientation` de bloques de puzle, y al reflejar `shape` de escaleras, `hinge` de puertas y `type` left/right de cofres.
- **Comprobado contra Minecraft 26.3** (`/place template <t> <pos> <rotación> <reflejo>`, pivote 0,0,0, reflejo antes que giro; `LEFT_RIGHT` invierte Z y `FRONT_BACK` invierte X): mismos resultados en 28 colocaciones. Excepciones: los yunques no se reflejan (como en el juego) y los cofres dobles intercambian `type` left/right al reflejar (el juego no lo hace y los separa).
- **Interfaz:** los cambios de origen solo cambian metadatos (el visor mueve los ejes y el bloque magenta sin regenerar mallas) y se aplican también a la conversión. Las transformaciones geométricas reemplazan la construcción, descartan la conversión (se avisa; las reglas se reaplican al reconvertir) y se guardan en una pila propia de «Deshacer transformación».

## Proyectos, recuperación y validación (Fase 7)

- **`ProjectFile` (.ssproj):** Además de `model.schem`: `history.nbt` (deshacer/rehacer), `conversion_entities.nbt` (entidades corregidas en la vista convertida) y `transforms/N.schem` (la construcción antes de cada una de las 5 últimas transformaciones, con sus nombres en `project.json`). ZIP con `project.json` (`ProjectInfo`: formato, versión de la app, archivo de origen, DataVersion, origen importado, modo de vista y `ConversionState` con versión de origen/destino, similitud mínima, elecciones manuales y ediciones bloque a bloque) y `model.schem`, escrito con `SpongeSchematicWriter` v3 usando la paleta tal cual (sin conversión ni pérdidas: structure void, entidades de bloque, entidades, origen y posición en el mundo). El `.schem` va sin recomprimir dentro del ZIP. Guardado en `.tmp` + reemplazo, con copia `.bak` de la versión anterior.
- **Abrir:** se lee el modelo con el lector Sponge y se restauran los metadatos desde `project.json` (DataVersion 0 y la pista de versión legacy incluidas). La conversión se rehace con `VersionConversion.Run` cuando la base de datos está lista y se reaplican las elecciones manuales y `SetBlockOverride` antes de un único `Rebuild`. Si la versión de destino ya no está instalada, se avisa.
- **Recuperación:** cada sesión crea `recovery/session_<pid>.lock`; un `DispatcherTimer` (120 s; `SCHEMATICSTUDIO_AUTOSAVE_SECONDS` para pruebas) guarda `autosave_<pid>.ssproj` si hubo cambios. Al salir normalmente se borran. Al arrancar, una copia cuyo proceso ya no existe es recuperable; los marcadores huérfanos sin copia se limpian.
- **Cambios sin guardar:** `MarkDirty` en ediciones, transformaciones, cambios de origen y de conversión; título con «●»; al cerrar, Guardar / No guardar / Cancelar.
- **`SchematicValidator`:** importa en solo lectura y comprueba nombres frente a la versión (`BlockDatabase.ForDataVersion`), propiedades con `BlockSchema.Sanitize` si el catálogo está generado, entidades de bloque fuera de límites, repetidas o sobre aire, entidades fuera y límites de formato.
- **Exportación:** las entidades de bloque cuyo bloque se escribe como aire o vacío se omiten (sobre una copia; la construcción mostrada no cambia) y se avisa.
- **Mallado voraz (`SectionMeshBuilder`):** las caras visibles de bloques completos se anotan en máscaras por orientación y plano (32×32 por capa, reutilizadas por hilo) con la clave = color ya sombreado; después se unen en rectángulos (ancho y luego alto). Los bloques de forma incompleta (losas, vallas…) se siguen emitiendo uno a uno. Al dibujarse sin texturas, el resultado es idéntico; las pruebas comprueban que el área total y por color coincide con la del mallado simple.

## Texturas y modelos (`BlockModels`)

- **`BlockModelLibrary.Load(jar)`** lee del `.jar` (solo lectura, solo en memoria) los `blockstates`, `models` y las texturas `textures/block/*.png`. Las texturas se reducen a 16×16 (primer fotograma de las animadas) y se colocan en un atlas RGBA de 1024×1024 (hasta 4096 teselas); cada tesela se clasifica como opaca, recortada (píxeles con alfa 0) o translúcida.
- **`Get(BlockState)`** (con caché): elige la variante cuyas propiedades coinciden (o todas las partes multipart cuyas condiciones `when`/`OR`/`AND`/`a|b` se cumplen), resuelve la cadena `parent` (texturas del hijo con prioridad, elementos del primero que los define; también el formato 26.x `{"sprite": …}`), y genera cada cara con el orden de vértices y las coordenadas de textura por defecto de Minecraft, el giro de la cara, la rotación del elemento (con `rescale`) y la del blockstate (primero X y luego Y, alrededor del centro). `cullface` se gira igual.
- **`BakedModel`:** caras (`BakedQuad`) con tesela, tinte, sombreado, cara que la oculta y si se puede unir; `Occludes` cuando sus 6 lados tienen una cara opaca completa (la hierba también, aunque tenga capa lateral); `CullsSameBlock` para cubos completos y hojas (no se dibujan las caras entre dos iguales). Agua y lava se generan aparte (cubo de 14/16 con la textura `*_still`). Los bloques sin elementos (dibujados como entidad) devuelven null y el mallador usa su caja de color.
- **Mallador:** vértice de 28 bytes (posición, color = tinte × sombreado, u, v, tesela). Las caras completas de cubos sin girar entran en el mallado voraz con clave (tesela, color, translúcida); al unirlas, las coordenadas de textura salen de la posición con la misma orientación que en Minecraft, y el shader repite la tesela con `fract`. Las caras translúcidas se guardan al final de los índices (`TranslucentStart`).
- **Dibujo:** primera pasada opaca/recortada (`discard` con alfa < 0,1) y segunda translúcida con mezcla y sin escribir profundidad. En la translúcida, las secciones se dibujan de lejos a cerca y, dentro de cada una, las caras se ordenan por distancia a la cámara (`SortTranslucent`, solo cuando la cámara se ha movido medio bloque; se vuelven a subir solo esos índices). El atlas se sube una vez (filtro «nearest»).

## Compatibilidad con el juego (comprobada en servidores reales)

- **Cambio de formato en 26.3:** los estados de bloque guardados como compuesto pasaron de `{Name, Properties}` a `{id, properties}`.
  - Comprobado en las estructuras oficiales: 26.2 = DataVersion 4903 con el formato antiguo; 26.3 = 5023 con el nuevo.
  - `FormatChanges.BlockStateUsesIdKeys(dv)` decide qué claves escribir en `.nbt` y `.litematic`; los lectores aceptan ambas.
  - En los chunks de 26.3, la paleta mezcla textos y compuestos (lista heterogénea; los textos van envueltos en `{"": …}`) y la superficie se guarda en `dimensions/minecraft/overworld/region`.
- **Exportar a una versión más nueva:** se escribe el DataVersion original y sus nombres de bloque, para que el DataFixer oficial del juego, de WorldEdit o de Litematica actualice bloques, contenido de cofres y entidades al cargar. Hacia atrás no existe DataFixer, así que se escribe el DataVersion de destino con los bloques adaptados.
- **Catálogo oficial de bloques (`BlockReports`):**
  - Se ejecuta `net.minecraft.data.Main --reports` con el `.jar` de la versión y el Java del launcher (componente indicado en su `.json`).
  - Se lee `reports/blocks.json`: propiedades, valores válidos y estado por defecto.
  - Se guarda en caché en `%APPDATA%\SchematicStudio\reports`.
  - `BlockSchema.Sanitize` quita propiedades inexistentes y corrige valores no válidos, por ejemplo el `powered` de las cabezas en 1.20.1.
- **Herramientas de prueba de la CLI:**
  - `verifyworld` lee las regiones Anvil que guardó el juego y las compara con un archivo exportado.
  - `compare` compara dos construcciones (por ejemplo, la exportada y la que vuelve a guardar WorldEdit).
  - `dumpnbt` y `dumpchunk` muestran la estructura NBT, incluso dentro de un `.jar` (`ruta.jar!interna`).

## Seguridad e integridad (Fase 1)

- Los archivos se abren con `FileAccess.Read`. Hay una prueba que comprueba que el original queda idéntico byte a byte.
- Hay límites de tamaño de archivo (1 GiB), de volumen (512 M posiciones), de profundidad NBT (512) y de tamaño de array (512 MiB).
- Toda la información que se descarta (biomas, ticks, paletas alternativas, IDs legacy desconocidos) se notifica como advertencia, nunca en silencio.
- La configuración se guarda de forma atómica (archivo temporal y después `File.Move`).
