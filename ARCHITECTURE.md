# Arquitectura

AI Usage Intelligence separa estrictamente la **recolección y análisis de datos** (sondas desacopladas en Node.js 24) de la **interfaz gráfica nativa** (WPF sobre .NET 10), comunicadas mediante un stream NDJSON por `stdin`/`stdout`.

El monitor publica la captura de cuota antes del índice de chats y de la analítica. Cada captura lleva una revisión. Los informes grandes se transmiten por tramos de tamaño acotado y el escritorio los ensambla fuera del hilo de la interfaz. La tabla recibe resúmenes. Las llamadas y herramientas se solicitan por turno con la revisión del índice y un identificador de solicitud. Una pausa suspende las consultas automáticas y deja disponible la consulta del detalle ya indexado.

```mermaid
flowchart LR
    subgraph Providers["Fuentes locales y CLI oficiales"]
        C1["Codex App Server (stdio RPC)"]
        C2["Codex Rollouts (.jsonl / .zst)"]
        A1["Antigravity CLI (agy /usage)"]
        A2["Antigravity SQLite (conversations/*.db)"]
        P1["Catálogo público HTTPS (cada 24 h)"]
    end

    subgraph Collectors["Colectores desacoplados (Node.js 24 · poc/)"]
        CP["codex-poc.mjs"]
        AP["antigravity-poc.mjs"]
        PR["pricing.mjs + pricing-sync.mjs"]
        RP["report.mjs + interaction-quota.mjs"]
    end

    subgraph Desktop["App de escritorio WPF (.NET 10 · desktop/)"]
        COL["Collector.cs (multi-proceso + DecodeAsync)"]
        MW["MainWindow.xaml.cs (estado y vistas)"]
        CR["ChartRenderer.cs (Canvas SVG/vector)"]
        TM["ThemeManager.cs + Formatters.cs"]
    end

    C1 & C2 --> CP
    A1 & A2 --> AP
    P1 --> PR
    CP & AP --> PR --> RP
    RP -->|NDJSON stdout| COL
    COL --> MW
    MW --> CR & TM
```

## Módulos de recolección (`poc/`)

| Módulo | Responsabilidad |
|---|---|
| `app-server.mjs` | Cliente stdio JSON-RPC oficial de `codex app-server` (`account/read`, `account/rateLimits/read`, `project/list`, `thread/list`). |
| `rollouts.mjs` | Lector incremental de rollouts `.jsonl` y `.jsonl.zst` con caché por `mtime + size + ino` para encabezados y archivos recientes. |
| `antigravity-cli.mjs` | Invocación segura (`execFile`, sin shell) de `agy -p "/usage" --output-format json` para obtener las 4 ventanas de cuota en precisión decimal. |
| `antigravity-proto.mjs` | Decodificador Protobuf sin dependencias para `trajectory_metadata_blob`, `steps.metadata` y vista previa de mensajes. |
| `antigravity-db.mjs` | Lector SQLite de solo lectura (`node:sqlite`) con caché por archivo (`mtime + size + WAL`) y short-circuit de snapshot completo (`< 1 ms` sin cambios). |
| `pricing.mjs` / `pricing-sync.mjs` | Tarifario oficial fechado por proveedor/SKU/contexto y sincronizador HTTPS cada 24 h con validación estricta y límite de 15 MB. |
| `interaction-quota.mjs` | Identidad de ventanas, cobertura y atribución. Ubica por búsqueda binaria el primer solapamiento posible antes de recorrer candidatos. |
| `report.mjs` | Generación de resúmenes `24h / 7d / 30d`, desglose `Modelo × Esfuerzo`, promedios por sesión/turno y comparativa intrasesión. |
| `monitor-stream.mjs` | Eventos separados de cuota, índice, analítica y detalle por turno. Consulta automática, pausa y actualización puntual. |

## Módulos de escritorio (`desktop/`)

- **`Collector.cs` / `MonitorInbox.cs`**: administran procesos por proveedor, recuperan grabaciones de la cuenta actual y validan el orden y tamaño de los tramos NDJSON.
- **`Models.cs`**: estado aislado por proveedor (`ProviderState`) y records inmutables de tablas/filtros.
- **`MainWindow.xaml(.cs)`**: coordinación de navegación (`Resumen`, `Preguntas`, `Análisis`, `Historial`, `Fuentes`), *debounce* de 50 ms al redimensionar y actualización perezosa del historial.
- **`ChartRenderer.cs`**: renderizado vectorial puro (barras temporales, donut de composición, barras comparativas multimétricas, filas expandibles `Modelo × Esfuerzo` y área escalonada de cuota) con brochas congeladas (`Freeze()`).
- **`ThemeManager.cs` / `Formatters.cs`**: tokens Claro/Oscuro y formateo regional.

## Almacenamiento local (fuera del repositorio)

Todos los datos generados por el usuario se guardan exclusivamente bajo `%LOCALAPPDATA%\AIUsageIntelligence\`:

- `poc/codex-*.jsonl` y `poc/antigravity-*.jsonl`: series históricas de cuota (sin prompts, sin vistas previas, sin bloque `analytics` ni rutas locales).
- `pricing-cache.json`: copia local del catálogo público de precios sincronizado cada 24 h.
- `quota-scope.key`: secreto HMAC local por usuario para seudonimizar el identificador de cuenta.
- `project-folders.json` (opcional): alias locales de carpetas movidas para Codex.
