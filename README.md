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
- **Dashboard orientado a decisiones (sin métricas de relleno):**
  - **Resumen unificado:** recomendación en vivo **Mejor disponible ahora**, actividad combinada de 30 días, cuotas disponibles con predicción de agotamiento, gráfico de evolución multiproveedor (`Todos` o por proveedor/pool, diferenciando `5 h` continua vs. `Semanal` punteada) y alertas en bandeja del sistema.
  - **Chats y análisis:** lentes limpios y separados para **`Cuota 5 h`**, **`Semanal`** y **`Costo API ($)`** (con período `24 h / 7 días / 30 días`), línea temporal interactiva, desglose por proyecto/chat/prompt/esfuerzo/modelo y alertas accionables de desperdicio.
  - **Benchmarks y laboratorio de modelos:** corridas nativas y Harbor (incluyendo suite Frontier de 7 tareas), comparación multi-modelo con configuración de skills por modelo o A/B, pausa/reanudación en vivo, límite de tiempo personalizable o ilimitado, **cola persistente y reanudable** (`benchmark-queue.json`), **mapa de calor Test × Modelo**, **deriva por versión/fecha**, impacto de skills y **Valor del plan**.
  - **Personalización y datos:** 6 paletas de color × modo claro/oscuro (12 temas verificados en contraste WCAG), bandeja del sistema, inicio con Windows y gestión directa de exportación/limpieza/carpeta de datos desde Configuración.

## Abrir en Windows

Descargá y abrí el [portable de Windows x64](https://github.com/nahuel1506/quotalab/releases/latest/download/QuotaLab-win-x64.exe) en Windows 10 u 11. El ejecutable incluye .NET, Node.js y los colectores. Detecta los agentes instalados y muestra los que podés usar. Si instalás otro agente después, usá **Consultar uso** para detectarlo.

Si usás Antigravity y falta `agy`, en **Resumen** aparece **Instalar lector de cuota**. QuotaLab descarga el ejecutable oficial de Google y verifica su firma. Usá **Iniciar sesión** si la herramienta requiere acceso a tu cuenta. Las pruebas de benchmarks pueden requerir Python o Docker, según la tarea.

La versión portable busca actualizaciones al abrir y cada hora. Cuando termina de descargar y verificar una versión, aparece **Actualizar app**. La aplicación se reinicia para aplicarla y conserva la configuración y las mediciones locales.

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

Compila el portable de Windows x64 en una carpeta temporal, valida su tamaño (límite 512 MiB del actualizador / 2 GiB de GitHub Releases), publica el [Release en GitHub](https://github.com/nahuel1506/quotalab/releases) con su SHA-256 y limpia los temporales para no acumular binarios en el repo. Si querés probar el ejecutable portable sin publicarlo todavía, corré `.\build.ps1 release -Local`.

Para correr las pruebas unitarias:

```powershell
node --test poc/poc.test.mjs poc/antigravity.test.mjs poc/claude.test.mjs poc/pricing.test.mjs poc/architecture.test.mjs
python -B -m unittest -v poc/test_benchmarks.py
```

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
