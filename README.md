# QuotaLab

Aplicación de escritorio **local-first** para Windows que monitorea en vivo el consumo real de cuota, tokens y costo equivalente de API para **OpenAI Codex**, **Google Antigravity** y **Claude Code**.

> **Privacidad por diseño:** todo corre localmente en tu equipo. Las vistas previas de tus preguntas solo viven en memoria y **nunca se escriben en disco**; no se leen ni exportan credenciales, cookies ni texto de conversaciones.

## Características principales

- **Monitoreo multiproveedor en paralelo (`Codex`, `Antigravity` y `Claude Code`):**
  - **Codex:** consulta cuota oficial en vivo (`5 horas` y `Semanal`) vía `codex app-server` (`account/rateLimits/read`) y analiza rollouts locales (`.jsonl` / `.jsonl.zst`) con caché incremental.
  - **Antigravity:** consulta la cuota con `agy usage --json` agrupando por pool (`Gemini` y `Claude/GPT`, ventanas de `5 horas` y `Semanal`) y lee las bases locales de `~/.gemini/antigravity/conversations/*.db` en modo solo lectura.
  - **Claude Code:** consulta cuota oficial (`5 horas` y `Semanal`) mediante el bridge de `statusLine` y lee los historiales JSONL locales sin tocar credenciales ni tokens de sesión.
- **Equivalente teórico de API con tarifas oficiales:**
  - Calcula el costo equivalente por **llamada**, por **pregunta**, por **sesión** y en ventanas de **24 h · 7 días · 30 días**.
  - Respeta la semántica exacta de tokens por proveedor (entrada inclusiva vs. exclusiva de caché, razonamiento incluido en salida) y aplica **tramos de contexto largo** (`> 272k` en OpenAI y `> 200k` en Gemini / Claude) llamada por llamada.
  - Calcula **ahorro real por prompt caching**, **cache hit rate (%)** y **alertas de desperdicio** (rotura de caché `< 50 %`, contexto largo y bucles de herramientas `> 15` pasos).
  - **Sincronización automática cada 24 h** del catálogo público de precios en segundo plano, con tarifas oficiales fechadas como base prioritaria.
## Vistas de la aplicación

- **Resumen** reúne los saldos disponibles y sus reinicios por cuenta y grupo. Seleccioná una fila para ver las lecturas de las últimas 5 horas y de los últimos 7 días. En las cuentas «Solo semanal», la gráfica semanal ocupa todo el ancho. Las flechas recorren cada gráfica por separado. **Mayor caída** señala el mayor descenso medido y permite abrir el período en **Chats** cuando se conoce su origen. Al pasar por un saldo podés consultar la estimación de prompts restantes.
- **Chats** abre la bitácora de la cuenta. El panel lateral reúne tus proyectos y chats. Desde **Todos los proyectos** podés ver el consumo de la cuenta y cómo se reparte entre proyectos, modelos y niveles de esfuerzo.
- **Benchmarks** abre la **Biblioteca de tareas**. Buscá una tarea por nombre o tema, o elegí **Usar mi proyecto**. En la misma pantalla de preparación podés elegir modelos, esfuerzo y skills e iniciar la prueba. Al pie de la Biblioteca, **Experimentos** reúne los proyectos, las corridas guardadas y la cola reanudable. **Comparar** abre la matriz y el gráfico. En **Mi plan** podés ver el equivalente API de los últimos 30 días y cuántas llamadas tienen precio.
- Abrí **Configuración** desde la barra lateral o con **Ctrl + ,**. El diálogo se cierra con la X, con **Esc** o haciendo clic afuera. En **General** elegí la paleta, el modo oscuro y los avisos. **Agentes** reúne las instalaciones y herramientas. En **Datos** podés buscar versiones, exportar un respaldo y elegir qué historial limpiar.

En **Todos los proyectos**, elegí una ventana de 5 h o una semana según tu plan. El período vigente lleva un punto y la leyenda **En curso**. El subrayado indica el período que estás consultando. Las flechas recorren el historial y podés invertir el orden de las fechas.

El gráfico representa el 100 % de la cuota e incluye el saldo sin usar. La tabla muestra cinco proyectos por página, agrupa el consumo de las demás páginas y separa el uso sin atribuir. Hacé clic en una fila o en su segmento para abrir el proyecto. En **Modelos y esfuerzo**, la cuota por prompt es la mediana de las mediciones completas y la duración media se calcula solo cuando se registró el tiempo. Al abrir una fila podés comparar sus mediciones con los últimos 30 días del mismo modelo y esfuerzo en la cuenta, el proyecto o el chat que elegiste.

