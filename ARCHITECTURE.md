# Arquitectura

QuotaLab utiliza una **arquitectura modular en capas con fronteras estrictas y unidireccionales**, tanto en los colectores y motores de cálculo (`poc/` + `config/`) como en la aplicación de escritorio nativa (`desktop/`).

El objetivo de esta estructura es aislar responsabilidades para que **un fallo visual nunca corrompa la lógica**, **un error de recolección de un proveedor nunca afecte al otro ni a los cálculos**, y **los cambios de entornos, rutas, versiones o tareas se resuelvan editando configuración externa en lugar de recompilar código**.

```mermaid
flowchart TB
    CFG["config/ (app-config.json · pricing.json · benchmarks.json) + QUOTALAB_* env + overrides de usuario"]

    subgraph POC["Colectores, Cálculo y Harness (Node.js 24 + Python 3.12 · poc/)"]
        PS["shared/ (config, async, monitor-stream, collector-runtime, quota-recordings, projects)"]
        PC["providers/codex/ (app-server, rollouts)"]
        PA["providers/antigravity/ (cli, db, proto)"]
        PCL["providers/claude/ (cli, sessions)"]
        PAN["analytics/ (pricing, pricing-sync, interaction-quota, quota-explorer, cost-analytics, report, benchmark-value)"]
        PBM["benchmarks/ (config, env_setup, drivers_*, process_io, evaluators, runner, isolation, antigravity_adapter, tasks_*)"]
    end

    subgraph DESKTOP["Aplicación de Escritorio WPF (.NET 10 · desktop/)"]
        CORE["Core/ (Config, Formatting, Json, Models) — núcleo puro sin WPF"]
        MCOL["Modules/Collection/ (Collector, Locators, Setup, RuntimeManager, PortableRuntimeInstaller, MonitorInbox, ProviderState)"]
        MAN["Modules/Analytics/ (InteractionAnalyticsService, QuotaHierarchyService, QuotaPaceService, QuotaAlertTracker)"]
        MPR["Modules/Pricing/ (PlanValueEngine, BenchmarkApiCostCache)"]
        MBD["Modules/Benchmarks/Domain/ (Models, Catalog, LeaderboardEngine, VersusEngine)"]
        MBS["Modules/Benchmarks/Storage/ (BenchmarkStore, Attempts)"]
        MBE["Modules/Benchmarks/Execution/ (BenchmarkExecutionService)"]
        PRES["Presentation/ (Shared, Themes, Charts, Views)"]
    end

    CFG --> PS & PBM & CORE
    PS --> PC & PA & PCL & PAN
    PC & PA & PCL -.->|NDJSON stdout| MCOL
    PAN -.->|NDJSON / CLI| MPR & MCOL
    PBM -.->|Subproceso| MBE

    CORE --> MCOL & MAN & MBD
    MBD --> MPR & MBS
    MCOL & MAN & MBD & MBS --> MBE
    CORE & MCOL & MAN & MPR & MBD & MBS & MBE --> PRES
```

## Reglas de dependencia verificadas automáticamente

Las verificaciones de dependencias revisan referencias calificadas en C# e importaciones con rutas literales en Node. Se ejecutan con `node --test` mediante [`poc/architecture.test.mjs`](poc/architecture.test.mjs):

- **`desktop/Core/`**: núcleo puro .NET (configuración, formateo, JSON, modelos base). **0** dependencias de WPF (`System.Windows`), `Modules` ni `Presentation`.
- **`desktop/Modules/`**: lógica de negocio, almacenamiento e infraestructura. **0** dependencias de WPF ni `Presentation`.
  - `Modules/Collection/` depende solo de `Core` (aislado de cálculo, pricing y benchmarks).
  - `Modules/Analytics/` es cálculo puro dependiente solo de `Core` (sin I/O ni procesos).
  - `Modules/Updates/` depende de `Core` y de bibliotecas externas.
  - `Modules/Pricing/` depende solo de `Core` y `Modules/Benchmarks/Domain` (aislado de Collection y Analytics).
  - `Modules/Benchmarks/Domain/` depende solo de `Core` (sin Storage, Execution ni Collection).
  - `Modules/Benchmarks/Storage/` depende solo de `Core` y `Domain` (aislado de Collection y Execution).
  - `Modules/Benchmarks/Execution/` coordina prerrequisitos, subprocesos y verificación de cuota.
