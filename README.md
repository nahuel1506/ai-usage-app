# AI Usage Intelligence

Aplicación de escritorio **local-first** para Windows que monitorea en vivo el consumo real de cuota, tokens y costo equivalente de API para **OpenAI Codex** y **Google Antigravity**.

> **Privacidad por diseño:** todo corre localmente en tu equipo. Las vistas previas de tus preguntas solo viven en memoria y **nunca se escriben en disco**; no se leen ni exportan credenciales, cookies ni texto de conversaciones.

## Características principales

- **Monitoreo multiproveedor en paralelo (`Codex` y `Antigravity`):**
  - **Codex:** consulta cuota oficial en vivo (`5 horas` y `Semanal`) vía `codex app-server` (`account/rateLimits/read`) y analiza rollouts locales (`.jsonl` / `.jsonl.zst`) con caché incremental.
  - **Antigravity:** consulta las **4 ventanas oficiales en vivo** (`Gemini 5 h`, `Gemini Semanal`, `Claude / GPT 5 h`, `Claude / GPT Semanal`) vía `agy -p "/usage" --output-format json` (0 tokens consumidos) y lee en modo solo lectura las bases locales de `~/.gemini/antigravity/conversations/*.db` (`node:sqlite`).
- **Equivalente teórico de API con tarifas oficiales:**
  - Calcula el costo equivalente por **llamada**, por **pregunta**, por **sesión** y en ventanas de **24 h · 7 días · 30 días**.
  - Respeta la semántica exacta de tokens por proveedor (entrada inclusiva vs. exclusiva de caché, razonamiento incluido en salida) y aplica **tramos de contexto largo** (`> 272k` en OpenAI GPT-6.x / 5.4 y `> 200k` en Gemini Pro) llamada por llamada.
  - Calcula **ahorro real por prompt caching** y **cache hit rate (%)**.
  - **Sincronización automática cada 24 h** del catálogo público de precios en segundo plano, con tarifas oficiales fechadas como base prioritaria.
- **Dashboard orientado a decisiones (sin métricas de relleno):**
  - **Terminología unificada (`Chat → Prompt → Pasos del modelo`):** distingue claramente un chat, tus prompts (y ejecuciones automáticas) y cada paso del modelo (`1.º paso`, `Iteración`, `Subagente`), con glosario integrado.
  - **Resumen:** cuota disponible en vivo, reinicios, autonomía estimada, gráfico de evolución y registro desplegable de lecturas de cuota.
  - **Prompts:** selectores de proyecto y chat compartidos por tres pestañas (`Preguntas`, `Cuota del chat` y `Modelos`).
  - **Análisis:** filtro de `24 h / 7 días / 30 días`, promedios de cuota, rankings de consumo medido, comparativa por modelo/esfuerzo, impacto del tamaño del chat y calibración empírica de `1 %` de cuota para tu plan.
  - **Benchmarks & Versus:** hub unificado con tres sub-pestañas: **Ejecutar** (tareas aisladas Harbor/Docker con nonce anti-caché, packs multi-skill y pruebas A/B intercaladas), **Versus** (comparativa escalable para 2..N modelos priorizando benchmarks y consumo real) y **Resultados** (KPIs, delta A/B de skills, medianas cross-provider y exportación CSV).
  - **Fuentes:** estado de cobertura de cuota oficial y archivos locales, sincronización de tarifas API, acceso a grabaciones y glosario.
  - **Tema claro y oscuro:** detecta automáticamente la preferencia de Windows y permite alternar con un clic.

## Requisitos

- **Windows 10 / 11 (x64)**
- **[.NET 10 SDK / Desktop Runtime](https://dotnet.microsoft.com/)**
- **[Node.js 24+](https://nodejs.org/)** (requerido por `node:sqlite` y descompresión Zstandard nativa)
- Al menos uno de los proveedores autenticados en tu equipo:
  - **OpenAI Codex** (sesión iniciada con ChatGPT)
  - **Google Antigravity** + CLI oficial **`agy`** (`irm https://antigravity.google/cli/install.ps1 | iex`)

## Compilar y ejecutar

Desde PowerShell en la raíz del repositorio:

```powershell
.\build.ps1
```

El script ejecuta las pruebas unitarias, compila la app WPF en Release (`win-x64`) y genera `Abrir AI Usage Intelligence.exe` en la raíz (ignorado por Git).

Para correr solo las pruebas unitarias:

```powershell
node --test poc/poc.test.mjs poc/antigravity.test.mjs poc/pricing.test.mjs
python -B -m unittest -v poc/test_benchmarks.py
```

## Estructura del proyecto

```text
├── build.ps1                    # Tests + compilación + generación del ejecutable
├── desktop/                     # App de escritorio WPF (.NET 10)
│   ├── App.xaml                 # Tokens de tema y scrollbars modernas
│   ├── MainWindow.xaml(.cs)     # Coordinador principal de vistas
│   ├── ChartRenderer.cs         # Gráficas vectoriales (barras, donut, comparativas, cuota)
│   ├── Collector.cs             # Gestión multiproveedor y decodificación off-UI-thread
│   ├── Models.cs                # Modelos y estado por proveedor
│   ├── ThemeManager.cs          # Tema claro / oscuro + detección de Windows
│   └── Formatters.cs            # Formateo regional de moneda, tokens y cuentas regresivas
└── poc/                         # Colectores desacoplados y motor analítico (Node.js 24)
    ├── codex-poc.mjs            # Daemon de Codex (App Server + rollouts)
    ├── antigravity-poc.mjs      # Daemon de Antigravity (agy CLI + SQLite)
    ├── pricing.mjs              # Catálogo oficial de tarifas y calculadora por llamada
    ├── pricing-sync.mjs         # Sincronización HTTPS cada 24 h con validación estricta
    ├── report.mjs               # Agregación 24h/7d/30d, modelo×esfuerzo y sesiones
    └── *.test.mjs               # Suite de pruebas unitarias
```

## Documentación técnica

- [Arquitectura del sistema](ARCHITECTURE.md)
- [Metodología de medición y precios API](MEASUREMENT_METHODOLOGY.md)
- [Seguridad y privacidad](SECURITY.md)
- [Guía CLI de colectores y pruebas](poc/README.md)
