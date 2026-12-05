# AI Usage Intelligence

Aplicación de escritorio **local-first** para Windows que monitorea en vivo el consumo real de cuota, tokens y costo equivalente de API para **OpenAI Codex** y **Google Antigravity**.

> **Privacidad por diseño:** todo corre localmente en tu equipo. Las vistas previas de tus preguntas solo viven en memoria y **nunca se escriben en disco**; no se leen ni exportan credenciales, cookies ni texto de conversaciones.

## Características principales

- **Monitoreo multiproveedor en paralelo (`Codex` y `Antigravity`):**
  - **Codex:** consulta cuota oficial en vivo (`5 horas` y `Semanal`) vía `codex app-server` (`account/rateLimits/read`) y analiza rollouts locales (`.jsonl` / `.jsonl.zst`) con caché incremental.
  - **Antigravity:** consulta la cuota con `agy usage --json` y lee las bases locales de `~/.gemini/antigravity/conversations/*.db` en modo solo lectura. La interfaz muestra los grupos y ventanas que devuelve cada cuenta.
- **Equivalente teórico de API con tarifas oficiales:**
  - Calcula el costo equivalente por **llamada**, por **pregunta**, por **sesión** y en ventanas de **24 h · 7 días · 30 días**.
  - Respeta la semántica exacta de tokens por proveedor (entrada inclusiva vs. exclusiva de caché, razonamiento incluido en salida) y aplica **tramos de contexto largo** (`> 272k` en OpenAI GPT-6.x / 5.4 y `> 200k` en Gemini Pro) llamada por llamada.
  - Calcula **ahorro real por prompt caching** y **cache hit rate (%)**.
  - **Sincronización automática cada 24 h** del catálogo público de precios en segundo plano, con tarifas oficiales fechadas como base prioritaria.
- **Dashboard orientado a decisiones (sin métricas de relleno):**
  - **Terminología unificada (`Chat → Prompt → Pasos del modelo`):** distingue claramente un chat, tus prompts (y ejecuciones automáticas) y cada paso del modelo (`1.º paso`, `Iteración`, `Subagente`), con glosario integrado.
  - **Resumen:** cuota disponible en vivo, reinicios, autonomía estimada, gráfico de evolución, historial desplegable de lecturas y panel unificado de fuentes, privacidad y glosario.
  - **Chats y análisis:** elegí un proyecto o chat. Cada turno muestra las bajas de 5 h y semanal en la misma fila. La ventana en curso aparece encima del historial y podés elegir una para filtrar los turnos.
  - **Vista general:** explorá `24 h / 7 días / 30 días` por chat, por prompt o por ventana de cuota. El gráfico y el detalle comparten la selección y el desglose distingue el uso de cuenta de las bajas exactas y parciales. También podés comparar modelos, niveles de esfuerzo y equivalente API.
  - **Benchmarks.** En **Pruebas**, configurá una tarea, elegí uno o más modelos y decidí si corrés con skills, sin skills o ambas condiciones A/B. La comparación muestra veredicto, tests, bajas de 5 horas y semanal, tiempo y tokens. En **Resultados** podés revisar el histórico y exportarlo. El equivalente API del plan se calcula al desplegarlo en Pruebas.
  - **Tema claro y oscuro:** detecta automáticamente la preferencia de Windows y permite alternar con un clic.

## Abrir en Windows

Descargá y abrí el [portable de Windows x64](https://github.com/nahuel1506/ai-usage-app/releases/latest/download/AI-Usage-Intelligence-win-x64.exe) en Windows 10 u 11. El ejecutable incluye .NET, Node.js y los colectores. Detecta los agentes instalados y muestra los que podés usar. Si instalás otro agente después, usá **Consultar uso** para detectarlo.

Si usás Antigravity y falta `agy`, en **Resumen** aparece **Instalar lector de cuota**. AI Usage descarga el ejecutable oficial de Google y verifica su firma. Usá **Iniciar sesión** si la herramienta requiere acceso a tu cuenta. Las pruebas de benchmarks pueden requerir Python o Docker, según la tarea.

La versión portable busca actualizaciones al abrir y cada hora. Cuando termina de descargar y verificar una versión, aparece **Actualizar app**. La aplicación se reinicia para aplicarla y conserva la configuración y las mediciones locales.

## Compilar y publicar

Para compilar desde el repositorio se usan el SDK de .NET 10 y Node.js 24. Todo se maneja desde un único script (`build.ps1`) con dos modos:

**1. Build de prueba (rápido, para desarrollar y probar cambios):**

```powershell
.\build.ps1
```

Ejecuta las pruebas unitarias, compila la app en Release y actualiza `Abrir AI Usage Intelligence.exe` en la raíz (ignorado por Git). Al hacer `git push` solo se sube el código fuente: nunca se suben ejecutables ni se publican Releases automáticamente.

**2. Build y publicación de Release (cuando una versión vale la pena distribuir):**

```powershell
.\build.ps1 release          # sube automáticamente el número de versión (ej. 1.0.1 -> 1.0.2)
.\build.ps1 release 1.1.0    # o especificando la versión exacta
```

Compila el portable de Windows x64 en una carpeta temporal, valida su tamaño (límite 512 MiB del actualizador / 2 GiB de GitHub Releases), publica el [Release en GitHub](https://github.com/nahuel1506/ai-usage-app/releases) con su SHA-256 y limpia los temporales para no acumular binarios en el repo. Si querés probar el ejecutable portable sin publicarlo todavía, corré `.\build.ps1 release -Local`.

Para correr las pruebas unitarias:

```powershell
node --test poc/poc.test.mjs poc/antigravity.test.mjs poc/pricing.test.mjs poc/architecture.test.mjs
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