- **`desktop/Presentation/`**: única capa con WPF (`Shared/`, `Themes/`, `Charts/`, `Views/`). Tanto los gráficos como los componentes compartidos son independientes de las vistas. Los componentes compartidos no leen archivos de benchmarks ni ejecutan corridas. `MainWindow.xaml` es una carcasa delgada (<= 160 líneas) y los `UserControl`s modulares (`*View.xaml.cs`) son vistas puras sin referencia a `MainWindow`, `Core` ni `Modules`.
- **`poc/analytics/`**: calcula tarifas, sincroniza precios y prepara las mediciones. Los proveedores y el arranque del colector se mantienen fuera de estas dependencias.
- **`poc/providers/codex/`, `poc/providers/antigravity/` y `poc/providers/claude/`**: estrictamente aislados entre sí y respecto a `poc/analytics/`.

## Configuración externalizada (`config/`)

La resolución de parámetros sigue una jerarquía determinista en los tres runtimes (`desktop/Core/Config/AppConfig.cs`, `poc/shared/config.mjs` y `poc/benchmarks/config.py`):

1. Variables de entorno (`QUOTALAB_DATA_DIR`, `QUOTALAB_CONFIG_DIR`, `QUOTALAB_INTERVAL_SECONDS`, `QUOTALAB_NODE_BIN`, `QUOTALAB_PYTHON_BIN`, `QUOTALAB_CODEX_BIN`, `QUOTALAB_AGY_BIN`, `QUOTALAB_DOCKER_BIN`, `QUOTALAB_UVX_BIN`, `QUOTALAB_DOCKER_CONTEXT`, `QUOTALAB_HARBOR_PACKAGE`, `QUOTALAB_PRICING_URL`, etc.).
2. Overrides opcionales del usuario en `%LOCALAPPDATA%\QuotaLab\config\app-config.json`, `pricing.json` y `benchmarks.json`.
3. Configuración base incluida en `config/app-config.json` (colector, benchmarks, actualizaciones, runtimes portables y metadatos de herramientas), `config/pricing.json` (tarifas API fechadas) y `config/benchmarks.json`.
4. Valores seguros por defecto en caso de ausencia de archivo.

## Mapa de módulos

### Colectores, cálculo y harness (`poc/`)

