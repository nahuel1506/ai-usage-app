# Seguridad y privacidad

QuotaLab está diseñado bajo un principio estrictamente **local-first** y de **privilegios mínimos**:

## Qué datos se leen y qué se guarda

- **Acceso a cuotas.** QuotaLab utiliza las CLI de los proveedores (`codex app-server`, `agy usage --json` o `agy -p "/usage"`), los informes locales de Claude y el puente opcional `statusLine`. La autenticación queda a cargo de cada proveedor. QuotaLab no extrae tokens OAuth, cookies ni claves del sistema.
- **Consulta automática de Claude.** Está desactivada de fábrica. Cuando la habilitás, el monitor ejecuta [`/usage`](https://code.claude.com/docs/en/commands) desde un directorio temporal vacío en modo seguro, sin herramientas, con cero turnos y sin persistir la sesión. Comprueba la identidad de la CLI antes de atribuir la lectura. Solo acepta los medidores estructurados de la cuenta en una respuesta local sin costo ni turnos de modelo. Las grabaciones excluyen el texto de la respuesta y los identificadores originales.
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

Las reglas comunes, las de cada carpeta y las plantillas se guardan localmente en `laboratory/rules.json`. Los borradores se guardan en `laboratory/templates.json`. Cada ejecución incluye las reglas aplicables antes de la consigna. Podés revisar ese texto en **Ver mensaje completo**. Los criterios de evaluación quedan fuera del mensaje. Evitá incluir secretos en reglas, skills o consignas.

Al iniciar una prueba, QuotaLab guarda localmente la consigna, las reglas, las rutas elegidas, las instrucciones de las skills, una copia base, los cambios y los resultados en `laboratory/` dentro de su carpeta de datos. Por copia también guarda los mensajes públicos que informa la CLI, nombres de herramientas y avisos. No incorpora al registro de conversación los argumentos de herramientas, sus salidas completas ni los bloques de razonamiento. Las respuestas pueden reproducir código o información del proyecto. El voto a ciegas oculta estos mensajes en la interfaz hasta votar. Los datos permanecen en el equipo. Evitá compartir esa carpeta.

**Descartar prueba** elimina el registro y sus copias internas. Las plantillas, los criterios reutilizables y los archivos exportados se conservan aparte. Las carpetas editables se guardan fuera del original y del registro, con una letra por propuesta. Volver a abrirlas conserva los cambios locales. **Abrir terminal en esta copia** abre una consola de Windows en esa carpeta sin ejecutar comandos del proyecto. **Ver página** abre un HTML de la copia con un perfil temporal de Edge. Revisá los archivos y usá datos y credenciales de prueba.

La inspección crea una copia temporal y la descarta. Al iniciar se genera la base común y se comprueba su huella contra la inspección. Si cambió, se interrumpe el inicio para que puedas revisar la nueva copia. La copia excluye enlaces, metadatos de Git, archivos de entorno, claves con nombres conocidos, credenciales reconocibles por nombre y directorios de dependencias. No detecta todos los secretos dentro de archivos fuente. Revisá el contenido y los permisos de tu equipo antes de enviar código al proveedor. El proveedor recibe el mensaje, las skills seleccionadas y los datos que el agente lea mediante comandos. La CLI puede conservar registros propios según el proveedor.

En **Mi proyecto**, la CLI del proveedor se ejecuta en tu equipo sobre una copia temporal del proyecto. Cada propuesta tiene su propia carpeta y directorio de temporales. Las herramientas instaladas, las cuentas y algunos almacenes de paquetes pueden ser compartidos. El acceso a otras rutas depende del proveedor y del sistema operativo. En particular, la ejecución local de Claude Code omite las confirmaciones interactivas. Las instrucciones y la auditoría de las acciones informadas por la CLI no garantizan confinamiento. Usá esta modalidad con proyectos y herramientas en los que confíes.

Los borradores recuperados omiten los antiguos comandos de preparación y verificación. Una entrega histórica que ya tenía una vista previa en Docker puede volver a abrirla usando su configuración guardada. La vista previa valida el motor local y usa una dirección de loopback temporal con un perfil de Edge independiente. Cerrala al terminar.

En Windows se admiten archivos de nube con etiquetas reconocidas. Los enlaces, uniones y puntos de reanálisis desconocidos siguen excluidos. Leer archivos de OneDrive puede requerir que Windows descargue su contenido. Los ejecutables del agente deben estar fuera de las carpetas del proyecto, de las copias y del Laboratorio.

## Controles de seguridad en ejecución

| Superficie | Protección aplicada |
|---|---|
| Subprocesos (`node`, `codex`, `agy`, `claude`) | Invocación directa sin shell (`UseShellExecute = false`, `ArgumentList` / `execFile`), rutas explícitas validadas como absolutas. |
| Sincronización de precios (`pricing-sync.mjs`) | Solo protocolo `https:`, timeout de 8 s, límite máximo de respuesta de **15 MB**, validación numérica de tarifas, `Object.create(null)` y bloqueo de claves `__proto__` / `constructor` / `prototype`. |
| Decodificación JSON en escritorio (`Collector.cs`) | Límite máximo de **16 MB** por línea JSON antes de parsear para evitar agotamiento de memoria. |
| Archivos de grabación | Escritura acotada en `%LOCALAPPDATA%\QuotaLab\poc` (fuera de carpetas sincronizadas como OneDrive). |
