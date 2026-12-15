# QuotaLab

[Por hacer · Auditoría y mejoras pendientes de cuota y precios de API](README-POR-HACER.md)

Aplicación de escritorio **local-first** para Windows que monitorea en vivo el consumo real de cuota, tokens y costo equivalente de API para **OpenAI Codex**, **Google Antigravity** y **Claude Code**.

> **Privacidad por diseño:** todo corre localmente en tu equipo. Las vistas previas de tus preguntas solo viven en memoria y **nunca se escriben en disco**; no se leen ni exportan credenciales, cookies ni texto de conversaciones.

## Características principales

- **Monitoreo multiproveedor en paralelo (`Codex`, `Antigravity` y `Claude Code`):**
  - **Codex:** consulta cuota oficial en vivo (`5 horas` y `Semanal`) vía `codex app-server` (`account/rateLimits/read`) y analiza rollouts locales (`.jsonl` / `.jsonl.zst`) con caché incremental.
  - **Antigravity:** consulta la cuota con `agy usage --json` agrupando por pool (`Gemini` y `Claude/GPT`, ventanas de `5 horas` y `Semanal`) y lee las bases locales de `~/.gemini/antigravity/conversations/*.db` en modo solo lectura.
  - **Claude Code:** consulta cuota oficial (`5 horas` y `Semanal`) mediante el bridge de `statusLine` y lee los historiales JSONL locales sin tocar credenciales ni tokens de sesión.
- **Equivalente API en USD**
  - Calcula el costo equivalente por **llamada**, por **pregunta**, por **sesión** y en ventanas de **24 h · 7 días · 30 días**.
  - Aplica la tarifa estándar por modelo y por solicitud. Separa entrada nueva, lectura y escritura de caché, y salida con razonamiento. El equivalente es una referencia para comparar actividad. El porcentaje de suscripción y la factura real pueden seguir reglas diferentes.
  - El contexto largo se evalúa en cada llamada. Por ejemplo, el umbral es de 272.000 tokens de entrada en Astra 6.2 y 6.3, 200.000 en Gemini 3.1 Pro y 100.000 en Claude Haiku 5.5. El catálogo registra las excepciones por modelo.
  - Calcula el ahorro teórico por lectura de caché, la proporción de entrada reutilizada y las alertas de desperdicio.
  - **Sincronización automática cada 24 h** del catálogo público de precios en segundo plano, con tarifas oficiales fechadas como base prioritaria.
## Vistas de la aplicación