Al elegir un **proyecto**, la misma franja muestra cuánto consumió en cada período de la cuenta. El centro del gráfico indica la cuota del proyecto. Cada fila muestra el último prompt del chat en ese período, la hora o fecha, las mediciones completas y el consumo atribuido. Elegí la fila o su segmento para abrir el chat en ese mismo período. **Resto de la cuenta** reúne los otros proyectos, los benchmarks y el uso sin atribuir. Podés consultar el detalle desde el centro del gráfico.

En **Chats**, elegí el agente en la barra principal. A su derecha se abre **Proyectos**, con el buscador y las carpetas de ese agente. Usá la flecha de una carpeta para ver sus chats o hacé clic en un nombre para abrir su actividad. La cabecera indica tu ubicación.

Podés plegar la barra principal para ganar espacio. El directorio permanece abierto mientras estás en Chats. **Ctrl + K** te lleva al buscador de Chats desde cualquier sección. Podés fijar un chat con el pin y usar **Alt + ←**, **Alt + →** y **Alt + ↑** para volver, avanzar y subir un nivel.

Dentro de un **chat**, elegí un período en la franja superior o usá **Todo el historial** para consultar todas las fechas. La lista muestra seis prompts por página, con el modelo, el esfuerzo, la duración y, cuando hay lecturas, el estado de medición y la cuota del período elegido. Usá la lupa para buscar por mensaje, modelo o esfuerzo. Hacé clic en una fila o presioná Enter para consultar las cuotas disponibles, la duración, las llamadas, el contexto máximo, la caché y el equivalente API del prompt. Podés recorrer los demás prompts sin cerrar el detalle.

**Modelos y esfuerzo** agrupa todos los prompts del período o del historial que elegiste, aunque busques un mensaje o cambies de página. La duración media usa los tiempos registrados. La mediana de cuota por prompt solo incluye mediciones completas.

### Cómo interpretar el consumo

En **Chats**, *Sin aislar* muestra cuánto consumo ya figuraba en la primera lectura y qué parte se midió entre varios turnos. Si faltan lecturas o un turno cruza un reinicio, QuotaLab lo señala sin repartir el consumo entre los chats.

En **Benchmarks → Comparar**, los JSON detallados que recibiste se consultan en **Importados**. **Locales** conserva tus pruebas y capturas de chats o prompts. Solo las pruebas ejecutadas por QuotaLab con una cuenta identificable suman consumo de benchmarks en esa cuenta. Los registros anteriores sin origen verificable siguen disponibles para consultar.

En **Resumen**, el error por prompt compara la baja típica que se habría estimado con lo que se midió después. En **Comparar → Análisis detallado → Historial**, abrí una corrida para comparar la previsión guardada al iniciarla con su consumo real cuando haya lecturas completas. [Cómo se calculan las mediciones](MEASUREMENT_METHODOLOGY.md)

### Revisar y repetir una prueba

En **Experimentos** buscá por tarea, modelo o proveedor. Al elegir una corrida vas a ver los aciertos, su duración, los límites disponibles para ese plan y los tests fallidos. Si quedó un registro, podés abrirlo desde ahí. Las corridas nuevas también muestran el saldo anterior y posterior cuando ambas lecturas son comparables. Esos saldos quedan en este equipo y se excluyen de las exportaciones. Las letras coinciden con los competidores del registro. En A/B, las dos condiciones del mismo competidor comparten letra.

**Repetir con cambios** recupera el modelo, las skills, las rondas y los límites de una prueba del catálogo en su pantalla de preparación. Se propone ejecutar en serie para aislar la cuota. Si cambió el catálogo o las skills difieren de las anteriores, aparece un aviso antes de ejecutar.

### Comparar modelos por cuota

En **Benchmarks → Biblioteca**, elegí una tarea para preparar una corrida. **Preparar lote** permite marcar varias tareas y ejecuta todas las seleccionadas, incluso las que quedan fuera de una búsqueda. Podés revisar la selección borrando la búsqueda y activando **Solo marcadas**. Una lista vacía deja la ejecución deshabilitada.

Elegí **Reservas y despachos** para probar asignación de inventario, eventos fuera de orden y recuperación tras una interrupción. Es un reto propio de Python con 32 pruebas ocultas de igual peso. Su etiqueta de dificultad es una hipótesis. El selector muestra cuántos criterios quedaron sin resolver en las últimas corridas comparables y avisa si todas pasaron.

Para comparar bajo y medio con y sin skills, agregá el mismo modelo con esos dos esfuerzos y elegí **A/B**. Una ronda genera cuatro resultados. En **Comparar**, elegí la tarea desde la matriz. Cada celda y su punto representan la misma corrida evaluada más reciente de esa configuración. El eje horizontal permite alternar entre cuota de 5 h, semanal, tiempo y equivalente API cuando hay datos. Los puntos más próximos a la esquina superior izquierda combinan más aciertos con menos consumo o tiempo. Una corrida sin una medición completa sigue visible en la tabla y queda fuera del gráfico para ese eje.

