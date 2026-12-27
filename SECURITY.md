# Seguridad y privacidad

QuotaLab está diseñado bajo un principio estrictamente **local-first** y de **privilegios mínimos**:

## Qué datos se leen y qué se guarda

- **Sin credenciales ni RPCs privados:** nunca se extraen tokens OAuth, cookies ni claves del sistema. Las cuotas se consultan únicamente mediante las interfaces oficiales documentadas (`codex app-server`, `agy usage --json` / `agy -p "/usage"` y el puente oficial opt-in `statusLine` de Claude Code).
- **Lectura pasiva de historial:** los rollouts de Codex, las bases SQLite de Antigravity y las transcripciones `.jsonl` de Claude Code se abren exclusivamente en modo de **solo lectura** (`readOnly: true`).
- **Prompts y vistas previas en memoria.** El índice de Chats usa fragmentos breves. Al abrir un prompt, la interfaz puede solicitar el texto de sus mensajes al monitor local, con un límite de 262.144 unidades UTF-16 por mensaje. Las preguntas, los nombres de proyectos y el bloque `analytics` quedan fuera de las grabaciones `.jsonl`.
- **Ficha de la skill.** Al abrirla se busca el `SKILL.md` actual en los directorios locales de instalación de agentes y plugins. Solo se leen archivos UTF-8 de hasta 256 KiB. El visor muestra texto sin ejecutar instrucciones ni abrir enlaces. Las rutas de las conversaciones no se usan para abrir archivos.
- **Seudonimización local:** los identificadores de cuenta, sesión, turno y proyecto se seudonimizan con HMAC-SHA256 usando una sal aleatoria por corrida o un secreto local por usuario (`%LOCALAPPDATA%\QuotaLab\quota-scope.key`, permisos `0600`).
- El historial local de benchmarks conserva el origen, el plan observado o los límites disponibles y, cuando existe, el mismo identificador seudónimo de cuenta o perfil que usan las lecturas de cuota. El JSON detallado de Resultados omite ese identificador, la previsión, el protocolo y el origen local. Puede incluir texto de evaluación y nombres de pruebas o skills. Tratá ese archivo como privado. Toda importación se registra como externa aunque el archivo declare otro origen. Una copia de seguridad del historial local conserva esos datos y debe tratarse como privada.
- **Separación del repositorio:** el `.gitignore` excluye grabaciones (`*.jsonl`), bases de datos (`*.db`, `*.sqlite`), cachés (`pricing-cache.json`), claves (`*.key`), configuraciones personales (`project-folders.json`) y binarios compilados (`*.exe`).

## Aportes de Comunidad

**Preparar mi aporte** muestra una vista previa. Guardar genera un JSON en la ubicación que elegís. QuotaLab no lo sube ni lo envía. El archivo contiene identificadores seudónimos de instalación y corrida, ID y versión de la tarea, huellas de evaluación y skills, proveedor, plan y tipo de identificación, grupo de cuota, modelo, variante, esfuerzo, versión de la herramienta, modo, método, límite, duración, criterios, veredicto y las dos lecturas de cuota con su estado. Se excluyen mensajes, datos de cuenta, rutas, código, fechas, logs y nombres de skills. La huella de un conjunto de skills puede reconocerse si otra persona ya conoce ese conjunto.

El identificador aleatorio de la instalación se conserva en `community.json` junto con los aportes recibidos. Las copias de seguridad y la migración de datos incluyen ese archivo. Eliminar un aporte local no revoca las copias que otras personas ya recibieron. Evitá difundir el JSON detallado o la copia de seguridad como si fueran aportes.

El formato `quotalab.community.v1` admite hasta 5.000 corridas y 8 MiB por archivo. El registro local admite 40.000 corridas y 64 MiB. El lector valida formato, campos, límites y coherencia, rechaza la propia instalación y bloquea cambios incompatibles de una corrida ya conocida. La confirmación usa los datos revisados. El formato carece de firma y una persona puede editar los valores o crear varias identidades. Importá archivos de fuentes que conozcas.

## Laboratorio

Al iniciar un experimento, QuotaLab guarda localmente la consigna, la configuración, las rutas elegidas, las instrucciones de las skills, una copia base, las pruebas ocultas, los cambios por propuesta y los resultados en `laboratory/` dentro de su carpeta de datos. **Descartar prueba** elimina ese registro y sus copias internas. Las plantillas, los criterios reutilizables y los archivos exportados se conservan aparte. **Guardar copias** crea directorios editables con una letra por propuesta en el destino elegido, fuera del original y del registro del experimento. Volver a abrir las copias conserva los cambios locales. **Ver página** abre un HTML de la copia con un perfil temporal de Edge. Excluye el registro de ejecución y las pruebas ocultas. Ejecutá las copias con datos y credenciales de prueba en el entorno que elijas. Los criterios guardados contienen nombres y pesos. El manifiesto privado conserva los identificadores de las pruebas de referencia para comparar cada propuesta. No compartas esa carpeta.