- **Resumen** reúne los saldos disponibles y sus reinicios por cuenta y grupo. Seleccioná una fila para ver las lecturas de las últimas 5 horas y de los últimos 7 días. En las cuentas «Solo semanal», la gráfica semanal ocupa todo el ancho. Las flechas recorren cada gráfica por separado. **Mayor caída** señala el mayor descenso medido y permite abrir el período en **Chats** cuando se conoce su origen. Al pasar por un saldo podés consultar la estimación de prompts restantes.
- **Chats** abre la bitácora de la cuenta. El panel lateral reúne tus proyectos y chats. Desde **Todos los proyectos** podés ver el consumo de la cuenta y cómo se reparte entre proyectos, modelos y niveles de esfuerzo.
- **Consumo estimado** se identifica con ≈. Cuando varios prompts comparten una baja de cuota, QuotaLab usa los tokens y el modelo de cada llamada para repartirla. El detalle del prompt muestra el método y la validación disponible. El historial se recalcula al cargarlo y la estimación queda separada de lo medido. [Cómo se calcula](MEASUREMENT_METHODOLOGY.md#reparto-estimado-de-cuota-compartida).
- **Benchmarks** abre la **Biblioteca** por categorías. Elegí el nombre para preparar la prueba o la cantidad de corridas para ver sus resultados. **Crear prueba** permite escribir una consigna desde cero. **Usar mi proyecto** trabaja con copias independientes. **Ranking** compara las configuraciones evaluadas. En **Resumen → Mi plan** podés ver el equivalente API de los últimos 30 días y cuántas llamadas tienen precio.
- Abrí **Configuración** desde la barra lateral o con **Ctrl + ,**. El diálogo se cierra con la X, con **Esc** o haciendo clic afuera. En **General** elegí la paleta, el modo oscuro y los avisos. **Agentes** reúne las instalaciones y herramientas. En **Datos** podés buscar versiones, exportar un respaldo y elegir qué historial limpiar.

En **Todos los proyectos**, elegí una ventana de 5 h o una semana según tu plan. El período vigente lleva un punto y la leyenda **En curso**. El subrayado indica el período que estás consultando. Las flechas recorren el historial y podés invertir el orden de las fechas.

El gráfico representa el 100 % de la cuota e incluye el saldo sin usar. La tabla muestra cinco proyectos por página, agrupa el consumo de las demás páginas y separa el uso sin atribuir. Hacé clic en una fila o en su segmento para abrir el proyecto. En **Modelos y esfuerzo**, la cuota por prompt es la mediana de las mediciones completas y la duración media se calcula solo cuando se registró el tiempo. Al abrir una fila podés comparar sus mediciones con los últimos 30 días del mismo modelo y esfuerzo en la cuenta, el proyecto o el chat que elegiste.

Al elegir un **proyecto**, la misma franja muestra cuánto consumió en cada período de la cuenta. El centro del gráfico indica la cuota del proyecto. Cada fila muestra el último prompt del chat en ese período, la hora o fecha, las mediciones completas y el consumo atribuido. Elegí la fila o su segmento para abrir el chat en ese mismo período. **Resto de la cuenta** reúne los otros proyectos, los benchmarks y el uso sin atribuir. Podés consultar el detalle desde el centro del gráfico.

En **Chats**, elegí el agente en la barra principal. A su derecha se abre **Proyectos**, con el buscador y las carpetas de ese agente. Usá la flecha de una carpeta para ver sus chats o hacé clic en un nombre para abrir su actividad. La cabecera indica tu ubicación.

Podés plegar la barra principal para ganar espacio. El directorio permanece abierto mientras estás en Chats. **Ctrl + K** te lleva al buscador de Chats desde cualquier sección. Podés fijar un chat con el pin y usar **Alt + ←**, **Alt + →** y **Alt + ↑** para volver, avanzar y subir un nivel.

Dentro de un **chat**, elegí un período en la franja superior o usá **Todo el historial** para consultar todas las fechas. La lista muestra seis prompts por página, con el modelo, el esfuerzo, la duración y, cuando hay lecturas, el estado de medición y la cuota del período elegido. Usá la lupa para buscar por mensaje, modelo o esfuerzo. Hacé clic en una fila o presioná Enter para consultar las cuotas disponibles, la duración, las llamadas, el contexto máximo, la caché y el equivalente API del prompt. Podés recorrer los demás prompts sin cerrar el detalle.

**Modelos y esfuerzo** agrupa todos los prompts del período o del historial que elegiste, aunque busques un mensaje o cambies de página. La duración media usa los tiempos registrados. La mediana de cuota por prompt solo incluye mediciones completas.

Debajo de **Modelos y esfuerzo**, **Skills usadas** cuenta una vez cada skill por prompt, incluidas las de agentes vinculados. En **Todos los proyectos** muestra en cuántos proyectos se usó cada una. Dentro de un proyecto muestra en cuántos chats. Si el agente carece de lecturas de cuota se usa la actividad de calendario disponible de los últimos 30 días.

Elegí una skill para seguirla desde un proyecto hasta los prompts donde se cargó. El listado y los modelos del directorio se recalculan con esos prompts. La cuota y el equivalente API corresponden a los prompts completos y pueden aparecer en varias skills. La cabecera y la tabla de skills conservan los totales del período. Al cambiar de ventana en el directorio, el filtro se conserva si hay coincidencias.

Dentro del chat, el filtro afecta solo a la lista de prompts. También podés buscar por nombre de skill con la lupa. El inspector muestra hora, nombre y origen. Usá la × para quitar el filtro o cambiá de período.

**Por vos** indica un pedido explícito asociado a una carga. **Agente** es una inferencia cuando el historial permite detectar la carga sin un pedido explícito. **Sin definir** indica que falta contexto. El lector busca invocaciones, instrucciones cargadas o lecturas de archivos de skills instaladas. Las menciones por sí solas quedan fuera. Puede faltar una skill reutilizada de un turno anterior o una carga sin evidencia en el registro. La detección tampoco demuestra que se haya seguido cada instrucción de la skill.

### Cómo interpretar el consumo

En **Chats**, *Sin aislar* muestra cuánto consumo ya figuraba en la primera lectura y qué parte se midió entre varios turnos. Si faltan lecturas o un turno cruza un reinicio, QuotaLab lo señala sin repartir el consumo entre los chats.

En **Benchmarks → Importar y exportar**, los JSON detallados que recibiste se consultan en **Importados**. **Locales** conserva tus pruebas y capturas de chats o prompts. Solo las pruebas ejecutadas por QuotaLab con una cuenta identificable suman consumo de benchmarks en esa cuenta. Los registros anteriores sin origen verificable siguen disponibles para consultar.

En **Resumen**, el error por prompt compara la baja típica que se habría estimado con lo que se midió después. [Cómo se calculan las mediciones](MEASUREMENT_METHODOLOGY.md)

### Revisar y repetir una prueba

Cada tarea de la **Biblioteca** muestra su último resultado y el consumo registrado. El **Historial** reúne las corridas locales, capturas y proyectos. En ventanas anchas aparece a la derecha. En ventanas angostas, pulsá **Historial** o usá el buscador para verlo en la misma página. Buscá por tarea, modelo, proveedor o proyecto. Una sola corrida abre directamente la evidencia. Cuando hay varias, elegí la que quieras revisar en la comparación. Los saldos anterior y posterior se muestran cuando ambas lecturas son comparables y se excluyen de las exportaciones.

**Repetir con cambios** recupera el modelo, las skills, las rondas y los límites de una prueba del catálogo en su pantalla de preparación. Se propone ejecutar en serie para aislar la cuota. Si cambió el catálogo o las skills difieren de las anteriores, aparece un aviso antes de ejecutar.

### Ranking y eficiencia

En **Benchmarks → Biblioteca**, elegí una tarea para preparar una corrida. **Preparar lote** permite marcar varias tareas y ejecuta todas las seleccionadas, incluso las que quedan fuera de una búsqueda. Podés revisar la selección borrando la búsqueda y activando **Solo marcadas**. Una lista vacía deja la ejecución deshabilitada.

Elegí **Reservas y despachos** para probar asignación de inventario, eventos fuera de orden y recuperación tras una interrupción. Es un reto propio de Python con 32 pruebas ocultas de igual peso. Su etiqueta de dificultad es una hipótesis. El selector muestra cuántos criterios quedaron sin resolver en las últimas corridas comparables y avisa si todas pasaron.

Para probar con y sin skills, elegí las skills del modelo y marcá **Probar también sin skills**. Con dos esfuerzos y una ronda se generan cuatro resultados. Para repetir la misma configuración, aumentá las rondas.

**Ranking → Mis resultados** toma la última corrida evaluada de cada configuración para cada tarea comparable. Cada tarea pesa lo mismo. Las configuraciones incompletas aparecen debajo, con las pruebas que faltan. Podés limitar la comparación a una categoría. Las capturas, las importaciones y las elecciones manuales de proyectos quedan fuera del ranking personal.

La tabla muestra el puntaje y el consumo de 5 horas y semanal. Seleccioná una fila para ver también el tiempo medio y el costo API estimado. El gráfico prioriza la cuota semanal y luego la de 5 horas cuando hay datos comparables. La frontera de Pareto relaciona el puntaje con el tiempo, el costo API estimado o las cuotas. Arriba a la izquierda se obtiene más puntaje con menos recursos. Las cuotas requieren mediciones completas del mismo grupo. El eje API usa el extremo inferior de cada rango estimado. La tabla conserva las configuraciones que carecen de datos para un eje.

### HARD-51 en Docker local

En **Benchmarks → Biblioteca → HARD-51**, buscá un repositorio y elegí un caso. Para empezar, probá **NodeBB · Limpieza de imágenes de portada y perfil** con un modelo y una ronda. Para combinar casos usá **Preparar lote**, buscá HARD-51 y marcá las tareas. «Todas las nativas» excluye estos casos. Cada modelo, variante y ronda consume cuota por separado.

Necesitás Python 3, Docker disponible en el PATH con motor local Linux x86-64, la CLI del proveedor con sesión iniciada y acceso a GitHub y GHCR. Cada contenedor tiene un límite de 4 GiB y una CPU. La primera descarga de NodeBB es de unos 828 MiB comprimidos. El tamaño de la imagen cambia según el caso y Docker reutiliza las capas que ya tiene. Reservá espacio adicional para descomprimirlas. Las descargas y la verificación de integridad se hacen antes de la medición inicial.

Se usan los [51 casos de SWE-bench Pro V2](https://github.com/scaleapi/SWE-bench_Pro-os/blob/66f92766bba642462d4bbe5479e83f91f9211862/v2/README.md) con revisión e imágenes fijadas en `config/hard51.json`. Es un protocolo local de QuotaLab, distinto del oficial con Harbor y Modal. El agente dispone de hasta 60 pasos y 50 minutos, o del límite configurado si es menor. Los comandos se ejecutan sin red ni carpetas del equipo montadas. El proveedor recibe la consigna y el historial reciente de comandos. Las skills elegidas se incluyen como texto. La verificación aplica el parche a un segundo contenedor limpio sin red, con un límite de 20 minutos. Si las pruebas necesitan servicios externos, el resultado puede diferir de la ejecución oficial.

El caso aporta un acierto únicamente cuando pasan todas las comprobaciones exigidas. El detalle muestra el desglose. Sin veredicto válido queda sin puntaje. La lectura de cuota final comienza al entregar el parche. Evitá usar la misma cuenta mientras se ejecuta el modelo. Un guion indica falta de datos, y una lectura compartida no permite atribuir toda la caída a la corrida.

Para comprobar NodeBB sin consultar a un modelo, ejecutá en PowerShell `$env:QUOTALAB_HARD51_SMOKE='1'` y luego `python -B -m unittest poc/test_hard51.py`. La prueba usa el parche de referencia en una carpeta temporal. Quitá la variable después con `Remove-Item Env:QUOTALAB_HARD51_SMOKE`.

### Optimización avanzada

Son tres adaptaciones locales con evaluación propia. Cada corrida se puntúa sobre 100 con la media de 12 instancias reproducibles. Cada instancia tiene 6 segundos. Una respuesta inválida o fuera de tiempo aporta cero. Si el evaluador queda incompleto, falta el puntaje. Una solución válida en todos los casos puede recibir menos de 100 puntos.

- **Empaquetado de poliominós** mide la densidad del rectángulo que encierra las piezas.
- **Red ferroviaria** mide la ganancia tras construir la red en relación con el ingreso máximo teórico.
- **Planificación por ciclos** divide una cota inferior por los ciclos que requiere la solución. Alcanzar la cota puede ser imposible.

El puntaje de estas tareas representa calidad. En las demás pruebas automáticas se usa el porcentaje de aciertos. El tiempo del agente y el consumo de cuota se registran por separado. Comunidad v1 no incluye los tres retos porque su formato solo transmite conteos de aciertos. Los procesos locales y los directorios temporales de cada caso no constituyen un entorno de seguridad para código no confiable.

### Comparar con otras instalaciones

1. Ejecutá una tarea en **Benchmarks → Biblioteca**. Para que los resultados se puedan comparar, usen la misma versión de QuotaLab, tarea, método, plan, grupo de cuota, versión de la herramienta, límite de tiempo y selección de skills. Pueden variar modelo y esfuerzo.
2. Entrá en **Benchmarks → Ranking → Comunidad → Preparar mi aporte**. Revisá las corridas compatibles de tus perfiles activos y elegí **Guardar archivo**. Por defecto se prepara una tarea con todas sus corridas aptas, incluso las fallidas con puntaje. Podés elegir otra o incluir todas si caben en el archivo. Vos decidís a quién enviárselo.
3. En la otra instalación, usá **Benchmarks → Ranking → Comunidad → Importar aporte**. Revisá cuántas corridas se agregarían y confirmá. En **Aportes recibidos** podés quitar las de una instalación. Reimportar el mismo archivo no suma repeticiones.
4. Elegí una tarea y, si hay varios grupos, las condiciones que querés comparar. **Incluir mis pruebas** incorpora tus resultados a la media. La línea **Yo** muestra tu puntaje para esa configuración. Desmarcá la opción para ver solo aportes recibidos.

El intercambio es local y voluntario. Los archivos no están firmados. El identificador seudónimo distingue instalaciones, no acredita personas. Los resultados previos sin protocolo, el Laboratorio y los JSON detallados de **Importar y exportar** quedan fuera de Comunidad. Revisá [qué se comparte](SECURITY.md) y [cómo se calcula la clasificación](MEASUREMENT_METHODOLOGY.md#comparación-entre-instalaciones).

## Laboratorio de proyectos

En **Benchmarks → Usar mi proyecto**, elegí la carpeta y escribí una consigna común. Cada fila tiene su modelo, esfuerzo y skills y trabaja en una copia independiente. Podés preparar hasta ocho propuestas, incluso con el mismo modelo. Por defecto se toma el último commit de Git. Elegí **Archivos actuales** para incluir trabajo sin confirmar o usar una carpeta sin Git. Podés guardar la configuración como plantilla. En **Reutilizar criterios** podés guardar solo los nombres y pesos de la evaluación o recuperar los de una plantilla sin cambiar el proyecto ni los modelos.

1. Elegí **Modificar copia** o **Solo informe**. Para comparar cambios se usa una base común, con una copia aislada por propuesta. En **Aislamiento de los modelos** se comprueba la imagen Linux de Docker. Para editar archivos necesita Python 3 y tar. La aplicación del proyecto se puede levantar después en tu propio entorno.
2. Al terminar, compará la respuesta, las mediciones y los archivos de cada propuesta. **Guardar y abrir copias** abre la carpeta común. **Abrir carpeta** lleva directo a la propuesta elegida y prepara las copias si todavía no existen. Quedan en subcarpetas A, B y las demás letras disponibles en el destino elegido para las copias. Para un proyecto completo, levantá cada copia con el procedimiento habitual del proyecto. Si una propuesta entrega un solo HTML, **Ver página** lo abre en Edge con un perfil temporal. Registrá qué probaste en **Mi evaluación**. El modo a ciegas muestra el uso por letra y revela los modelos al guardar el voto.

Si configurás **Verificación opcional en Docker**, el laboratorio ejecuta solo los comandos que indiques. La imagen tiene que incluir los runtimes y las dependencias de esos comandos.

- Si el proyecto usa npm, **Preparar paquetes de npm** admite un `package-lock.json` v2 o v3 en la raíz, con paquetes públicos fijados por SHA-512. Descarga esos archivos antes del intento y ejecuta la instalación sin red ni scripts de instalación. Para otras herramientas, prepará una imagen de confianza con sus dependencias. Usá el campo de preparación para datos descartables y servicios locales. Los servicios de una misma propuesta comparten contenedor y se comunican por loopback.
- Activá solo las comprobaciones útiles. Los comandos parten de `/lab`. Para pruebas ocultas elegí una carpeta externa y apuntá a `_hidden_eval`, por ejemplo `python3 -m unittest discover -s _hidden_eval -v`. Antes de consumir cuota se prueban sobre la copia inicial las comprobaciones y la vista previa solicitadas. Un caso que falla sirve para comparar una reparación. Si faltan pruebas ejecutables, corregí el comando o desactivá esa verificación.
- Con un comando de vista previa y puerto definidos, **Comparar capturas** toma la página inicial de cada copia en el mismo tamaño. Podés desplazarlas juntas o superponerlas con un deslizador. La imagen Linux debe incluir Firefox o Chromium capaz de ejecutarse sin privilegios. La imagen habitual de Node carece de navegador. **Comparar en Edge** abre ventanas independientes de escritorio, tablet o móvil. Los tamaños cambian el ancho de la ventana. La vista previa utiliza HTTP local, sin WebSockets, cookies de la aplicación, servicios externos ni credenciales de producción. Una nueva vista empieza con datos nuevos. Se cierra al salir o al cabo de una hora.
Podés elegir una propuesta, declarar un empate o guardar observaciones en **Mi evaluación**. El total de archivos de cada propuesta abre sus cambios completos frente a la base. Los criterios con pesos se activan por separado. Después de votar a ciegas también podés continuar desde una entrega, exportar un parche o crear un repositorio independiente con ramas `base` y `proposal`.

El modo **Controlado** permite comparar proveedores con las mismas herramientas. Cada paso pide una respuesta y el modelo puede entregar junto con el último comando. Si todos los participantes son de Codex, **Sesión de Codex** conserva el contexto en una sesión efímera por propuesta y cuenta operaciones sobre la copia. El límite es de 1 a 240 pasos u operaciones, con 60 por defecto, además del tiempo elegido. No compares estos conteos entre modalidades.

Consultá [cómo interpretar pruebas y tiempos](MEASUREMENT_METHODOLOGY.md#verificaciones-del-laboratorio) y [qué se guarda y se envía](SECURITY.md#laboratorio).

## Abrir en Windows

Para Windows 10 u 11, descargá el portable para [Windows x64](https://github.com/nahuel1506/ai-usage-app/releases/latest/download/QuotaLab-win-x64.exe) o [Windows ARM64](https://github.com/nahuel1506/ai-usage-app/releases/latest/download/QuotaLab-win-arm64.exe). El ejecutable incluye .NET, Node.js y los colectores. Detecta los agentes instalados y muestra los que podés usar. Si instalás otro agente después, usá **Consultar uso** para detectarlo.

Si usás Antigravity y falta `agy`, en **Resumen** aparece **Instalar lector de cuota**. QuotaLab descarga el ejecutable oficial de Google y verifica su firma. Usá **Iniciar sesión** si la herramienta requiere acceso a tu cuenta. Las pruebas de benchmarks pueden requerir Python o Docker, según la tarea.

La versión portable busca actualizaciones al abrir y cada 30 minutos de forma predeterminada. Cuando termina de descargar y verificar una versión, aparece **Actualizar app**. La aplicación se reinicia para aplicarla y conserva la configuración y las mediciones locales.

## Compilar y publicar

Para compilar desde el repositorio se usan el SDK de .NET 10 y Node.js 24. Todo se maneja desde un único script (`build.ps1`) con dos modos:

**1. Build de prueba (rápido, para desarrollar y probar cambios):**

```powershell
.\build.ps1
```

Ejecuta las pruebas unitarias, compila la app en Release y actualiza `Abrir QuotaLab.exe` en la raíz (ignorado por Git). Al hacer `git push` solo se sube el código fuente: nunca se suben ejecutables ni se publican Releases automáticamente.

**2. Build y publicación de Release (cuando una versión vale la pena distribuir):**

```powershell
.\build.ps1 release          # sube automáticamente el número de versión (ej. 1.0.1 -> 1.0.2)
.\build.ps1 release 1.1.0    # o especificando la versión exacta
```

Compila el portable de Windows x64 en una carpeta temporal, valida su tamaño (límite 512 MiB del actualizador / 2 GiB de GitHub Releases), publica la [release en GitHub](https://github.com/nahuel1506/ai-usage-app/releases) con su SHA-256 y limpia los temporales. Agregá `-Runtime all` para incluir también ARM64 o `-Local` para probar los ejecutables antes de publicarlos.

Las pruebas de interfaz requieren Windows y el SDK de .NET 10. Usan datos ficticios y no inician los agentes.

```powershell
node --test poc/activity-windows.test.mjs poc/analysis-scopes.test.mjs poc/model-history.test.mjs poc/measurements.test.mjs poc/poc.test.mjs poc/antigravity.test.mjs poc/claude.test.mjs poc/pricing.test.mjs poc/architecture.test.mjs poc/skill-usage.test.mjs
python -B -m unittest -v poc/test_benchmarks.py poc/test_optimization.py poc/test_lab_snapshot.py poc/test_laboratory.py poc/test_lab_preview.py
dotnet run --project tests/QuotaLab.UiChecks -c Release
```

Para incluir las pruebas reales de contenedores, usá una imagen local de confianza `node:22-bookworm` y habilitá `QUOTALAB_TEST_DOCKER=1`. La comprobación opcional `QUOTALAB_TEST_PYTHON` recibe la ruta del intérprete para validar las huellas del catálogo desde WPF sin ejecutar modelos.

Para medir el rendimiento local, usá la misma máquina y la misma configuración Release en ambas versiones.

- `dotnet run --project tests/QuotaLab.UiChecks -c Release -- --profile` informa duración, CPU, bytes asignados y memoria del proceso al construir la ventana, visitar Benchmarks y volver a entrar. Usa una carpeta temporal sin mostrar la ventana. El tiempo medido excluye la compilación, el dibujo inicial en pantalla y la conexión a cuentas. Compará las medianas de varias ejecuciones en procesos independientes.
- Con `QUOTALAB_PROFILE_CHECKS=1` las pruebas habituales también miden los pedidos a la vista previa, las consultas sobre 1.200 corridas, la lectura de un índice de 16.000 sesiones y el redibujado de tres proveedores con 500 muestras cada uno. Los tiempos son diagnósticos y no condicionan el resultado de las pruebas.

## Estructura del proyecto

```text
├── build.ps1                    # Tests + compilación + publicación de Releases en GitHub
├── config/                      # Configuración compartida y definiciones de benchmarks
├── desktop/                     # App de escritorio WPF (.NET 10) con fronteras verificadas
│   ├── Core/                    # Núcleo puro (configuración, modelos, formateo, JSON)
│   ├── Modules/                 # Dominios aislados (Collection, Analytics, Pricing, Benchmarks, Updates)
│   └── Presentation/            # Vistas modulares, gráficas vectoriales y 12 temas (6 paletas × claro/oscuro)
└── poc/                         # Colectores pasivos, motor analítico (Node.js 24) y runner de benchmarks (Python)
    ├── providers/               # Adaptadores aislados para Codex, Antigravity y Claude Code
    ├── analytics/               # Tarifas oficiales, sincronización 24h, analítica y alertas de desperdicio
    ├── benchmarks/              # Runner nativo, aislamiento anti-trampa, tareas Frontier/Extreme y evaluadores
    └── *.test.mjs               # Suite de pruebas unitarias y de arquitectura
```

## Documentación técnica

- [Arquitectura del sistema](ARCHITECTURE.md)
- [Metodología de medición y precios API](MEASUREMENT_METHODOLOGY.md)
- [Seguridad y privacidad](SECURITY.md)
- [Guía CLI de colectores y pruebas](poc/README.md)
