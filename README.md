# Schematic Studio

Aplicación de escritorio para Windows para visualizar, analizar, editar y convertir construcciones de Minecraft.

![Schematic Studio](docs/guia/img/01_ventana_principal.png)

## ⬇️ Descargar

Ve a **[Releases](https://github.com/anthonylol12/SchematicStudio/releases/latest)** y descarga **`SchematicStudio-<versión>-win-x64.zip`**.

1. Descomprime el `.zip`.
2. Abre **`SchematicStudio.exe`**. No hace falta instalar nada (incluye todo lo necesario).
3. Si Windows muestra «Windows protegió su PC», pulsa **Más información → Ejecutar de todas formas**. Aparece porque el programa no está firmado con un certificado de pago.
4. Opcional: clic derecho en **`Instalar.ps1`** → **Ejecutar con PowerShell** para tenerlo en el menú Inicio (sin permisos de administrador).

## 📖 Guía para principiantes

¿Primera vez? La **[guía paso a paso](docs/guia/README.md)** explica todo con capturas: instalar, abrir una construcción, convertirla a otra versión, exportarla, editarla y más.

¿Quieres probar sin tener un archivo? Descarga la **[casa de ejemplo](ejemplos/casa_ejemplo.schem)** (botón «Download raw file») y ábrela con el programa.

> Schematic Studio es un proyecto independiente: no es un producto oficial de Minecraft ni está aprobado por Mojang o Microsoft.

**Estado actual:**
- **Fase 7 completada:** proyectos `.ssproj` (guardan el trabajo completo, incluida la conversión revisada), recuperación automática tras un cierre inesperado, validación de archivos y visor con mallado optimizado.
- **Fase 6 completada:** transformaciones (rotar, reflejar, mover respecto al origen, centrar, ajustar al suelo, recortar, origen y posición en el mundo editables) con el origen conservado en todos los formatos; columna «Región» en la tabla de sustituciones.
- **Fase 5 completada:** editor 3D sobre el modelo (selección, reemplazar, borrar, copiar/pegar, duplicar, ocultar, deshacer/rehacer) y biblioteca de bloques.
- **Fases 1, 3 y 4 completadas:** importación y visor; exportación real a `.schem` (v2 y v3), `.schematic`, `.litematic` y `.nbt` en cualquier versión; conversión entre versiones con sustitución inteligente y edición manual.
- **Fase 2:** base de datos de versiones, colores y propiedades completada; quedan las texturas en el visor y la biblioteca visual.

**Versión 0.8:** visor con las **texturas y formas reales** de Minecraft, ejecutable autónomo para repartir e historial de deshacer guardado en los proyectos.

## Requisitos

- Windows 10 u 11
- [SDK de .NET 8](https://dotnet.microsoft.com/download/dotnet/8.0) (para compilar)
- GPU con OpenGL ES 3.0 / Direct3D 11 (Avalonia usa ANGLE en Windows)
- Para convertir a versiones modernas: tener esas versiones instaladas en el launcher oficial o en CurseForge (se leen sus `.jar` en solo lectura)

## Compilar y ejecutar

**Sin compilar:** descarga o genera `dist\SchematicStudio-<versión>-win-x64.zip`; dentro está `SchematicStudio.exe` (un solo archivo, incluye .NET; no hace falta instalar nada) y `Instalar.ps1` (opcional: acceso en el menú Inicio, sin permisos de administrador). Para generar el paquete: `powershell -File tools\packaging\publicar.ps1`.

**Desde el código:**

```bash
dotnet build
dotnet run --project src/SchematicStudio.UI
dotnet test
```

Opciones de arranque: `SchematicStudio.exe casa.schem|proyecto.ssproj [--to 1.12.2] [--save-project salida.ssproj] [--view original|convertido|comparacion] [--export salida.litematic [--format schem|schem2|schematic|litematic|nbt]]`.

## Qué funciona

| Área | Implementado |
|---|---|
| Importación | `.schem` (Sponge v1, v2, v3), `.schematic` (MCEdit/WorldEdit 6/Schematica), `.litematic` (varias regiones, se combinan), `.nbt` (estructuras). Detección por contenido, no por extensión. Lectura en solo lectura: el original nunca se modifica. Cancelable y en segundo plano. |
| Análisis | Dimensiones, volumen, bloques, aire, structure void, tipos, estados, entidades de bloque, entidades, DataVersion → versión, origen (punto de pegado) y posición en el mundo, unificados para todos los formatos. |
| Base de datos de versiones | Lista exacta de bloques de cada versión instalada (1.14+), leída de los `.jar` oficiales, y de 1.8.9 a 1.12.2 desde la tabla de IDs legacy. Nombres de versión a partir del `version.json` oficial (p. ej. 26.3 = DataVersion 5023). Renombrados oficiales: `grass_path→dirt_path`, `grass→short_grass`, `chain→iron_chain`. Caché en `%APPDATA%\SchematicStudio\blockdb.json`. |
| Colores reales | Color medio de la textura de cada bloque (ponderado por opacidad, con el primer fotograma de las animadas y el tinte de bioma solo donde corresponde). También se usan en el visor. |
| Conversión de versión | Elegir origen (detectado automáticamente) y destino. Se conserva todo lo que existe en el destino; se renombra lo renombrado; se quita `waterlogged` al ir a versiones legacy; el resto se sustituye por el bloque más parecido. |
| Sustitución inteligente | Puntuación = color (CIEDE2000) 60 % + textura (contraste y transparencia) 13 % + familia de material 15 % + nombre 12 %. Solo dentro de la misma forma (escalera por escalera, losa por losa…). Los bloques funcionales, el coral y las formas especiales nunca se sustituyen por algo engañoso. La similitud mínima se ajusta del 20 al 95 %; por debajo, el bloque queda «sin equivalencia» y se avisa. |
| Personalización | Pestaña «Conversiones»: tabla original → nuevo, con cantidad, similitud, estado y región del modelo que ocupan (coordenadas mínima → máxima). **Cambiar…** abre un selector con buscador de todos los bloques de la versión de destino, ordenados por similitud. **Regla** guarda la elección y la aplica en futuras conversiones. Se pueden exportar e importar las reglas (JSON). ↺ vuelve a la propuesta automática. |
| Exportación | **Archivo → Exportar…** (Ctrl+E): `.schem` Sponge v3 (WorldEdit 7.3+, FAWE) o v2 (WorldEdit 7.0–7.2), `.schematic` (MCEdit/WorldEdit 6, IDs numéricos), `.litematic` y `.nbt` (bloque de estructuras / `/place template`). Desde cualquier formato de entrada a cualquiera de salida. Si la versión elegida es distinta de la del original, se convierte (usando tu conversión revisada si coincide). Antes de escribir se muestra un informe: bloques que no existen en esa versión, aproximaciones y propiedades que no se pueden representar. Después de escribir, el archivo se **vuelve a leer y se compara bloque a bloque**. El original nunca se sobrescribe y, si el destino ya existe, se guarda una copia `.bak`. |
| Formatos y versiones | `.schematic` solo para 1.8.9–1.12.2; `.schem`, `.litematic` y `.nbt` para 1.13+, con los nombres de bloque propios de cada versión (`grass`/`short_grass`, `chain`/`iron_chain`…). Traducción de ida y vuelta a IDs legacy comprobada para los más de 2.000 id:data vanilla, conservando orientaciones de escaleras, losas, troncos, puertas, camas, cofres, hornos, dispensadores, pistones, puertas de valla, calabazas y repetidores. |
| Editor 3D | Edición directa sobre el modelo:
<br>• **Selección:** clic, Ctrl+clic (añadir/quitar), Mayús+clic (todos los del mismo tipo), Alt+clic ×2 (región), seleccionar todo.
<br>• **Operaciones:** reemplazar por el pincel (conservando orientación y demás propiedades válidas), borrar, copiar/pegar, duplicar en 6 direcciones, ocultar/mostrar.
<br>• **Historial:** deshacer/rehacer, independiente para el original y el convertido.
<br>• **Contenido de los bloques:** el de cofres y carteles viaja al copiar, se quita al cambiar el tipo y vuelve al deshacer.
<br>• **Sobre la conversión:** las correcciones bloque a bloque se conservan aunque cambies una sustitución o regla.
<br>• **Rendimiento:** solo se redibujan las secciones afectadas y las estadísticas se actualizan al momento. |
| Transformaciones | Panel **TRANSFORMACIONES** (panel derecho):
<br>• **Origen / punto de pegado** editable (X, Y, Z): el bloque que WorldEdit coloca en tu posición al pegar. En el visor, los ejes salen de él y el bloque de origen se marca en magenta.
<br>• **Posición en el mundo (anclaje)** editable, o quitarla: la que usa `//paste -o`.
<br>• **Mover el modelo** respecto al origen con botones X/Y/Z ± y paso configurable.
<br>• **Rotar** 90° (horario/antihorario) y 180°, **reflejar** en X o Z alrededor del origen: se giran también las orientaciones (`facing`, `axis`, `rotation` de carteles y cabezas, conexiones de vallas, muros, paneles y redstone, raíles, bisagras de puertas, cofres dobles, forma de escaleras), las entidades de bloque y las entidades (posición y orientación).
<br>• **Centrar origen** (centro de la base), **ajustar al suelo**, **origen en el bloque seleccionado**, **recortar el aire sobrante** (sin mover los bloques en el mundo).
<br>• **Deshacer transformación** y **Restablecer posición** (vuelve a la construcción y posición importadas). El archivo original nunca se modifica.
<br>• Origen y posición se conservan al exportar: Sponge v3 (`Offset` + `Metadata.WorldEdit.Origin`), Sponge v2 (`Offset` + `WEOffset`), `.schematic` (`WEOrigin` + `WEOffset`), `.litematic` (posición de la región). Las estructuras `.nbt` no guardan origen (se avisa). |
| Proyectos `.ssproj` | **Archivo → Guardar proyecto** (Ctrl+S) / **Guardar como** (Ctrl+Mayús+S) / **Proyecto → Abrir proyecto**. Guarda la construcción tal como está (ediciones, rotaciones, origen y posición), la versión de destino, la similitud mínima, las sustituciones elegidas a mano y las ediciones sobre la conversión; al abrirlo se rehace la conversión con esas decisiones y se vuelve al mismo modo de vista. Es un ZIP con `project.json` y `model.schem` (Sponge v3 sin pérdidas). Se guarda de forma atómica con copia `.bak`, nunca encima del archivo original. Si hay cambios sin guardar, al cerrar se pregunta. También guarda el **historial de deshacer/rehacer** del editor (con el contenido de cofres y carteles de cada cambio; hasta 2 millones de cambios, se descartan los más antiguos si hay más). También guarda las últimas 5 transformaciones (rotar, reflejar, recortar…) para poder deshacerlas al reabrir, y las correcciones hechas en la vista «Convertido», incluido el contenido de cofres y carteles. No se guarda el historial de deshacer de la vista «Convertido» (sus correcciones sí). |
| Recuperación | Cada 2 minutos, si hay cambios, se guarda una copia en `%APPDATA%\SchematicStudio\recovery`. Si la aplicación se cierra de forma inesperada (o se cuelga y se mata), al volver a abrirla se ofrece **Recuperar / Descartar / Más tarde**; también en **Proyecto → Recuperar trabajo no guardado**. Al cerrar normalmente la copia se borra. Varias ventanas abiertas a la vez no se pisan. |
| Validación | **Herramientas → Validar archivo…** (y `cli validate`): comprueba sin modificarlo que el archivo se lee, que sus bloques existen en la versión que declara y que sus propiedades son válidas (catálogo oficial), y que las entidades de bloque y entidades están dentro y sobre un bloque. |
| Biblioteca de bloques | Todos los bloques de la versión elegida, con color real, categoría (Construcción, Decoración, Naturaleza, Madera, Piedra, Minerales, Cristales, Iluminación, Redstone, Transporte, Utilidad, Otros), versión de introducción y buscador. El bloque elegido es el pincel; también se puede tomar del modelo (cuentagotas). |
| Comparación | Visor en modo Original / Convertido / Comparación (colores por estado con leyenda). Al hacer clic en una fila se localizan sus bloques en el modelo. |
| Texturas y formas | Botón **Texturas** (y Vista → Texturas del juego). Se leen del `.jar` más reciente instalado, en solo lectura y solo en memoria (no se copia ningún recurso del juego): estados de bloque (variantes y multipart con condiciones), cadena de modelos, elementos con sus caras, coordenadas y giros de textura, rotaciones de elemento y de bloque. Se dibujan escaleras, vallas, muros, paneles, puertas, trampillas, plantas en cruz, raíles, redstone, etc. con su forma real; texturas recortadas (hojas, cristal) y translúcidas (agua, hielo, cristal tintado) en una segunda pasada; tinte de bioma para hierba y hojas. El mallado voraz se mantiene: las caras iguales se unen y la textura se repite bloque a bloque. En el modo comparación se usan colores por estado. |
| Visor 3D | OpenGL (escritorio 3.3 o ES 3.0). Chunks dispersos y mallas por secciones de 32³ con eliminación de caras ocultas y **mallado voraz** (las caras contiguas del mismo color se unen en un rectángulo: −36 % de caras y −13 % de memoria en una construcción de 7,5 millones de posiciones muy detallada; −89 % en un cubo macizo), generadas en paralelo y subidas a la GPU de forma progresiva. Órbita, desplazamiento, zoom, vistas, cuadrícula, ejes, contorno y dimensiones. Selección de bloque por rayo. |
| Interfaz | Ventana nativa de Windows (minimizar, maximizar, cerrar). Tema oscuro, paneles redimensionables y contraíbles, explorador, recientes, materiales, propiedades del bloque (textura, versión de introducción, resultado de la conversión), estadísticas, registro, advertencias y errores, arrastrar y soltar. |

## Pruebas realizadas

- 174 pruebas automáticas (`dotnet test`). Incluyen proyectos `.ssproj` de ida y vuelta (también con DataVersion 0 legacy y structure void), el validador, el mallado voraz (misma área y colores que sin él) y Incluyen rotaciones (4 giros = identidad), reflejos (2 = identidad), orientaciones de bloque y raíles, recorte, y exportación de modelos transformados con origen y posición en el mundo a `.schem` v2/v3 y `.litematic`. Incluyen pruebas de ida y vuelta en los 5 formatos de salida, la cadena `.schem` → `.schematic` → `.litematic` → `.nbt`, la traducción legacy de todos los id:data y pruebas con los `.jar` reales de 26.3, 1.20.1 y 1.12.2.

### Pruebas dentro del juego

Se hicieron con servidores de Minecraft locales y sin ventana (26.3, 1.21.11 y 1.20.1), usando los archivos y el Java que ya instaló el launcher, con un mundo plano desechable.

- **Estructuras `.nbt` colocadas con `/place template`:** 5 construcciones reales en las 3 versiones. Después se leyó el mundo que guardó el propio juego y se comparó bloque a bloque. Resultados: entre el 99,0 % y el 100 % de bloques idénticos. Las diferencias son física del juego sobre el contenido original:
  - hierba bajo bloques sólidos que pasa a tierra;
  - hojas no persistentes que se descomponen;
  - plantas, alfombras y tallos sin soporte que se caen;
  - 56 girasoles a los que ya les faltaba la mitad superior en el archivo original.
- **Estados de bloque validados con `/setblock`:** todos los usados en los `.schem` y `.litematic` exportados fueron aceptados por el juego (26.3: 1.724 de 1.724 · 1.21.11: 906 de 906 · 1.20.1: 1.737 de 1.737).
- **WorldEdit 7.4.2 real** (servidor Fabric 1.21.11): carga los `.schem` v2 y v3 exportados (incluidos los convertidos desde 1.12, desde 1.20.1 y desde 26.2) y, al volver a guardarlos, coincide el 100 % de los bloques y de las entidades de bloque. Además aplica su DataFixer a los archivos de versiones anteriores.
- **Errores que estas pruebas encontraron y que están corregidos:**
  - **Estructuras `.nbt` para 26.3:** la paleta pasó a usar `{id, properties}` en lugar de `{Name, Properties}` (cambio entre 26.2 y 26.3). Se colocaban vacías; ahora se escriben con el formato correcto y se leen ambos formatos. Afecta también a `.litematic`.
  - **Cabezas y calaveras exportadas a 1.20.1:** llevaban la propiedad `powered`, que no existe en esa versión. Ahora las propiedades se validan con el **catálogo oficial de bloques** de cada versión, que se genera una vez con el propio juego (`--reports`).
  - **Construcciones antiguas exportadas a versiones nuevas:** se escriben con su DataVersion original para que Minecraft, WorldEdit y Litematica las actualicen con su DataFixer (así se conserva también el contenido de cofres y carteles).
  - **`.schematic` (1.12):** las dos mitades de puertas y plantas dobles se combinan al importar; antes el juego las eliminaba por no coincidir.
- 20 de 20 exportaciones de construcciones reales verificadas: 4 construcciones (26.2, 1.20.1, 1.12 legacy y una pequeña) a los 5 formatos. También se probaron 3 exportaciones desde la propia aplicación.
- 98 de 98 construcciones reales importadas sin errores.
- 44 de 44 conversiones válidas: una construcción de 26.2 y otra legacy convertidas a cada una de las 22 versiones. En todos los casos, todos los bloques resultantes existen en la versión de destino o están marcados para revisión.
- **Giros y reflejos comparados con los del propio Minecraft (26.3):** 4 estructuras (3 reales con escaleras, losas, trampillas, muros, raíles y troncos, y una de prueba con 197 estados orientables: escaleras en todas sus formas, puertas, cofres dobles, carteles, cabezas y estandartes en sus 16 giros, raíles, palancas, campanas, repetidores, comparadores, camas, bloques de puzle, redstone, vallas, paneles y muros). Cada una se colocó con `/place template` y cada giro y reflejo de Minecraft (90°, 180°, 270°, espejo X, espejo Z y espejo + giro: 28 colocaciones) y se comparó bloque a bloque, incluidas forma y conexiones, con la versión girada por Schematic Studio. Resultado: **las mismas coincidencias que la colocación sin girar** (100 % en la construcción del tren; el resto, la misma física del juego que sin girar: hojas que caen, raíles y camas sin soporte, escaleras aisladas que se recalculan).
  - Encontró una diferencia, ya corregida: Minecraft no refleja los **yunques** (son simétricos); ahora tampoco se reflejan.
  - Diferencia intencionada: al reflejar, Minecraft **separa los cofres dobles** en dos sencillos (no intercambia izquierda/derecha). Schematic Studio los intercambia, y colocando sus archivos en el juego se comprobó que siguen siendo cofres dobles.- **`.schematic` en Minecraft 1.12.2 real** (servidor oficial descargado de Mojang y verificado por su SHA-1, mundo plano desechable): se colocaron con `/setblock` dos construcciones exportadas (un árbol y la estructura de prueba con 197 orientaciones) y se leyó el id:data que guardó el propio juego. Resultado: 100 % de bloques correctos y 99,6 % con el mismo id:data; las únicas diferencias son raíles sueltos que el juego endereza al colocarlos uno a uno.
  - Encontró un error, ya corregido: cofres, hornos, escaleras de mano, carteles y estandartes de pared mirando al norte se exportaban con data 0, que 1.12 no admite (lo cambiaba por 2).
  - En el árbol se cayeron 135 plantas que en la construcción original estaban encima de hojas (el juego las quita al actualizar; viene del original).
- Proyectos y recuperación comprobados en la app: guardar con conversión a 1.12.2 y volver a abrir (se rehace la conversión y el modo «Convertido»); rotar, matar el proceso y volver a abrir (se ofrece recuperar y se recupera el modelo rotado).
- Validador ejecutado sobre 28 exportaciones reales: todas válidas. Encontró un fallo, ya corregido: al exportar a una versión anterior, las entidades de bloque de bloques que se exportan como aire (p. ej. 16 estantes de 26.3 al ir a 1.20.1) se escribían igualmente; ahora se omiten y se avisa.
- Transformaciones comprobadas en la app con construcciones reales: centrar, ajustar al suelo, mover, rotar, reflejar, recortar, deshacer y restablecer.
- Flujo manual comprobado en la app: elegir otro bloque con el selector, guardarlo como regla y verificar que la regla se aplica sola al volver a convertir.

## Limitaciones conocidas

- **Litematica no se ha podido probar con el mod:** es un mod solo de cliente y no funciona en un servidor sin ventana. Sus estados de bloque sí se han validado en el juego, pero conviene cargar un `.litematic` exportado en tu cliente. El número de versión que se escribe (5, o 6 desde 1.20.5) sigue la convención de Litematica.
- **WorldEdit:** desde la consola del servidor no se puede elegir mundo para `//paste`, así que se comprobó cargando y volviendo a guardar con WorldEdit, no pegando en el mundo.
- **Entidades de bloque** (contenido de cofres, carteles…): se copian tal cual. Si se exportan a una versión con otro formato de NBT (p. ej. 1.21 → 1.12) puede que el juego no lea todo su contenido; se avisa en el informe.
- **`.nbt` grandes:** el bloque de estructuras solo carga hasta 48×48×48 desde su interfaz (se avisa); para tamaños mayores, usa `/place template`.
- **Versiones 1.13–1.18:** solo están disponibles si se instalan en el launcher; lo mismo con cualquier versión moderna que no esté instalada.
- **Catálogo oficial de bloques:** para validar propiedades se genera la primera vez que se usa una versión como destino (unos segundos) y requiere el Java que instala el launcher. Si no está disponible, se avisa y se usan datos aproximados.
- **Visor:** los bloques que el juego dibuja como entidad se reconstruyen con su textura de entidad: cofres (normal, trampa, ender, de cobre y dobles), cajas de shulker, cabezas y calaveras, estandartes (con su color y sus dibujos, leídos de la entidad de bloque en el formato actual o en el antiguo) y vasijas decoradas (con sus fragmentos). Carteles y camas usan el modelo de bloque del juego. También el conducto (inactivo), las estatuas de gólem de cobre (en sus cuatro posturas, aproximadas con piezas rectas, y con su grado de oxidación) y la cabeza de dragón. Las cabezas de jugador usan la piel por defecto (la real habría que descargarla de Mojang). El tinte de hierba y hojas es el del bioma llanuras. Las caras translúcidas (agua, hielo, cristal tintado) se dibujan de lejos a cerca y se reordenan al mover la cámara.
- **Tintes:** las hojas de roble pálido y algunos bloques con tinte fijo usan el color de su textura sin tintar (no se inventa el tinte).
- **Traducción legacy** (`.schematic`): la forma de los raíles se lee del archivo, y las conexiones de vallas, paneles, barrotes, muros y redstone, la forma de las escaleras y los cofres dobles se calculan con los bloques vecinos, como hace el juego (en construcciones hechas en el juego coincide entre el 93 y el 100 %; las hechas con herramientas pueden tener conexiones que el juego no produciría y que no se pueden recuperar). Los muros son altos donde tienen un bloque encima; se aproximan algunos casos raros de redstone.
- Importar `.litematic` reales no se ha probado (no había ninguno en el equipo); `.nbt` sí, con las estructuras oficiales del juego.

### Herramienta de línea de comandos

```bash
dotnet run --project tools/SchematicStudio.Cli -c Release -- inspect <archivo|carpeta>...
dotnet run --project tools/SchematicStudio.Cli -c Release -- versions
dotnet run --project tools/SchematicStudio.Cli -c Release -- convert <archivo> --to 1.12.2 [--min 60]
dotnet run --project tools/SchematicStudio.Cli -c Release -- match cherry_planks --to 1.12.2
dotnet run --project tools/SchematicStudio.Cli -c Release -- export casa.schem --format McEdit --to 1.12.2 --out casa_112
dotnet run --project tools/SchematicStudio.Cli -c Release -- compare esperado.schem leido.schem
dotnet run --project tools/SchematicStudio.Cli -c Release -- validate <archivo|carpeta>...
dotnet run --project tools/SchematicStudio.Cli -c Release -- legacyplace casa.schematic <x> <y> <z> ordenes.txt   # /setblock para 1.12
dotnet run --project tools/SchematicStudio.Cli -c Release -- verifylegacy <mundo_1.12> casa.schematic <x> <y> <z>
dotnet run --project tools/SchematicStudio.Cli -c Release -- transform casa.nbt casa_girada.nbt --rotate 1 [--mirror X|Z]
dotnet run --project tools/SchematicStudio.Cli -c Release -- verifyworld <carpeta_mundo> estructura.nbt <x> <y> <z> [--strict]
dotnet run --project tools/SchematicStudio.Cli -c Release -- verifyworld <carpeta_mundo> estructura.nbt <x> <y> <z>
```

## Hoja de ruta

| Fase | Contenido | Estado |
|---|---|---|
| 1 | Interfaz, importación, visor 3D | ✅ |
| 2 | Base de datos de bloques, colores, versiones y biblioteca | ✅ (texturas y modelos en el visor desde 0.8) |
| 3 | Conversión bidireccional de formatos (SchematicWriter, FormatConverter) | ✅ |
| 4 | Conversión de versiones y sustitución inteligente | ✅ |
| 5 | Editor 3D, selección múltiple/región, deshacer/rehacer, paleta | ✅ |
| 6 | Estadísticas, transformaciones, comparador | ✅ |
| 7 | Exportación, validación, proyecto `.ssproj`, recuperación, optimización | ✅ |

Consulta [docs/ARQUITECTURA.md](docs/ARQUITECTURA.md) para el diseño técnico.
