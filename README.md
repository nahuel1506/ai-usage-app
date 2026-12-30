# QuotaLab

[Por hacer · Auditoría y mejoras pendientes de cuota y precios de API](README-POR-HACER.md)

Aplicación de escritorio **local-first** para Windows que monitorea en vivo el consumo real de cuota, tokens y costo equivalente de API para **OpenAI Codex**, **Google Antigravity** y **Claude Code**.

> **Privacidad por diseño:** todo corre localmente en tu equipo. Las vistas previas de tus preguntas solo viven en memoria y **nunca se escriben en disco**; no se leen ni exportan credenciales, cookies ni texto de conversaciones.

## Características principales

- **Monitoreo multiproveedor en paralelo (`Codex`, `Antigravity` y `Claude Code`):**
  - **Codex:** consulta cuota oficial en vivo (`5 horas` y `Semanal`) vía `codex app-server` (`account/rateLimits/read`) y analiza rollouts locales (`.jsonl` / `.jsonl.zst`) con caché incremental.
  - **Antigravity:** consulta la cuota con `agy usage --json` agrupando por pool (`Gemini` y `Claude/GPT`, ventanas de `5 horas` y `Semanal`) y lee las bases locales de `~/.gemini/antigravity/conversations/*.db` en modo solo lectura.
  - **Claude Code** usa el informe válido más reciente de Claude Desktop, la [línea de estado](https://code.claude.com/docs/en/statusline), la caché de uso de la CLI o el historial de sesiones. **Último informe** conserva la hora original. Si falta el horario del reinicio, Chats agrupa por semanas de calendario y marca con ≈ las estimaciones entre informes.
    - Para actualizar el saldo sin entrar en **Uso**, abrí **Configuración → Agentes → Claude Code** y marcá **Actualizar la cuota cada 5 minutos**. Es opcional y funciona mientras el monitor está activo. Requiere una CLI compatible de la serie 2 a partir de 2.1.300 y una sesión de suscripción de la misma cuenta y organización que en Desktop. QuotaLab consulta [`/usage`](https://code.claude.com/docs/en/commands) sin pedirle una respuesta al modelo.
    - Si la terminal carece de sesión o el plan no devuelve datos, siguen disponibles los informes locales. Abrí [Uso](https://support.claude.com/en/articles/9797557-usage-limit-best-practices) en Desktop o el panel de la bandeja de Windows y tocá **Consultar cuota** en QuotaLab. **Actualizar tarifas** solo modifica los precios de referencia.
    - Tocá el estado de la barra superior para ir a **Configuración → Agentes** y elegí **Consultar cuota**. Si ves **Otra cuenta**, revisá que la terminal y Desktop estén en la misma cuenta y organización. **Conexión y archivos → Copiar diagnóstico** permite compartir la versión y el estado sin incluir rutas, identificadores ni chats.
- **Equivalente API en USD**
  - Calcula el costo equivalente por **llamada**, por **pregunta**, por **sesión** y en ventanas de **24 h · 7 días · 30 días**.
  - Aplica la tarifa estándar por modelo y por solicitud. Separa entrada nueva, lectura y escritura de caché, y salida con razonamiento. El equivalente es una referencia para comparar actividad. El porcentaje de suscripción y la factura real pueden seguir reglas diferentes.
  - El contexto largo se evalúa en cada llamada. Por ejemplo, el umbral es de 272.000 tokens de entrada en Astra 6.2 y 6.3, 200.000 en Gemini 3.1 Pro y 100.000 en Claude Haiku 5.5. El catálogo registra las excepciones por modelo.
  - Calcula el ahorro teórico por lectura de caché, la proporción de entrada reutilizada y las alertas de desperdicio.
  - **Sincronización automática cada 24 h** del catálogo público de precios en segundo plano, con tarifas oficiales fechadas como base prioritaria.
## Vistas de la aplicación

- **Resumen** muestra los saldos y reinicios por cuenta y grupo. Elegí una fila para ver sus gráficas de las últimas 5 horas y los últimos 7 días. Si solo hay una cuota, su gráfica ocupa todo el ancho. Pasá el puntero por un saldo para ver cuántos prompts podrían quedar. Cuando hay una baja entre dos lecturas comparables, **Ver actividad** abre ese tramo en Chats. **Chats recientes** permite comparar el consumo del último prompt con el total de cada chat en el mismo período.
- **Mi plan** se abre arriba a la derecha de **Resumen**. Podés editar el abono, comparar otro plan y revisar el equivalente API de los últimos 30 días. **Cobertura de precios** indica cuántas llamadas se pudieron calcular. Para simular una tarea, ingresá un costo en dólares o elegí **Usar el último prompt**. Se muestran el consumo estimado y, con una lectura vigente, el saldo que quedaría en cada cuota.
- **Chats** abre la bitácora de la cuenta. En **Todos los proyectos** o en un proyecto, alterná entre **Vista rápida** y **Actividad por chat**. La segunda alinea el saldo con las barras de actividad. Elegí una caída, usá las flechas para recorrer los tramos o acercate a uno y abrí sus prompts. La coincidencia horaria por sí sola no permite atribuir una baja a un chat.
- **Consumo estimado** se identifica con ≈. Cuando varios prompts comparten una baja de cuota, QuotaLab usa los tokens y el modelo de cada llamada para repartirla. El detalle del prompt muestra el método y la validación disponible. El historial se recalcula al cargarlo y la estimación queda separada de lo medido. [Cómo se calcula](MEASUREMENT_METHODOLOGY.md#reparto-estimado-de-cuota-compartida).
- **Benchmarks** reúne los modelos, las pruebas de biblioteca y tu proyecto en una sola ficha. En **Resultados** podés revisar el ranking, el historial y las entregas de tus proyectos.
- **Minivista** sigue al agente del último prompt en modo **Automático**. Abrí el selector para ver los íconos y el saldo semanal de cada cuenta o grupo. Si elegís uno, queda fijo hasta que vuelvas a Automático o reinicies QuotaLab.
  - En **Saldos**, tocá **Último prompt** para ver su consumo en **Actividad**. Se prioriza la cuota de 5 horas si está disponible. El texto y el nombre del chat se mantienen privados hasta que elegís **Abrir en Chats**.
  - Podés fijar la ventana sobre las demás, compactarla para ver solo los saldos o arrastrar cualquier borde para cambiar su tamaño. Cada vista recuerda su tamaño. Pulsá Esc para volver a donde estabas.
- Abrí **Configuración** desde la barra lateral o con **Ctrl + ,**. El diálogo se cierra con la X, con **Esc** o haciendo clic afuera. En **General** elegí la paleta, el modo oscuro y los avisos. **Agentes** reúne las instalaciones y herramientas. En **Datos** podés buscar versiones, exportar un respaldo y elegir qué historial limpiar.

En **Configuración → Agentes** se muestran la última lectura de cuota, la disponibilidad del historial y qué proporción de las llamadas de los últimos 30 días tiene equivalente API. Seleccioná un agente para ver los modelos, las razones de los datos faltantes y las opciones de conexión. **Actualizar tarifas** renueva el catálogo de precios. Cada agente incorpora el cambio en su próxima lectura, incluso si está en pausa y lo reanudás más tarde.

En **Resumen**, abrí **Diagnóstico de cuota** junto a la última lectura para ver cómo se reparte el consumo de la cuenta en la ventana actual y qué parte sigue sin atribuir. Podés consultar los períodos sin lecturas y los reinicios anticipados detectados. **Consultar cuota** pide un saldo actualizado. Las lecturas que faltan en el historial pueden seguir sin recuperarse.

En **Benchmarks**, usá **Actualizar modelos y skills** para volver a consultar los proveedores. La primera lectura sirve de referencia. Las siguientes indican qué modelos aparecieron y de dónde salió el dato. Si un nombre solo figura en una lista de precios, el acceso sigue sin confirmar.

En **Todos los proyectos**, en un **proyecto** y dentro de un **chat** se muestra un período a la vez. Si el plan tiene ambos límites podés alternar entre **5 h** y **Semanal**. Hacé clic en la fecha para consultar períodos anteriores con su consumo. **Histórico** identifica una ventana cerrada. Usá **Volver al actual** para regresar al período en curso.

En **Todos los proyectos**, el selector muestra el uso de la cuenta. Para el período actual usa la última lectura y para cada período cerrado, el mayor consumo registrado. Dentro de un proyecto o chat muestra la parte atribuida a ese proyecto o chat, con **≈** si incluye estimaciones. La suma de los proyectos puede ser menor que el consumo de la cuenta cuando falta información para repartirlo. **Reinicio anticipado** indica que se observó el paso a cero antes de lo previsto, con un nuevo vencimiento y lecturas cercanas a ambos lados del cambio. La hora es local.

En **Todos los proyectos** y dentro de un **proyecto**, arriba ves el chat más reciente y su último prompt. El consumo del prompt ya está incluido en el total del chat. Usá las flechas para recorrer la actividad reciente o abrí el mensaje para ver su detalle. Ordenar la tabla de reparto conserva la cronología de este recorrido.

El círculo muestra el consumo de la cuenta, del proyecto o del chat en el período elegido. Pasá el mouse por un sector o una fila para ver cuánto consumió ese proyecto, chat o prompt. Hacé clic en el sector para fijar el desglose y usá **Ver total** o **Esc** para volver. La fila abre el detalle.

La barra de **Medición** distingue entre medición completa, parcial y estimada. El ícono de información explica cada término. **≈** indica que el porcentaje incluye una estimación. Si hay consumo sin asignar, aparece por separado. Cuando hay lectura de la cuenta, el gris intermedio del círculo muestra el resto del consumo y el tramo más claro indica el saldo disponible o el que quedó al cierre.

En **Chats**, elegí el agente en la barra principal. A su derecha se abre **Proyectos**, con el buscador y las carpetas de ese agente. Usá la flecha de una carpeta para ver sus chats o hacé clic en un nombre para abrir su actividad. Al abrir un chat desde el árbol o la búsqueda, ves la ventana de 5 horas o semanal más reciente con actividad de ese chat. Si elegís un período del historial, se mantiene al actualizar. Volvé a pulsar el chat para regresar a la actividad más reciente.

En cada lectura completa, QuotaLab verifica las carpetas locales de Codex, Antigravity y Claude Code. Si faltan todas las carpetas de un proyecto, sus chats pasan a **Proyectos anteriores** y siguen apareciendo en la búsqueda y en los períodos donde hubo consumo. Al restaurar la carpeta, el proyecto vuelve a la lista principal. Usá **Consultar** para actualizarla en el momento. Las rutas remotas, los discos desconectados y los errores de permisos quedan fuera de esta clasificación.

Podés plegar la barra principal para ganar espacio. El directorio permanece abierto mientras estás en Chats. **Ctrl + K** te lleva al buscador de Chats desde cualquier sección. Podés fijar un chat con el pin y usar **Alt + ←**, **Alt + →** y **Alt + ↑** para volver, avanzar y subir un nivel.

Dentro de un **chat**, el círculo separa el último prompt de los anteriores cuando hay datos suficientes. Si un único prompt explica todo el consumo del período, el porcentaje figura una sola vez en el círculo.

**Cuota acumulada** muestra el consumo por hora en las ventanas de 5 h y en el primer día de la semana de la cuenta. Después agrupa por día. Pasá el puntero o usá el teclado para consultar un punto. El símbolo **≈** aparece a partir de la primera estimación. Cuando el acumulado ya alcanzó el total del círculo, se muestra cuántos prompts hubo en ese tramo. Seleccioná un punto para ver esos mensajes. **Prompts anteriores** muestra el modelo, el esfuerzo, la duración y la cuota si está disponible. Los logos distinguen OpenAI, Gemini y Claude. Los controles violetas indican el esfuerzo y el cronómetro marca la duración. Podés ampliar la tabla, buscar por texto, modelo o esfuerzo y abrir **Todo el historial** para consultar otras fechas.

Hacé clic en el último prompt o en una fila para consultar las cuotas disponibles, la duración, las llamadas, el contexto máximo, la caché y el equivalente API. Recorré los mensajes con ← y → o con las flechas al pie. En ese mismo pie, **Datos técnicos** amplía la ventana y **Ver resumen** la devuelve al tamaño compacto. Desde ambas vistas, Esc, la × o un clic afuera te devuelven a la pantalla de origen.

En el resumen de un prompt, **Comparar consumo** abre la comparación en la misma ventana. **Consumo inusual** señala un gasto alto frente a prompts anteriores del mismo modelo y esfuerzo. **Cómo se detecta** explica el umbral. **Comparar actividad** muestra qué cambió en la duración, las llamadas, los agentes, los tokens y el equivalente API. Se necesitan al menos 12 prompts anteriores con mediciones completas y comparables.

En los tres niveles de Chats podés ver **Modelos y esfuerzo**, **Skills usadas** y **Tokens y API** al mismo tiempo. El título o su flecha abren el detalle en una ventana centrada. Usá **Esc**, la **×** o un clic fuera para cerrarla. Los resúmenes tienen en cuenta todo el período o el historial que elegiste, aunque busques un mensaje o cambies de página.

En **Modelos y esfuerzo** podés abrir una fila para comparar sus mediciones con los últimos 30 días. La duración media usa los tiempos registrados. La mediana de cuota por prompt solo incluye mediciones completas. **Tokens y API** desglosa el costo de referencia según los datos disponibles.

Abrí **Comparar esfuerzos** desde **Modelos y esfuerzo** en Chats o desde **Benchmarks → Resultados**. Elegí una prueba de Biblioteca y ajustá el mínimo de aciertos o calidad. Se destaca el nivel que alcanzó el objetivo con menos cuota observada por ronda. Podés cambiar entre 5 h y semanal si la cuenta ofrece ambas ventanas. **Ver rondas** muestra los resultados que justifican la sugerencia.

Cuando Codex registra el modo **Persistente** de Astra, aparece junto al modelo, también en el historial. En **Datos técnicos → Llamadas** podés consultar el esfuerzo de cada llamada, incluso cuando un agente delegado usa uno distinto.

**Skills usadas** cuenta una vez cada skill por prompt, incluidas las de agentes vinculados. En **Todos los proyectos** muestra en cuántos proyectos se usó cada una. Dentro de un proyecto muestra en cuántos chats. Si el agente carece de lecturas de cuota se usa la actividad de calendario disponible de los últimos 30 días.

Tocá el nombre de una skill en el resumen o en la lista ampliada para abrir su ficha. **Actividad** muestra primero el uso más reciente. Podés desplegar cada prompt para leer los mensajes disponibles. **SKILL.md** muestra el archivo instalado actualmente, que puede haber cambiado desde el uso registrado. Si hay varias copias distintas, elegí la que querés leer. La actividad sigue disponible aunque el archivo ya no esté.

En la ficha, **En Benchmarks** compara la última versión probada con una ejecución sin la skill o con una versión anterior. Usa el historial local de las cuentas y planes actuales, independientemente del período de Chats. Solo incluye pruebas equivalentes con el mismo modelo y esfuerzo donde la skill se probó sola. La versión probada puede diferir de la instalada.

**Probar una skill** está en **Skills usadas** de Chats y en **Benchmarks → Resultados**. Elegí una skill instalada para preparar la misma prueba con y sin ella. Desde su ficha, **Probar esta skill** la deja seleccionada. Elegí los modelos, el esfuerzo y las rondas. **Revisar en Biblioteca** carga la selección para que la revises antes de iniciar las ejecuciones.

Usá **Ver en Chats** para filtrar por esa skill. El listado y los modelos del directorio se recalculan con esos prompts. La cuota y el equivalente API corresponden a los prompts completos y pueden aparecer en varias skills. La cabecera y la tabla de skills conservan los totales del período. Al cambiar de ventana en el directorio, el filtro se conserva si hay coincidencias.

Dentro del chat, el filtro afecta solo a la lista de prompts. También podés buscar por nombre de skill con la lupa. Usá la × para quitar el filtro o cambiá de período.

En el detalle de un prompt, tocá una skill del resumen o de **Cronología** para abrirla en **Datos técnicos → Skills**. Cuando hay registros, esta pestaña muestra la hora, el origen y cómo se detectó cada skill del turno completo. Tocá su fila para leer o plegar la versión instalada de **SKILL.md** en la misma ventana.

**Por vos** indica un pedido explícito asociado a una carga. **Agente** es una inferencia cuando el historial permite detectar la carga sin un pedido explícito. **Sin definir** indica que falta contexto. El lector busca invocaciones, instrucciones cargadas o lecturas de archivos de skills instaladas. Las menciones por sí solas quedan fuera. Puede faltar una skill reutilizada de un turno anterior o una carga sin evidencia en el registro. La detección tampoco demuestra que se haya seguido cada instrucción de la skill.

### Cómo interpretar el consumo

En **Chats**, abrí el total para ver cómo se calculó. Si todo el consumo es estimado, aparece un único porcentaje con ≈ y una explicación. Cuando hay lecturas directas y estimaciones, ambas partes figuran debajo del total. **Sin atribuir** es lo que queda del uso de la cuenta después de descontar proyectos y benchmarks. Puede incluir actividad anterior a la primera lectura o tramos compartidos sin datos suficientes. **Disponible en la cuenta** indica el saldo actual. En períodos cerrados se muestra **Sin usar al cierre**.

En **Benchmarks → Importar y exportar**, los JSON detallados que recibiste se consultan en **Importados**. **Locales** conserva tus pruebas y capturas de chats o prompts. Solo las pruebas ejecutadas por QuotaLab con una cuenta identificable suman consumo de benchmarks en esa cuenta. Los registros anteriores sin origen verificable siguen disponibles para consultar.

En **Resumen**, el error por prompt compara la baja típica que se habría estimado con lo que se midió después. [Cómo se calculan las mediciones](MEASUREMENT_METHODOLOGY.md)

### Probar modelos

1. En **Benchmarks**, usá **Agregar modelo** y marcá uno o más esfuerzos por tarjeta. Cada esfuerzo genera una ejecución independiente. Los agentes muestran el saldo disponible de 5 horas y semanal cuando lo informan.
2. En **Pruebas de biblioteca**, elegí por categoría. La flecha abre los criterios y **Solo elegidas** filtra la selección. **Marcar las 3 del ranking** conserva las demás pruebas. Para cambiar a una carpeta, elegí **Usar mi proyecto**. Podés volver con **Usar la biblioteca** sin perder la consigna.
3. En **Skills comunes**, desplegá cada origen para ver las subcarpetas, los prefijos compartidos (como `aws-`) y las skills **Sin categorizar**. Podés marcar un grupo entero o una skill por modelo. La columna **Todos** aplica la selección a todos los modelos. Al buscar, las casillas de grupo solo cambian las coincidencias. **Probar también sin skills** agrega una ejecución de referencia para cada esfuerzo con skills. En Biblioteca, **Variantes por esfuerzo** permite probar varios conjuntos de skills en un mismo nivel. Para repetir una misma configuración, aumentá las rondas.
4. Elegí **En serie** o **En paralelo** y ajustá las rondas. En paralelo podés usar varios modelos de la misma cuenta, elegir cuántos corren a la vez o seleccionar **Todas a la vez**. Cada vez que se libera un lugar, arranca otra ejecución de la misma ronda. La siguiente ronda espera a que termine la anterior. En Biblioteca se completa una prueba antes de empezar la siguiente.
5. Revisá la cantidad de corridas al pie. Dos modelos, tres pruebas y una ronda generan seis corridas. Con y sin skills se ejecutan doce. Tocá **Iniciar**.

Para combinar los dos orígenes, usá **Sumar proyecto** o **Sumar biblioteca**. Podés ajustar la lista en **Editar pruebas**. Tres variantes, dos pruebas de biblioteca y un proyecto dan nueve ejecuciones por ronda. Las seis primeras se evalúan en Biblioteca. Las tres últimas usan copias independientes del proyecto y las revisás vos en **Resultados → Mis proyectos**. El voto queda fuera del ranking automático. Las skills de una tanda mixta deben estar disponibles también fuera de la carpeta.

QuotaLab valida el proyecto antes de empezar. Si detenés la tanda o falta una entrega por un error de ejecución, el proyecto queda sin iniciar. Una prueba con aciertos parciales o fallida sí cuenta como entrega. Al reanudar una cola guardada solo se ejecutan las tareas pendientes de Biblioteca. **Guardar borrador** conserva la parte del proyecto.

El seguimiento muestra cada modelo con la prueba que está ejecutando. Al detener una tanda del catálogo podés reanudarla o descartar lo pendiente. Las corridas guardadas quedan en tu historial. Si cerraste la app durante la ejecución, QuotaLab revisa los resultados registrados antes de volver a gastar cuota.

Las pruebas nativas empiezan en **Ilimitado** salvo que ya tengas otro tiempo guardado. HARD-51 admite hasta 50 minutos por corrida y Harbor conserva su propio límite. La pausa por cuota de Biblioteca comprueba el saldo antes de iniciar cada ejecución. Varias ejecuciones simultáneas pueden agotar el saldo antes de la próxima comprobación. En Docker, cada ejecución necesita recursos propios.

### Resultados y ranking

En el informe de Biblioteca y en los resultados de Mi proyecto, **Cuota de la cuenta** reúne el consumo de las ejecuciones que se superpusieron en el mismo grupo de cuota. **Estimar reparto** muestra con ≈ cuánto le correspondería a cada ejecución según su equivalente API. Podés ocultarlo cuando quieras. Si hubo otra actividad local, faltan lecturas comparables o falta algún precio, ese reparto queda sin estimar. Para medir cada ejecución por separado, elegí **En serie** y evitá usar la misma cuenta durante la prueba.

En **Benchmarks → Resultados**, elegí **General** o una prueba en el selector. El ranking general compara la última corrida válida de cada configuración en tres pruebas de igual peso. Son Depuración de SQL, Recuperación de B+Tree y Reservas y despachos. **Completar** prepara solo las que faltan para que esa configuración entre al ranking. El ranking individual usa la última corrida comparable de la prueba elegida.

- **Costo y aciertos** o **Costo y calidad** aparece sobre la tabla, tanto en General como en cada prueba. Arriba y a la izquierda están los mejores puntajes con menor gasto. Los rombos marcan la frontera de Pareto. Podés cambiar entre equivalente API, tiempo, cuota semanal y cuota de 5 horas cuando corresponda. Para comparar cuotas, elegí una cuenta, plan y grupo. Las configuraciones de ese grupo sin medición siguen en la tabla.
- Seleccioná un punto o una fila para ver la diferencia con otra configuración. **Comparar ambos** abre esa pareja y **Ver corridas** lleva al historial del modelo seleccionado. Primero aparecen las corridas que justifican su puesto y luego sus intentos anteriores. **Usar configuración** recupera ese modelo, esfuerzo y conjunto de skills. **Todos los modelos** quita el filtro.
- **Comparar** permite elegir dos configuraciones e invertir la referencia. En el ranking general, **Ver pruebas** muestra las tres tareas con el mismo peso. En una prueba concreta, **Ver rondas** muestra la última tanda válida de cada configuración. La comparación resume todas sus rondas y usa las medianas de duración, cuota y equivalente API. El puesto sigue usando la última corrida válida. Si faltan lecturas se muestra una raya y solo se calcula la diferencia de cuota para la misma cuenta, plan y grupo.
- **Evolución de modelos** compara versiones de una familia con el mismo esfuerzo, sin skills. Elegí una versión anterior en el gráfico para ver cuánto cambió la más reciente en aciertos, cuota, duración o equivalente API. Podés hacerlo en el ranking general o en una prueba concreta.
- Desde una corrida podés revisar la evidencia y abrir su tanda. El informe reúne las pruebas por modelo y muestra el consumo total. El ranking general muestra promedios por prueba. [Cómo se calcula](MEASUREMENT_METHODOLOGY.md#ranking-general-y-por-tarea).
- **Repetir con cambios** prepara la selección, las rondas y el límite de una tanda terminada. Si falta un modelo o cambió el conjunto de skills, revisá la selección antes de ejecutar.
- **Mis proyectos** reúne las copias, sus pruebas y tus evaluaciones. Los proyectos, las capturas y los resultados importados quedan fuera del ranking personal.

### HARD-51 en Docker local

En **Benchmarks → Pruebas de biblioteca**, buscá HARD-51 o el nombre del repositorio y marcá uno o más casos. Para empezar, probá **NodeBB · Limpieza de imágenes de portada y perfil** con un modelo y una ronda. Cada combinación consume cuota por separado.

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

1. Ejecutá una tarea en **Benchmarks → Pruebas de biblioteca**. Para que los resultados se puedan comparar, usen la misma versión de QuotaLab, tarea, método, plan, grupo de cuota, versión de la herramienta, límite de tiempo y selección de skills. Pueden variar modelo y esfuerzo.
2. Entrá en **Benchmarks → Resultados → Comunidad → Preparar mi aporte**. Revisá las corridas compatibles de tus perfiles activos y elegí **Guardar archivo**. Por defecto se prepara una tarea con todas sus corridas aptas, incluso las fallidas con puntaje. Podés elegir otra o incluir todas si caben en el archivo. Vos decidís a quién enviárselo.
3. En la otra instalación, usá **Benchmarks → Resultados → Comunidad → Importar aporte**. Revisá cuántas corridas se agregarían y confirmá. En **Aportes recibidos** podés quitar las de una instalación. Reimportar el mismo archivo no suma repeticiones.
4. Elegí una tarea y, si hay varios grupos, las condiciones que querés comparar. **Incluir mis pruebas** incorpora tus resultados a la media. La línea **Yo** muestra tu puntaje para esa configuración. Desmarcá la opción para ver solo aportes recibidos.

El intercambio es local y voluntario. Los archivos no están firmados. El identificador seudónimo distingue instalaciones, no acredita personas. Los resultados previos sin protocolo, el Laboratorio y los JSON detallados de **Importar y exportar** quedan fuera de Comunidad. Revisá [qué se comparte](SECURITY.md) y [cómo se calcula la clasificación](MEASUREMENT_METHODOLOGY.md#comparación-entre-instalaciones).

## Laboratorio de proyectos

En **Benchmarks → Usar mi proyecto** podés elegir todos los modelos y esfuerzos que quieras. Las carpetas se identifican de A a Z y continúan con 27, 28 y así sucesivamente.

Las copias locales admiten proyectos y entregas sin topes fijos de cantidad de archivos, tamaño total ni tamaño por archivo. La vista previa de cambios puede abreviarse, pero la copia conserva los archivos completos. Si ejecutás varios modelos en paralelo, reservá espacio para sus carpetas temporales, el historial y las copias finales.

1. Elegí los modelos y marcá uno o más esfuerzos en cada tarjeta. Podés aplicar **Skills comunes**, ajustarlas por modelo o sumar una referencia sin skills. En **Rondas** indicá cuántas veces repetir cada configuración. Dos esfuerzos de un modelo y uno de otro, con cuatro rondas, generan doce ejecuciones. **Ver detalle** muestra las copias de cada ronda. Todas parten de la misma base.
2. Elegí la carpeta. **Archivos actuales** incluye trabajo sin confirmar. Si usás Git, también podés elegir **Último commit**. Podés empezar desde una carpeta vacía. Si solo contiene archivos excluidos, revisá el aviso antes de seguir.
3. Escribí la **Consigna compartida**. Editá por separado las reglas para todos los proyectos y las de esa carpeta. **Plantillas** permite administrar las instrucciones reutilizables. **Traer reglas** copia las que elijas desde una plantilla u otra carpeta. **Ver mensaje completo** muestra lo que recibirán los modelos, con las reglas primero y la consigna al final.
4. Indicá en la consigna o las reglas cómo compilar, qué pruebas usar y qué debería entregar cada modelo. Si querés puntuar las propuestas, agregá criterios privados. Cada modelo trabaja con la CLI local en su propia copia. **Mi proyecto** no requiere Docker.
5. En **Ver detalle** revisá el origen, el destino y las copias. **Tiempo por ejecución** conserva el valor de la ficha y empieza en **Ilimitado** si no elegiste otro. Podés elegir entre 30 segundos y 2 horas o cancelar la prueba. Al iniciar, **Conversación** muestra los mensajes públicos, las herramientas y los avisos de cada ejecución según lo que informe la CLI.

Para retomar una prueba, elegí **Guardar borrador** junto a la consigna. El nombre sale de la primera línea. Una vez guardada, **Borradores** permite volver a abrirla con las reglas actuales de su carpeta. Para cambiarle el nombre o guardar una copia, usá **Borradores → Guardar como…**.

La CLI local conserva los permisos que le otorgan el proveedor y tu sistema operativo. Revisá las [condiciones de aislamiento](SECURITY.md#laboratorio) antes de trabajar con proyectos sensibles.

### Revisar las entregas

1. En cada fila, **Abrir carpeta** lleva directamente a esa copia. **Conversación** permite volver a leer los mensajes de esa ejecución. Si activaste **Ocultar modelos y conversaciones hasta votar**, se revelan junto con las mediciones al guardar el voto.
2. En **Detalle** podés leer el informe y usar **Abrir terminal en esta copia**. Elegí los comandos y las dependencias del propio proyecto. La terminal se abre sin ejecutar la propuesta. Para una entrega de un único HTML, **Ver página** abre la copia en Edge con un perfil temporal.
3. **Comparar copias** muestra las entregas juntas. **Abrir copias** lleva a la carpeta común. Si todavía no se crearon, usá **Guardar copias**. Cada propuesta queda en una subcarpeta con su letra. Las pruebas de proyecto quedan en el historial, fuera del ranking automático.

**Equiv. API** usa los detalles de entrada, caché y salida disponibles para cada propuesta. Si la ejecución solo guardó el total de tokens, se muestra ese dato. El equivalente usa precios de referencia en USD y puede aparecer como un rango.

Podés elegir una propuesta, declarar un empate o guardar observaciones en **Tu evaluación**. El total de archivos de cada propuesta abre sus cambios completos frente a la base. Los criterios con pesos se activan por separado. Después de votar a ciegas también podés continuar desde una entrega, exportar un parche o crear un repositorio independiente con ramas `base` y `proposal`.

Al abrir un borrador antiguo o repetir una prueba, QuotaLab conserva la consigna y omite los comandos de preparación, las pruebas ocultas y los ajustes de contenedores. Los resultados anteriores siguen disponibles.

Consultá [cómo interpretar pruebas y tiempos](MEASUREMENT_METHODOLOGY.md#verificaciones-del-laboratorio) y [qué se guarda y se envía](SECURITY.md#laboratorio).

## Abrir en Windows

Para Windows 10 u 11, descargá el portable para [Windows x64](https://github.com/nahuel1506/ai-usage-app/releases/latest/download/QuotaLab-win-x64.exe). El ejecutable incluye .NET, Node.js y los colectores. Detecta los agentes instalados y muestra los que podés usar. Si instalás otro agente después, usá **Consultar uso** para detectarlo.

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

Compila el portable de Windows x64 en una carpeta temporal, valida su tamaño (límite 512 MiB del actualizador / 2 GiB de GitHub Releases), publica la [release en GitHub](https://github.com/nahuel1506/ai-usage-app/releases) con su SHA-256 y limpia los temporales. Agregá `-Local` para probar el ejecutable antes de publicarlo.

Las pruebas de interfaz requieren Windows y el SDK de .NET 10. Usan datos ficticios y no inician los agentes.

```powershell
node --test "poc/*.test.mjs"
python -B -m unittest discover -s poc -p "test_*.py" -v
dotnet run --project tests/QuotaLab.UiChecks -c Release
```

Para incluir las pruebas reales de contenedores, usá una imagen local de confianza `node:22-bookworm` y habilitá `QUOTALAB_TEST_DOCKER=1`. La comprobación opcional `QUOTALAB_TEST_PYTHON` recibe la ruta del intérprete para validar las huellas del catálogo desde WPF sin ejecutar modelos.

Para medir el rendimiento local, usá la misma máquina y la misma configuración Release en ambas versiones.

- `dotnet run --project tests/QuotaLab.UiChecks -c Release -- --profile` informa duración, CPU, bytes asignados y memoria del proceso al construir la ventana, visitar Benchmarks, volver a entrar y operar sobre períodos y prompts de Chats. Chats incluye 144 períodos y diez cambios de orden sobre 1.200 prompts. También mide la apertura del historial de una skill entre 6.000 prompts y la actualización del árbol de 12.000 chats con un proyecto abierto. Esas dos mediciones excluyen la preparación de los datos. Usa una carpeta temporal sin mostrar la ventana. El tiempo medido excluye la compilación, el dibujo inicial en pantalla y la conexión a cuentas. Compará las medianas de varias ejecuciones en procesos independientes.
- Con `QUOTALAB_PROFILE_CHECKS=1` las pruebas habituales también miden los pedidos a la vista previa, las consultas sobre 1.200 corridas, la lectura de un índice de 16.000 sesiones y el redibujado de tres proveedores con 500 muestras cada uno. Los tiempos son diagnósticos y no condicionan el resultado de las pruebas.

## Estructura del proyecto

- Los [adaptadores de proveedores](poc/providers/) leen las fuentes de cada agente. El [colector común](poc/shared/) coordina las lecturas y el [motor de análisis](poc/analytics/) calcula consumos y costos.
- La [aplicación de escritorio](desktop/) separa la lógica de negocio de las vistas WPF para poder probarla sin abrir la interfaz.
- Los [ejecutores de benchmarks](poc/benchmarks/) corren las pruebas en procesos independientes. Las definiciones de pruebas y las tarifas están en [config](config/).

Las [pruebas de arquitectura](poc/architecture.test.mjs) verifican qué módulos pueden depender entre sí. Para ejecutarlas por separado, usá `node --test poc/architecture.test.mjs`.

## Documentación técnica

- [Metodología de medición y precios API](MEASUREMENT_METHODOLOGY.md)
- [Seguridad y privacidad](SECURITY.md)
- [Guía CLI de colectores y pruebas](poc/README.md)