La inspección crea una copia temporal y la descarta. Al iniciar se genera la base común y se comprueba su huella contra la inspección. Si cambió, se interrumpe el inicio para que puedas revisar la nueva copia. La copia excluye enlaces, metadatos de Git, archivos de entorno, claves con nombres conocidos, credenciales reconocibles por nombre y directorios de dependencias. No detecta todos los secretos dentro de archivos fuente. Revisá el contenido y los permisos de tu equipo antes de enviar código al proveedor. El proveedor recibe la consigna, las skills seleccionadas, un resumen de la estructura y los datos que el agente lea mediante comandos. La CLI puede conservar registros propios según el proveedor.

En **Copias locales**, la CLI del proveedor se ejecuta en tu equipo sobre una copia temporal del proyecto. Los permisos dependen del proveedor y del entorno local. Usá esta modalidad con proyectos y herramientas en los que confíes.

En modo controlado el proveedor devuelve acciones de texto y QuotaLab limita las herramientas de la CLI. Codex se ejecuta con el equipo anfitrión en modo de solo lectura. En la sesión efímera se habilita una sola herramienta MCP, `quotalab.run`. Un intermediario local transmite el comando al contenedor de esa propuesta. La entrega requiere una traza compatible con las operaciones registradas. Las denegaciones locales de la CLI pueden quedar fuera de la traza. En ambos modos una revisión usa un usuario distinto sin permisos de escritura sobre el proyecto, omite la preparación y solo admite un informe. La exportación se limita a propuestas de código.

En modo Docker, los comandos propuestos, la preparación, las verificaciones y las vistas previas se ejecutan en contenedores Linux locales sin red, sin montar el proyecto ni el socket Docker, con la raíz de solo lectura y con un usuario sin privilegios. La transferencia de archivos es por entrada y salida estándar. Las propuestas nunca se ejecutan como comandos del sistema anfitrión. Elegí imágenes de confianza, sin secretos integrados ni volúmenes. El host, los ejecutables instalados y Docker forman parte de la base de confianza.

La opción de npm conecta al anfitrión con `registry.npmjs.org` para descargar únicamente los archivos fijados en la copia inicial. Los proveedores reciben texto para inferencia. La vista previa usa una dirección de loopback temporal y un perfil de Edge independiente. Probá con datos ficticios. Los comandos de pruebas pueden producir resultados engañosos si se altera el verificador desde el código evaluado. Las pruebas ocultas se agregan después del trabajo del agente en un entorno nuevo. Los resultados locales no constituyen una certificación contra fraude.

Las capturas automáticas se toman dentro de cada contenedor por separado. El navegador de la imagen solo necesita la página inicial por loopback. Los archivos de la base y de la propuesta se validan y transfieren directamente sin reconstruir una carpeta temporal en el equipo para la vista previa. La aplicación valida los PNG recibidos y los mantiene en memoria hasta cerrar las capturas o cambiar la selección o el tamaño. La comparación interactiva en Edge sigue disponible por separado.

Al activar Docker, el editor comprueba el motor local y la imagen antes de iniciar el experimento. Las verificaciones y la vista previa que elijas se ensayan primero sobre la copia inicial. Un conflicto entre cambios de preparación y del agente impide guardar una entrega mezclada. Si al repetir la preparación se altera una ruta propuesta, se bloquea esa verificación o vista previa. El proceso de limpieza usa el mismo motor aunque cambie el contexto de Docker. La vista previa reutiliza conexiones internas solo dentro de esa sesión, sin publicar puertos del contenedor. Cada sesión valida su propia autorización.

En Windows se admiten archivos de nube con etiquetas reconocidas. Los enlaces, uniones y puntos de reanálisis desconocidos siguen excluidos. Leer archivos de OneDrive puede requerir que Windows descargue su contenido. Los ejecutables del agente deben estar fuera de las carpetas del proyecto, las pruebas ocultas y el almacenamiento del Laboratorio.

## Controles de seguridad en ejecución

| Superficie | Protección aplicada |
|---|---|
| Subprocesos (`node`, `codex`, `agy`, `claude`) | Invocación directa sin shell (`UseShellExecute = false`, `ArgumentList` / `execFile`), rutas explícitas validadas como absolutas. |
| Sincronización de precios (`pricing-sync.mjs`) | Solo protocolo `https:`, timeout de 8 s, límite máximo de respuesta de **15 MB**, validación numérica de tarifas, `Object.create(null)` y bloqueo de claves `__proto__` / `constructor` / `prototype`. |
| Decodificación JSON en escritorio (`Collector.cs`) | Límite máximo de **16 MB** por línea JSON antes de parsear para evitar agotamiento de memoria. |
| Archivos de grabación | Escritura acotada en `%LOCALAPPDATA%\QuotaLab\poc` (fuera de carpetas sincronizadas como OneDrive). |