| Módulo | Contenido y responsabilidad |
|---|---|
| `shared/` | `config.mjs` (carga unificada de `config/app-config.json`), `async.mjs` (`mapConcurrent`), `monitor-stream.mjs` (streaming NDJSON por tramos acotados), `collector-runtime.mjs` (cadencia, `stdin`, sincronización de precios), `quota-recordings.mjs` (lectura de grabaciones y seudonimización HMAC), `projects.mjs` (resolución de carpetas de proyectos). |
| `providers/codex/` | `app-server.mjs` (cliente JSON-RPC oficial de `codex app-server`) y `rollouts.mjs` (lector incremental `.jsonl`/`.jsonl.zst` con caché por firma de archivo). |
| `providers/antigravity/` | `cli.mjs` (wrapper oficial de `agy /usage` y `agy models`), `db.mjs` (lector SQLite de solo lectura con caché por archivo + WAL) y `proto.mjs` (decodificador Protobuf sin dependencias). |
| `providers/claude/` | `cli.mjs` (estado oficial vía `claude auth status`, catálogo de modelos y lectura pasiva del puente `statusLine`) y `sessions.mjs` (lector incremental read-only de `~/.claude/projects/**/*.jsonl`). |
| `analytics/` | `pricing.mjs` (tarifario oficial fechado + tramos de contexto largo), `pricing-sync.mjs` (sincronización HTTPS cada 24 h con escritura atómica), `interaction-quota.mjs` (atribución de ventanas por búsqueda binaria), `quota-explorer.mjs` (jerarquía semana/5 h, rankings y perfil típico por prompt), `cost-analytics.mjs` (rollup en una pasada de `24h/7d/30d`, buckets de contexto, esfuerzo y `Modelo × Esfuerzo`), `report.mjs` (fachada pública, reconciliación y detalle de interacciones) y `benchmark-value.mjs` (equivalencia API y proyecciones por ventana). |
| `benchmarks/` | Paquete Python: `config.py` (cargador unificado de `config/app-config.json` y overrides `QUOTALAB_*`), `env_setup.py` (aislamiento de entorno/cachés, caché de versiones CLI y detección cacheada de skills de Codex), `drivers_codex.py` / `drivers_antigravity.py` / `drivers_claude.py` (drivers CLI por proveedor), `process_io.py` (staging de workspace/skills, auditoría de integridad, sanitización, exportación de artefactos y streaming con timeout real), `evaluators.py` (parsers TAP/unittest/pytest y ejecución aislada de tests ocultos/personalizados), `runner.py` (orquestador nativo), `isolation.py` (aislamiento Harbor/Codex y nonces anti-caché), `antigravity_adapter.py` (adaptador Harbor one-shot), `task_spec.py`, `tasks_standard.py` (registro), `tasks_frontier/` y `tasks_extreme/` (suites curadas con tests ocultos). |
| Raíz `poc/` | Puntos de entrada CLI delgados (`codex-poc.mjs`, `antigravity-poc.mjs`, `benchmark-value.mjs`, `native_benchmark_runner.py`, `benchmark_isolation.py`, `benchmark_antigravity.py`) y suites de pruebas (`*.test.mjs`, `test_benchmarks.py`). |

### Escritorio WPF (`desktop/`)

| Capa / Módulo | Contenido y responsabilidad |
|---|---|
| `Core/` | `Config/` (`AppConfig.cs`, `AppSettings.cs`, `PortableRuntime.cs`, `WindowsStartup.cs`), `Formatting/` (`Formatters.cs`), `Json/` (`JsonFields.cs`), `Models/` (`ProviderModels.cs`, `PaginatorState.cs`). |
| `Modules/Collection/` | `Collector.cs` (ciclo de procesos Node multi-proveedor), `CodexLocator.cs`, `AntigravityLocator.cs`, `ClaudeLocator.cs` (localización robusta de binarios CLI y directorios de datos), `AntigravitySetup.cs`, `ClaudeSetup.cs`, `RuntimeManager.cs` (diagnóstico y caché de versiones), `PortableRuntimeInstaller.cs` (instalación verificada con SHA-256 de Python/Node/uv), `MonitorInbox.cs` y `ProviderState.cs`. |
| `Modules/Analytics/` | `InteractionAnalyticsService.cs` (resúmenes de chat, bloques filtrados, promedios por ventana), `QuotaHierarchyService.cs`, `QuotaPaceService.cs` (consumo semanal observado frente al tiempo transcurrido) y `QuotaAlertTracker.cs` (transiciones de cuota baja / reinicio). |
| `Modules/Pricing/` | `PlanValueEngine.cs` (calibración empírica del plan, puente Node de equivalencia API y traductor de costos) y `BenchmarkApiCostCache.cs` (caché persistente `benchmark-api-costs.json` con invalidación automática por cambios en tarifas). |
| `Modules/Benchmarks/` | Submódulos `Domain/` (`BenchmarkModels.cs`, `BenchmarkCatalog.cs`, `BenchmarkLeaderboardEngine.cs`, `VersusModels.cs`), `Storage/` (`BenchmarkStore.cs`, `BenchmarkStore.Attempts.cs`) y `Execution/` (`BenchmarkExecutionService.cs`). |
| `Presentation/` | `Shared/` (`ThemeManager.cs`, `UiPrimitives.cs`, `KpiStatCard`, `Paginator.cs`, `TrayIconService.cs`, `Motion.cs`), `Themes/` (4 temas × Claro/Oscuro, `Icons.xaml` y `Styles.xaml`), `Charts/` (`ChartPrimitives.cs`, `ActivityBreakdownCharts.cs`, `QuotaBlocksCharts.cs`, `BalancePlot.cs`, `BenchmarkScatterChart.cs`) y `Views/` (`MainWindow.xaml` delgado + `MainWindow.Shell.cs` y 9 `UserControl`s modulares con sus parciales divididos por responsabilidad en `Overview/`, `Activity/`, `Benchmarks/`, `Settings/` y `Collector/`). |
| Raíz `desktop/` | `App.xaml` / `App.xaml.cs` (arranque, `--smoke-test` de verificación WPF en CI/build y escudo global contra excepciones completas en `crash.log`), `app.manifest` (`PerMonitorV2` DPI y soporte de rutas largas) y `Assets/App.ico`. |

