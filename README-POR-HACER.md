# Por hacer · Cuota y equivalente de API

**Estado al 30 de diciembre de 2026** · Quedaron verificadas la selección de tarifas, la carga del historial y la auditoría por perfil. El [procedimiento de auditoría](MEASUREMENT_METHODOLOGY.md#auditoría-local-del-historial) permite repetir las mediciones por proveedor. La auditoría del 12 de diciembre queda al final como referencia histórica.

## Resultados del 30 de diciembre

Comparación local sobre una misma copia de las lecturas y tarifas, con la versión 1.0.23 como base. Ninguna de las 110 ventanas de Codex y Antigravity superó el consumo observado al sumar mediciones y estimaciones. Los datos de Claude Code se comprobaron con casos de prueba porque faltaba historial real de ese proveedor.

**Cobertura.** En diez ventanas semanales de Codex Pro Lite se observaron 744 puntos porcentuales acumulados. Los puntos con medición completa se mantuvieron en 111. Los parciales pasaron de 253 a 258 y los estimados de 351 a 361. El saldo sin atribuir bajó de 29 a 14. Se detectaron cuatro reinicios anticipados con el mismo vencimiento. En una ventana cerrada de 86 puntos, los prompts pasaron de explicar 74 a 84. Otra actividad explicó un punto y quedó uno sin atribuir.

En Gemini, 33 de 34 prompts de una semana terminaron antes de la primera lectura guardada. Esa lectura ya registraba 36,2817 puntos y la última 36,6567. Solo hubo evidencia para repartir la diferencia de 0,375 puntos. La muestra de Antigravity aportó cuatro pares entre ambos grupos y escalas, insuficientes para decidir qué método funciona mejor allí. Las ventanas antiguas de Codex Plus carecían de observaciones completas aptas para esta comparación.

**Reparto simulado de Codex Pro Lite.** De 165 observaciones elegibles, 96 registraron cero. Se formaron pares consecutivos sin mezclar ventanas. Los 54 pares con consumo positivo sumaron 92 puntos. Cada par se evaluó antes de incorporarlo al entrenamiento.

| Método | Error medio por prompt | Error absoluto acumulado / consumo |
|---|---:|---:|
| Partes iguales | 0,593 pp | 69,6 % |
| Tokens | 0,289 pp | 33,9 % |
| Equivalente API | 0,272 pp | 32,0 % |
| Calibración cuando hay evidencia, API en el resto | 0,272 pp | 32,0 % |

La calibración pudo aplicarse en 25 pares. Se mantuvo el método de producción. Este ensayo sobre turnos aislados mide el reparto de un total conocido. Sigue faltando una referencia independiente de lo que consumió cada prompt realmente simultáneo.

**Rendimiento.** Mediana de nueve repeticiones intercaladas, tras una de calentamiento, con datos ya en memoria. El cálculo de informes de Codex pasó de 680 a 511 ms y el de Antigravity de 141 a 127 ms. Se comprobó la igualdad de los importes de las 94.991 llamadas. En la prueba sintética de 60.000 capturas de Codex, el lector pasó de retener 51,2 a 22,8 MiB. En siete pares de pruebas de interfaz, la primera visita a Benchmarks bajó de 243 a 192 ms y diez refrescos de Chats con 1.200 prompts bajaron de 247 a 205 ms. Son mediciones de esas operaciones en este equipo.

## Retomar desde otra computadora

Usá Node.js 24 desde la raíz del repositorio. Para compilar la aplicación de escritorio también necesitás Windows y el SDK de .NET 10. Los [pasos de compilación](README.md) y la [metodología actual](MEASUREMENT_METHODOLOGY.md) están en el repo.

```powershell
# Si todavía no tenés el repositorio
git clone https://github.com/nahuel1506/ai-usage-app.git
Set-Location ai-usage-app

# Si ya lo tenés, desde la raíz del repositorio
git switch main
git pull --ff-only origin main
```

Podés verificar la corrección sin conectar una cuenta. Los resultados agregados de la auditoría se incluyen al final. Git no transporta historiales locales, sesiones, claves ni conversaciones. Para comparar la cobertura en otro equipo, usá el mismo conjunto de lecturas antes y después de cada cambio en ese equipo.

## Pendientes en orden de prioridad

### 1. Corregir el precio de GPT-6.3 Astra y la selección de tarifas

- [x] Registrar la versión exacta y sus tarifas de contexto largo en [pricing.json](config/pricing.json). Evitar que las versiones futuras hereden el precio base.
- [x] Respetar la vigencia y los umbrales del catálogo incluido en [pricing.mjs](poc/analytics/pricing.mjs). Dejar sin precio las llamadas con datos de tarifa insuficientes.
- [x] Agregar pruebas en [pricing.test.mjs](poc/pricing.test.mjs) para 6.3, 6.2, la versión base, un modelo desconocido y solicitudes de 272.000 y 272.001 tokens de entrada.
- [x] Recalcular el histórico, verificar la invalidación de [la caché de Benchmarks](desktop/Modules/Pricing/BenchmarkApiCostCache.cs) y contrastar el mismo caso en Chats, Mi plan y Benchmarks.

**Caso de control sin datos privados**

```powershell
node --input-type=module -e "import {priceRequest} from './poc/analytics/pricing.mjs';console.log(priceRequest({input_tokens:100000,cached_input_tokens:90000,output_tokens:1000},'gpt-6.3-astra',{provider:'codex',at:Date.parse('2026-12-12T14:00:00Z')}).usd)"
```

La versión auditada daba **USD 0,24**. Con la tarifa Standard corregida da **USD 0,156** por 10.000 tokens nuevos, 90.000 de caché y 1.000 de salida.

### 2. Recuperar el historial sin releerlo entero en cada consulta

- [x] Cargar completos los archivos recientes por cuenta y proveedor y reutilizar las lecturas en memoria. El [lector](poc/shared/quota-recordings.mjs) conserva hasta 106.560 capturas y limita a los últimos 4 MiB los archivos con más de 37 días sin cambios.
- [x] Probar archivos de más de 4 MiB, cambio de mes, reinicio, truncado, última línea incompleta, duplicados y cambio de cuenta.
- [x] Acotar los intervalos afectados por sesiones omitidas y excluir los tramos sin evidencia suficiente.
- [x] Medir carga inicial del lector, memoria y actualización. Comprobar por separado las ventanas de 5 horas y las semanales.

### 3. Explicar por qué una lectura es compartida

- [ ] Distinguir en [interaction-quota.mjs](poc/analytics/interaction-quota.mjs) dos turnos consecutivos dentro de una misma lectura, turnos realmente simultáneos y cobertura incompleta. Aprovechar el indicador existente `simultaneous`.
- [ ] Reflejar la causa en el detalle del prompt. Probar dos turnos consecutivos, dos chats paralelos, agentes delegados y un reinicio de cuota.
- [ ] Comprobar que las porciones estimadas y medidas nunca dupliquen un descenso de la cuenta. Mantener los consumos de 5 h y semanal independientes.

### 4. Separar la suscripción del equivalente API

- [ ] En [quota-estimates.mjs](poc/analytics/quota-estimates.mjs), distinguir las reglas de cuota de los precios de API. Validar modelo, plan, contexto y velocidad cuando exista evidencia. Usar GPT-6.1 Sol como caso de prueba.
- [ ] Mantener el equivalente en USD comparable entre pantallas e indicar si falta precio para parte de las llamadas.

### 5. Medir la precisión por perfil

- [x] Repetir el ensayo de pares con una muestra más amplia y validar cronológicamente sin entrenar con datos futuros.
- [x] Registrar muestras, ceros, error absoluto medio y error relativo acumulado por plan, modelo, esfuerzo y ventana.
- [ ] Repetir con historial real de Claude Code y con más pares aislados de Antigravity.

### 6. Mostrar la calidad de la estimación

- [ ] Distinguir medición completa, parcial, reparto por API, estimación calibrada y falta de datos en prompts, chats, proyectos y modelos. Mostrar la explicación en el detalle y mantener el resumen simple.
- [ ] Verificar cobertura y redondeo con ejemplos pequeños. Evitar presentar una lectura sin variación como prueba de consumo nulo.

## Verificación

```powershell
node --test "poc/*.test.mjs"
.\build.ps1
```

La primera orden ejecuta las pruebas de Node. La segunda compila la versión local sin publicar una release.

---

## QuotaLab · Auditoría de cuota y equivalente API

12 de diciembre de 2026 · Corte de actividad a las 14:39 de Montevideo · [Versión revisada](https://github.com/nahuel1506/ai-usage-app/commit/7348d540a55c5cb0b2e1f89fd0c92f4a0e05c9a3)

**Corregiría primero la tarifa de GPT-6.3 Astra y la lectura del historial.** La primera cambia mucho los dólares que muestra la app. La segunda permite evaluar si los porcentajes que reparte QuotaLab son fiables. Los cambios que probé en memoria no se aplicaron a la app ni a los registros.

### 1. Qué mide cada cifra

| Dato | Cómo interpretarlo |
|---|---|
| Saldo de la cuenta | Última lectura del proveedor para ese límite y plan. Depende de la hora y resolución de la lectura. |
| Medición completa | Diferencia de dos lecturas que encierran el prompt sin otra actividad local compatible detectada. Puede incluir actividad de otro equipo y redondeo. |
| Parcial | Observación de una parte del turno. No permite inferir sola el costo completo. |
| Compartida | La misma lectura pudo abarcar más de un turno. Incluso dos turnos consecutivos pueden compartir lectura. |
| Estimación ≈ | Parte de un cambio observado de la cuenta, distribuida según las llamadas del intervalo. No hay un contador individual del proveedor que confirme cada parte. |
| Equivalente API | USD teóricos para las llamadas registradas con las tarifas del catálogo. La suscripción se paga por separado. |

Los límites de 5 horas y semanal se tratan por separado. Un punto porcentual (pp) equivale a pasar, por ejemplo, de 26 % a 27 % usado. Una lectura que se mantiene en 26 % puede ocultar consumo menor que la resolución del contador.

### 2. Equivalencia de API

Procesé 25.011 llamadas agrupadas de Codex y 6.612 de Antigravity. Todas encontraron una tarifa local. Esto mide cobertura del catálogo, no exactitud. La muestra depende de los archivos disponibles e incluye llamadas de agentes vinculados. No representa una factura ni necesariamente todo el uso de la cuenta.

[El cálculo](https://github.com/nahuel1506/ai-usage-app/blob/7348d540a55c5cb0b2e1f89fd0c92f4a0e05c9a3/poc/analytics/pricing.mjs#L55) distingue entrada nueva, lectura y escritura de caché, y salida. Para Codex, resta la caché de la entrada total. Para Antigravity y Claude, toma la entrada como nueva y agrega los componentes de caché. El razonamiento ya incluido en la salida se cuenta una vez. Se multiplica cada componente por su precio por millón y se suman los importes por llamada. [Benchmarks](https://github.com/nahuel1506/ai-usage-app/blob/7348d540a55c5cb0b2e1f89fd0c92f4a0e05c9a3/poc/analytics/benchmark-value.mjs#L7) calcula un rango cuando los tokens agregados podrían pertenecer a varias llamadas y cruzar el umbral de contexto largo.

#### QuotaLab calcula GPT-6.3 Astra con la tarifa de GPT-6 Astra

[El catálogo](https://github.com/nahuel1506/ai-usage-app/blob/7348d540a55c5cb0b2e1f89fd0c92f4a0e05c9a3/config/pricing.json#L5) contempla 6.2 explícitamente, pero una expresión general acepta cualquier versión menor de Astra. [El selector de tarifas](https://github.com/nahuel1506/ai-usage-app/blob/7348d540a55c5cb0b2e1f89fd0c92f4a0e05c9a3/poc/analytics/pricing.mjs#L112) elige la primera coincidencia local antes de consultar la entrada exacta sincronizada. Actualizar la caché por sí solo no corrige este caso.

| USD por millón de tokens | Entrada nueva | Lectura de caché | Salida |
|---|---:|---:|---:|
| Tarifa aplicada | 10 | 1 | 50 |
| [GPT-6.3 Astra Standard](https://developers.openai.com/api/docs/models/gpt-6.3-astra) | 8 | 0,40 | 40 |

Las 3.266 llamadas de este modelo fueron del 12 de diciembre. La mayor entrada alcanzó 246.831 tokens, por debajo del umbral de 272.000. Sumaron 6.855.516 tokens nuevos, 551.311.488 de caché leída y 1.083.466 de salida. No hubo escrituras explícitas. El 98,77 % de la entrada fue caché. Solo por ese componente, la diferencia llega a USD 330,79.

- **USD 674,04 → USD 318,71** para el modelo. La cifra de QuotaLab excede en USD 355,33 la referencia Standard, un 111,5 % sobre esa referencia.
- **USD 2.021,15 → USD 1.665,82** en la muestra de Codex al cambiar únicamente esa tarifa. No validé todos los precios históricos.
- En una segunda pasada con las mismas llamadas y lecturas, 15 de las 18 estimaciones de la semana activa cambiaron más de 0,00001 pp. La diferencia máxima fue **0,043 pp**. El total repartido se mantuvo en 25 pp de los 26 observados. Al comparar llamadas del mismo modelo, una variación proporcional de precio se cancela al normalizar los pesos. Entre modelos distintos el efecto puede ser mayor.

Verifiqué también los componentes estándar de Gemini 4 Neon e Hydrogen con [Google](https://aistudio.google.com/docs/pricing) y de Claude Opus y Sonnet 5.5 con [Anthropic](https://platform.claude.com/docs/en/about-claude/pricing). Coinciden en los precios de entrada, lectura de caché y salida revisados. Falta confirmar las condiciones de cada solicitud, las herramientas facturables, las modalidades de velocidad y la vigencia histórica de cada tarifa. Un catálogo externo sin fecha ni regla de contexto largo tampoco debe reemplazar automáticamente una tarifa oficial.

### 3. Cuota e historial

[El algoritmo](https://github.com/nahuel1506/ai-usage-app/blob/7348d540a55c5cb0b2e1f89fd0c92f4a0e05c9a3/poc/analytics/quota-estimates.mjs#L61) reserva las mediciones directas y divide las lecturas compartidas en intervalos. Para cada intervalo válido distribuye su aumento de cuota en proporción al costo API de las llamadas. Respeta los reinicios, la cobertura de archivos y el consumo ya reservado. Puede dejar consumo sin asignar. El esfuerzo influye mediante el consumo registrado y, cuando hay suficientes datos, el perfil histórico.

[La calibración](https://github.com/nahuel1506/ai-usage-app/blob/7348d540a55c5cb0b2e1f89fd0c92f4a0e05c9a3/poc/analytics/quota-estimates.mjs#L20) agrupa por proveedor, plan, grupo de cuota, duración de ventana, modelo y esfuerzo en el historial de una cuenta. Exige seis observaciones aisladas, al menos tres positivas y tres pp acumulados. Luego evalúa cronológicamente tres o más predicciones con un error absoluto acumulado de hasta el 50 % del consumo observado. Si algún perfil del reparto no cumple, vuelve al peso en USD para todo ese intervalo. El umbral del 50 % es una condición interna, no una garantía de precisión por prompt.

#### El límite de lectura deja afuera mediciones válidas

[El lector](https://github.com/nahuel1506/ai-usage-app/blob/7348d540a55c5cb0b2e1f89fd0c92f4a0e05c9a3/poc/shared/quota-recordings.mjs#L9) conserva los últimos 4 MiB de cada archivo mensual y hasta 50.000 muestras. Los dos archivos de diciembre superaban los 11 MB. Repetí el cálculo con el índice de proyectos de Codex, validación de cuenta y los mismos controles de atribución, ampliando solo el límite de bytes en memoria hasta cubrir ambos archivos. Son filas de prompt por ventana. Un prompt puede participar en dos escalas o cruzar un reinicio.

| Escala | Completas habituales → archivo completo | Estimadas habituales → archivo completo | Calibradas dentro de las estimadas, antes → después |
|---|---:|---:|---:|
| Codex semanal | 4 → 50 | 73 → 71 | 0 → 3 |
| Codex 5 h | 0 → 0 | 16 → 16 | 0 → 0 |
| Antigravity semanal | 0 → 4 | 1 → 10 | 0 → 0 |
| Antigravity 5 h | 0 → 6 | 1 → 10 | 0 → 0 |

En la lectura habitual, de 659 filas semanales de Codex clasificadas como compartidas, solo 86 mostraban superposición temporal de turnos. La mayoría compartía el intervalo de lectura o tenía otra ambigüedad. Además, [el lector de sesiones](https://github.com/nahuel1506/ai-usage-app/blob/7348d540a55c5cb0b2e1f89fd0c92f4a0e05c9a3/poc/providers/codex/rollouts.mjs#L489) inspeccionó 127 de 201 archivos. Omitió uno comprimido de unos 501 MB. [La protección de cobertura](https://github.com/nahuel1506/ai-usage-app/blob/7348d540a55c5cb0b2e1f89fd0c92f4a0e05c9a3/poc/analytics/interaction-quota.mjs#L167) dejó sin atribución segura ventanas anteriores al 28 de noviembre. Leer el mes completo no recupera por sí solo esas sesiones. Los registros activos siguen creciendo y los resultados pueden variar al actualizar.

### 4. Qué precisión pude comprobar

**Reparto simulado.** Con los archivos mensuales completos hubo 46 observaciones semanales aisladas de Codex Pro Lite aptas para calibración. De ellas, 26 registraron 0 pp, 18 registraron 1 pp y 2 registraron 3 pp. Las ordené por hora de lectura final, formé 23 pares consecutivos sin reutilizar turnos y descarté siete pares con suma cero. Para cada uno de los 16 pares restantes oculté las dos cuotas individuales, conservé la suma y la repartí según cada método. Comparé el resultado con las dos lecturas originales.

| Método | Error absoluto medio por prompt | Suma de errores absolutos / suma observada |
|---|---:|---:|
| Mitad y mitad | 0,500 pp | 66,7 % |
| Tokens totales | 0,373 pp | 49,7 % |
| Equivalente API | **0,356 pp** | **47,5 %** |

La ventaja frente a tokens solos fue pequeña. La simulación evalúa el peso del reparto con observaciones redondeadas y una muestra reducida. No reproduce retrasos de lectura ni subagentes simultáneos. **No permite asignar un porcentaje de precisión a tus chats reales en paralelo.**

**Calibración con observaciones posteriores.** Apliqué las condiciones de entrenamiento del código y predije el consumo de cada turno elegible solo con los anteriores de su grupo. Para GPT-6.2 Astra en máximo hubo 17 predicciones, error medio de 0,366 pp y error acumulado relativo del 56,5 %. Para GPT-6.2 Sol en máximo hubo seis, 0,409 pp y 122,7 %. Ambos terminaron por encima del límite interno. En Sol solo se observaron 2 pp durante la validación, así que el porcentaje es muy sensible al redondeo. Estas cifras miden predicción de un consumo aislado, una tarea distinta del reparto de un total conocido.

En Gemini 4 Neon, cinco muestras de 5 h dieron entre 3,333 y 3,334 pp por USD y dos semanales dieron unos 0,833 pp por USD. Sirve como hipótesis para validar con más ventanas del mismo plan. No generalizaría esa relación a otros grupos.

### Diferencias entre suscripción y API

[OpenAI documenta](https://developers.openai.com/codex/pricing) diferencias por modalidad y modelo. Por ejemplo, GPT-6.1 Sol no aplica el recargo por contexto largo al uso incluido, aunque [su API sí lo aplica](https://developers.openai.com/api/docs/models/gpt-6.1-sol). En la muestra, 1.603 de 3.316 llamadas de ese modelo superaron el umbral. Mantener el cálculo de USD independiente y validar por separado los pesos de la cuota.

Se ejecutaron 52 pruebas de precios, mediciones, ventanas, alcance y proveedores sin fallos. La comparación de tarifas y el ensayo histórico son verificaciones adicionales. Ninguna prueba sustituye una factura ni una lectura aislada de cada prompt simultáneo.
