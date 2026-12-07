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

Las fronteras entre capas y módulos se verifican automáticamente en cada corrida de `node --test` mediante [`poc/architecture.test.mjs`](poc/architecture.test.mjs):

- **`desktop/Core/`**: núcleo puro .NET (configuración, formateo, JSON, modelos base). **0** dependencias de WPF (`System.Windows`), `Modules` ni `Presentation`.
- **`desktop/Modules/`**: lógica de negocio, almacenamiento e infraestructura. **0** dependencias de WPF ni `Presentation`.
  - `Modules/Collection/` depende solo de `Core` (aislado de cálculo, pricing y benchmarks).
  - `Modules/Analytics/` es cálculo puro dependiente solo de `Core` (sin I/O ni procesos).
  - `Modules/Pricing/` depende solo de `Core` y `Modules/Benchmarks/Domain` (aislado de Collection y Analytics).
  - `Modules/Benchmarks/Domain/` depende solo de `Core` (sin Storage, Execution ni Collection).
  - `Modules/Benchmarks/Storage/` depende solo de `Core` y `Domain` (aislado de Collection y Execution).
  - `Modules/Benchmarks/Execution/` coordina prerrequisitos, subprocesos y verificación de cuota.
- **`desktop/Presentation/`**: única capa con WPF (`Shared/`, `Themes/`, `Charts/`, `Views/`). Dentro de ella, `Charts/` nunca depende de `Views/`, `MainWindow.xaml` es una carcasa delgada (<= 160 líneas) y los `UserControl`s modulares (`*View.xaml.cs`) son vistas puras sin referencia a `MainWindow`, `Core` ni `Modules`.
- **`poc/analytics/`**: cálculo puro de tarifas, atribución de cuota y resúmenes. **0** dependencias de `poc/providers/`.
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
| `Modules/Analytics/` | `InteractionAnalyticsService.cs` (resúmenes de chat, bloques filtrados, promedios por ventana), `QuotaHierarchyService.cs`, `QuotaPaceService.cs` (ritmo semanal y proyección de agotamiento) y `QuotaAlertTracker.cs` (transiciones de cuota baja / reinicio). |
| `Modules/Pricing/` | `PlanValueEngine.cs` (calibración empírica del plan, puente Node de equivalencia API y traductor de costos) y `BenchmarkApiCostCache.cs` (caché persistente `benchmark-api-costs.json` con invalidación automática por cambios en tarifas). |
| `Modules/Benchmarks/` | Submódulos `Domain/` (`BenchmarkModels.cs`, `BenchmarkCatalog.cs`, `BenchmarkLeaderboardEngine.cs`, `VersusModels.cs`), `Storage/` (`BenchmarkStore.cs`, `BenchmarkStore.Attempts.cs`) y `Execution/` (`BenchmarkExecutionService.cs`). |
| `Presentation/` | `Shared/` (`ThemeManager.cs`, `UiPrimitives.cs`, `QuotaMeterCard`, `KpiStatCard`, `Paginator.cs`, `TrayIconService.cs`, `Motion.cs`), `Themes/` (4 temas × Claro/Oscuro, `Icons.xaml` y `Styles.xaml`), `Charts/` (`ChartPrimitives.cs`, `ActivityBreakdownCharts.cs`, `QuotaBlocksCharts.cs`, `QuotaSeriesCharts.cs`, `BenchmarkScatterChart.cs`) y `Views/` (`MainWindow.xaml` delgado + `MainWindow.Shell.cs` y 9 `UserControl`s modulares con sus parciales divididos por responsabilidad en `Overview/`, `Activity/`, `Benchmarks/`, `Settings/` y `Collector/`). |
| Raíz `desktop/` | `App.xaml` / `App.xaml.cs` (arranque, `--smoke-test` de verificación WPF en CI/build y escudo global contra excepciones completas en `crash.log`), `app.manifest` (`PerMonitorV2` DPI y soporte de rutas largas) y `Assets/App.ico`. |

Las paletas claro y oscuro definen las mismas claves semánticas en `Presentation/Themes/Light.xaml` y `Dark.xaml`. Los estilos compartidos, las vistas y las gráficas consumen esas claves. `ThemeManager` intercambia la paleta activa y la vista vuelve a dibujar las gráficas visibles. La prueba de arquitectura verifica las claves y el contraste de los pares de color principales.

## Almacenamiento local (fuera del repositorio)

Todos los datos generados por el usuario se guardan bajo `%LOCALAPPDATA%\QuotaLab\` (o el directorio indicado en `QUOTALAB_DATA_DIR`):

- `poc/codex-*.jsonl` y `poc/antigravity-*.jsonl`: series históricas de cuota (sin prompts ni rutas locales).
- `pricing-cache.json`: copia local del catálogo público de precios sincronizado cada 24 h.
- `benchmark-api-costs.json`: caché persistente de costos API equivalentes por corrida de benchmark (se invalida automáticamente si cambia `config/pricing.json` o `pricing-cache.json`).
- `settings.json`: preferencia de tema Claro/Oscuro y abonos mensuales configurados por plan.
- `config/` (opcional): overrides locales de `app-config.json` y `benchmarks.json`.
- `crash.log`: registro rotado (máx. 128 KB) de excepciones recuperadas.
- `benchmarks.json`, `benchmark-attempts/`, `benchmark-jobs/` y `benchmark-artifacts/`: historial de corridas, recuperación ante cierres y artefactos locales.
- `quota-scope.key`: secreto HMAC local por usuario para seudonimizar el identificador de cuenta.
- `project-folders.json` (opcional): alias locales de carpetas movidas para Codex.