Las paletas claro y oscuro definen las mismas claves semánticas en `Presentation/Themes/Light.xaml` y `Dark.xaml`. Los estilos compartidos, las vistas y las gráficas consumen esas claves. `ThemeManager` intercambia la paleta activa y la vista vuelve a dibujar las gráficas visibles. La prueba de arquitectura verifica las claves y el contraste de los pares de color principales.

### Carga de pantallas y actualización

`BenchmarkHost` conserva una sola vista de Benchmarks desde el primer ingreso o la captura de un chat. Antes de abrirla, la recuperación de corridas funciona en segundo plano y deja pendientes los avisos de error. Al crear la vista se conectan sus acciones y se aplican los agentes detectados. Los cambios de tema y los diagnósticos acceden a la vista ya creada sin forzar su construcción.

`MonitorInbox` recibe mensajes en orden y espera la aplicación de cada revisión antes de entregar la siguiente. El documento de cada mensaje se libera al terminar de leerlo. Los eventos conservan solo su contenido y el informe se arma cuando llega el último tramo. En Resumen, `CollectorChartRefresh` agrupa las solicitudes de dibujo pendientes hasta el siguiente ciclo de WPF. Al minimizar, el dibujo espera hasta que la ventana vuelva a estar visible. El historial y las alertas procesan cada muestra.

### Comparación entre instalaciones

`BenchmarkProtocol` registra la variante ejecutada, el presupuesto efectivo y las huellas de las condiciones de evaluación y del contenido preparado. Los identificadores de política en el adaptador de Python y en `BenchmarkExecutionService.CreateProtocol` se deben actualizar cuando cambie la evaluación o el aislamiento sin cambiar sus insumos. Los archivos históricos conservan su formato y pueden carecer de protocolo.

`CommunityProjection` produce una lista explícita de campos públicos desde corridas locales. `CommunityRanking` valida combinaciones e identidades públicas y agrega por configuración e instalación. Solo se permiten tareas del catálogo distribuido al intercambiar. El almacenamiento conserva las tareas retiradas. `CommunityStore` separa el registro privado del archivo de intercambio, verifica duplicados bajo bloqueo y reemplaza los datos con un archivo temporal. `CommunityController` coordina la carga en segundo plano, `CommunityReport` prepara los grupos de la tabla y `CommunityReview` mantiene el contenido que se va a confirmar. La pestaña no consulta servicios externos.

### Comparación de resultados

En Benchmarks, `BenchmarkDecisions` selecciona el conjunto local antes de filtrar las repeticiones, agrupa por entorno y calcula los cambios de esfuerzo, skills y cuota. `BenchmarkDecisionsController` coordina los selectores de WPF y actualiza el saldo con lecturas del colector o del cierre de una corrida. Un temporizador solo invalida la estimación al vencer. `PlanComparison` calcula el umbral de tareas a igual costo por resultado sin consultar precios externos.