La matriz separa proveedores, planes, grupos de cuota, cuentas y orígenes. **En común** restringe el cálculo a las tareas con una versión identificada y resultados comparables para todas las configuraciones. Usá **Filtros** para acotar las tareas y los modelos. Seleccionar una celda vacía compatible prepara el intento que falta y te deja revisarlo antes de ejecutarlo.

En **Comparar → Análisis detallado → Por cuota** elegí una categoría y dejá **En común** para dar el mismo peso a cada tarea compartida. Las filas inferiores muestran qué cambió al variar un solo ajuste. La tabla ordena por puntaje obtenido por cada 1 % de la cuota elegida. Pasá el cursor sobre los números para revisar la muestra y los límites.

**Tareas con saldo** estima cuántos intentos similares entrarían con la cuota actual. Requiere tres lecturas completas por tarea, configuración y límite activo. El cálculo se invalida al vencer la lectura o reiniciarse una ventana. En **Mi plan** podés ingresar otro precio mensual y calcular cuántas tareas resueltas te exigiría para mantener el costo por resultado.

### Comparar con otras instalaciones

1. Ejecutá una tarea en **Benchmarks → Biblioteca**. Para que los resultados se puedan comparar, usen la misma versión de QuotaLab, tarea, método, plan, grupo de cuota, versión de la herramienta, límite de tiempo y selección de skills. Pueden variar modelo y esfuerzo.
2. Entrá en **Comparar → Comunidad → Preparar mi aporte**. Revisá las corridas compatibles de tus perfiles activos y elegí **Guardar archivo**. Por defecto se prepara una tarea con todas sus corridas aptas, incluso las fallidas con puntaje. Podés elegir otra o incluir todas si caben en el archivo. Vos decidís a quién enviárselo.
3. En la otra instalación, usá **Comparar → Comunidad → Importar aporte**. Revisá cuántas corridas se agregarían y confirmá. En **Aportes recibidos** podés quitar las de una instalación. Reimportar el mismo archivo no suma repeticiones.
4. Elegí una tarea y, si hay varios grupos, las condiciones que querés comparar. **Incluir mis pruebas** incorpora tus resultados a la media. La línea **Yo** muestra tu puntaje para esa configuración. Desmarcá la opción para ver solo aportes recibidos.

El intercambio es local y voluntario. Los archivos no están firmados. El identificador seudónimo distingue instalaciones, no acredita personas. Los resultados previos sin protocolo, el Laboratorio y los JSON detallados de **Importar y exportar** quedan fuera de Comunidad. Revisá [qué se comparte](SECURITY.md) y [cómo se calcula la clasificación](MEASUREMENT_METHODOLOGY.md#comparación-entre-instalaciones).

## Laboratorio de proyectos

En **Benchmarks → Usar mi proyecto**, elegí la carpeta y escribí una consigna común. Cada fila tiene su modelo, esfuerzo y skills y trabaja en una copia independiente. Podés preparar hasta ocho propuestas, incluso con el mismo modelo. Por defecto se toma el último commit de Git. Elegí **Archivos actuales** para incluir trabajo sin confirmar o usar una carpeta sin Git. Podés guardar la configuración como plantilla. En **Reutilizar criterios** podés guardar solo los nombres y pesos de la evaluación o recuperar los de una plantilla sin cambiar el proyecto ni los modelos.

1. Elegí **Modificar copia** o **Solo informe**. Para comparar cambios se usa una base común, con una copia aislada por propuesta. En **Aislamiento de los modelos** se comprueba la imagen Linux de Docker. Para editar archivos necesita Python 3 y tar. La aplicación del proyecto se puede levantar después en tu propio entorno.
2. Al terminar, compará la respuesta, las mediciones y los archivos de cada propuesta. **Guardar y abrir copias** abre la carpeta común. **Abrir carpeta** lleva directo a la propuesta elegida y prepara las copias si todavía no existen. Quedan en subcarpetas A, B y las demás letras disponibles dentro de `Copias de pruebas`, en la carpeta de datos de QuotaLab. Para un proyecto completo, levantá cada copia con el procedimiento habitual del proyecto. Si una propuesta entrega un solo HTML, **Ver página** lo abre en Edge con un perfil temporal. Registrá qué probaste en **Mi evaluación**. El modo a ciegas muestra el uso por letra y revela los modelos al guardar el voto.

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
node --test poc/activity-windows.test.mjs poc/analysis-scopes.test.mjs poc/model-history.test.mjs poc/measurements.test.mjs poc/poc.test.mjs poc/antigravity.test.mjs poc/claude.test.mjs poc/pricing.test.mjs poc/architecture.test.mjs
python -B -m unittest -v poc/test_benchmarks.py poc/test_lab_snapshot.py poc/test_laboratory.py poc/test_lab_preview.py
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
