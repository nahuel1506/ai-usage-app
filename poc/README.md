# Colectores CLI y pruebas (`poc/`)

Esta carpeta contiene las sondas desacopladas en **Node.js 24+** que alimentan a la aplicación de escritorio (y que también pueden ejecutarse directamente desde la terminal).

## Colector de Codex (`codex-poc.mjs`)

Consulta la cuota oficial mediante `codex app-server` y analiza los rollouts locales en `%USERPROFILE%\.codex`.

```powershell
# Muestra única en JSON legible
node poc/codex-poc.mjs

# Monitoreo continuo cada 30 segundos grabando en %LOCALAPPDATA%\QuotaLab\poc
node poc/codex-poc.mjs --watch --interval 30 --json --details --session-view
```

Opciones: `--interval <30..3600>`, `--samples <n>`, `--hours <1..168>`, `--codex <ruta-absoluta>`, `--question-previews`, `--stop-on-stdin-close`.

## Colector de Antigravity (`antigravity-poc.mjs`)

Consulta con `agy usage --json` las ventanas de cuota que Google reporta para la cuenta. También lee las conversaciones SQLite en `%USERPROFILE%\.gemini\antigravity\conversations` en modo solo lectura.

```powershell
# Muestra única con analítica 24h / 7d / 30d y detalles de sesión
node poc/antigravity-poc.mjs --json --details --session-view

# Monitoreo continuo cada 30 segundos
node poc/antigravity-poc.mjs --watch --interval 30 --json --details --session-view
```

Opciones: `--interval <5..3600>`, `--samples <n>`, `--hours <1..168>`, `--home <ruta-absoluta>`, `--agy <ruta-absoluta>`, `--question-previews`, `--stop-on-stdin-close`.

## Pruebas unitarias

```powershell
node --test poc/poc.test.mjs poc/antigravity.test.mjs poc/claude.test.mjs poc/pricing.test.mjs poc/skill-usage.test.mjs
```

Cubre:
- Deduplicación de cuotas, reconciliación, discontinuidades y atribución de intervalos (`poc.test.mjs`).
- Las filas del chat, su detalle y los prompts de `quotaHierarchy` en `chats[].items[]` pueden incluir `skills` con nombre, hora ISO (`at`), origen (`manual`, `agent` o `unknown`) y evidencia (`injected`, `read` o `invoked`). La lista se deduplica por nombre para cada prompt y grupo de cuota. En la jerarquía solo se incluyen cargas dentro de la ventana de 5 h, semanal o de calendario, con el inicio incluido y el fin excluido. Las rutas y los argumentos de herramientas quedan fuera del informe. Hay casos de detección y privacidad en `skill-usage.test.mjs`, `activity-windows.test.mjs`, `antigravity.test.mjs` y `claude.test.mjs`.
- Decodificador Protobuf, lector SQLite con caché incremental y parser de `agy /usage` (`antigravity.test.mjs`).
- Tarifario oficial, semántica inclusiva/exclusiva de caché, tramos de contexto largo (`>272k` / `>200k`), sincronización externa, desglose `Modelo × Esfuerzo`, promedios de cuota por sesión/turno y comparativa intrasesión (`pricing.test.mjs`).