`BenchmarkCandidate.Measurement` evalúa por separado cada límite con las fechas del intento. El ranking, Versus, las recomendaciones, la valoración del plan, el CSV y los archivos de cada lote usan esa evaluación. El registro original conserva las lecturas y la evidencia de ambos tramos de un reinicio.

### Historial y redibujado

El gráfico, el inspector y la matriz de benchmarks comparten una lectura de `BenchmarkStore` por revisión. La lectura se realiza fuera del hilo de WPF. `WindowBenchmarkLookup` conserva hasta 512 consultas por proveedor, grupo, intervalo, reinicio y tipo de cuota. La caché se reemplaza al cambiar la revisión y se evita mientras haya intentos en curso. `BenchmarkWindowMatcher` decide qué tramos se pueden atribuir. El gráfico y el detalle consumen esa misma decisión.

## Almacenamiento local (fuera del repositorio)

Todos los datos generados por el usuario se guardan bajo `%LOCALAPPDATA%\QuotaLab\` (o el directorio indicado en `QUOTALAB_DATA_DIR`):

- `poc/codex-*.jsonl` y `poc/antigravity-*.jsonl`: series históricas de cuota (sin prompts ni rutas locales).
- `pricing-cache.json`: copia local del catálogo público de precios sincronizado cada 24 h.
- `benchmark-api-costs.json`: caché persistente de costos API equivalentes por corrida de benchmark (se invalida automáticamente si cambia `config/pricing.json` o `pricing-cache.json`).
- `settings.json`: preferencia de tema Claro/Oscuro y abonos mensuales configurados por plan.
- `config/` (opcional): overrides locales de `app-config.json` y `benchmarks.json`.
- `crash.log`: registro rotado (máx. 128 KB) de excepciones recuperadas.
- `benchmarks.json`, `benchmark-attempts/`, `benchmark-jobs/` y `benchmark-artifacts/`: historial de corridas, recuperación ante cierres y artefactos locales.
- `laboratory/` contiene plantillas, rúbricas y experimentos independientes. El editor y el comparador se conectan mediante sus controladores a `LabService`. Este coordina las lecturas de cuota y mantiene un registro por experimento. `LabWorker` invoca `poc/laboratory.py` por mensajes JSON. El módulo `lab_run` congela la imagen y la copia base, administra entregas y ejecuta verificaciones. `lab_inspection` lee manifiestos de la copia saneada y prepara un contexto limitado. `lab_agent` controla los pasos de texto y la configuración de los proveedores. `lab_session` permite una sesión efímera de Codex y contrasta la traza con las operaciones atendidas a través de `lab_session_tool`. `lab_box` es la única vía de ejecución de comandos de proyecto. `lab_snapshot` controla importación, diferencias y exportación, `lab_packages` prepara npm y `lab_measurements` compara los informes de la base y de las propuestas. `lab_preview` gestiona el proxy HTTP local para Edge y las capturas sin puertos publicados dentro del contenedor. Para ejecutar las pruebas de integración se necesita Docker con `node:22-bookworm` instalada y la variable `QUOTALAB_TEST_DOCKER=1`. Para probar el renderizado real se puede fijar `QUOTALAB_TEST_CAPTURE_IMAGE` al nombre de una imagen local compatible que incluya Firefox o Chromium.
- `quota-scope.key`: secreto HMAC local por usuario para seudonimizar el identificador de cuenta.
- Codex conserva la asociación de cada chat al mover o renombrar carpetas. Para los chats de la cuenta activa sin proyecto explícito en `thread/list`, el colector consulta en modo de solo lectura las asignaciones locales de `.codex-global-state.sqlite`. Cruza sus identificadores con `project/list` y, si falta la equivalencia, usa la raíz actual del proyecto cuando identifica un único destino. Respeta las desvinculaciones explícitas. Si la base no está disponible, conserva la detección por carpeta.
- `project-folders.json` (opcional) permite definir alias y grupos locales para chats sin una asignación nativa.
