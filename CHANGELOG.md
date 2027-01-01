## [1.45.57] - 2027-01-01

- Persiste referencias de ruta verificadas en los expedientes legacy y registra la corrección en auditoría y outbox.

## [1.45.56] - 2027-01-01

- Adopta etapas legacy con un POL canónico o un tramo único comprobado, conservando su identidad y responsabilidad.

## [1.45.55] - 2027-01-01

- Reevalúa todos los expedientes, compara la estructura del plan persistido y registra el resultado por expediente.

## [1.45.54] - 2027-01-01

- Reconcilia el checklist de una ruta directa en la misma transacción que sus etapas y conserva las comprobaciones completadas.

## [1.45.52] - 2026-12-31

- Normaliza el POD terrestre y aéreo desde el POE, conserva el POD registrado y reconcilia las etapas de las rutas directas.

## [1.45.51] - 2026-12-31

- Conserva el flag productivo del motor de rutas si API y worker coinciden y el manifiesto acredita la reconciliación aprobada.

## [1.45.50] - 2026-12-31

- Conserva el objeto de itinerarios verificados al preparar los checkpoints de producción.

## [1.45.48] - 2026-12-31

- Proyecta el corredor FOB regional verificado con dos HUB, Destino y tránsito transversal cuando la QUO clasifica la operación como tránsito doméstico.
- Comprueba el artefacto productivo exacto y los tres casos críticos antes de activar su imagen.

## [1.45.47] - 2026-12-31

- Aísla rutas CIF con recepción y continuidad sin confirmar aunque un servicio operativo haya inferido Origen.

## [1.45.46] - 2026-12-31

- Aísla recepciones CIF con alcance pendiente, conserva el historial y verifica la evidencia de auditoría de expedientes terminales.
- Incluye los planes candidatos de los expedientes críticos en el diagnóstico productivo cifrado.

## [1.45.45] - 2026-12-31

- Impide materializar el Destino en el POE cuando existe un POD transfronterizo y falta confirmar el alcance posterior.
- Prepara la reconciliación productiva explícita, por lotes y con respaldo y diagnóstico comprobados.
- Genera HUB, Destino y seguimiento transversal para el corredor FOB/LCL desde la apertura, incluso con flete contratado.
- Conserva las etapas de ubicación conocida mientras se verifica el itinerario y procesa la reconciliación por lotes.

## [1.45.44] - 2026-12-31

- Corrige la identidad de carga documental, aplica el catálogo al versionado y añade recuperación histórica auditable.

## [1.45.43] - 2026-12-31

- Autoriza la lectura de la referencia financiera de QUO con el nuevo permiso o los permisos anteriores, sujeto al acceso al trámite.

## [1.45.42] - 2026-12-31

- Habilita en el preflight de staging la migración aditiva del versionado documental.

## [1.45.41] - 2026-12-31

- Asigna versiones documentales por tipo y ámbito de forma atómica, con trazabilidad de los registros históricos.

## [1.45.40] - 2026-12-31

- Registra familias y versiones explícitas, reutiliza asociaciones de Storage y conserva la auditoría al retirar documentos.

## [1.45.39] - 2026-12-31

- Conserva las medidas y condiciones aceptadas, activa el seguimiento CIF externo de forma transversal, valida el WHS cuando corresponde y diagnostica el plan de expedientes históricos.

## [1.45.38] - 2026-12-30

- Autoriza la consulta financiera por IDTRA y resuelve la vinculación vigente de la QUO.

## [1.45.37] - 2026-12-30

- Rectifica el POL después del zarpe y recupera la secuencia multi-HUB con el itinerario verificado.

## [1.45.36] - 2026-12-30

- Permite guardar planificación de Origen con advertencias de ruta y conserva la ejecución al recuperar el destino regional.

## [1.45.35] - 2026-12-30

- Concilia evidencia LCL de solicitudes activas en la misma solicitud y conserva las decisiones comerciales.

## [1.45.34] - 2026-12-30

- Recupera confirmaciones pendientes QUO–IDTRA por expediente y preserva el snapshot comercial y el progreso.

## [1.45.33] - 2026-12-29

- Valida y concilia vínculos individuales con identidad CRM canónica y conserva los expedientes manuales.

## [1.45.32] - 2026-12-29

- Cubre regresiones PostgreSQL de vínculos individuales múltiples, conciliación y conservación de Booking listo.

## [1.45.31] - 2026-12-29

- Gestiona la prioridad por rol, serializa su escritura y la proyecta en el dashboard y la cola de Aperturas.

## [1.45.30] - 2026-12-29

- Aplica la urgencia a expedientes accesibles por navegación, con permiso explícito y auditoría.

## [1.45.29] - 2026-12-29

- Vincula y desvincula expedientes existentes por separado, y concilia referencias exactas de Pricing.

## [1.45.28] - 2026-12-29

- Persiste y reconcilia el checklist operativo con los datos actuales de cada etapa y furgón. Registra el motivo de las actividades terrestres pendientes.

## [1.45.27] - 2026-12-29

- Distingue fallos de autorización, comunicación, timeout y contrato del resolver de ubicaciones al evaluar Aperturas.

## [1.45.26] - 2026-12-29

- Resuelve la modalidad operativa al validar los campos de Origen, incluido el aeropuerto opcional del catálogo.
- Usa los totales de las líneas de mercancías y conserva los valores históricos de expedientes sin detalle.

## [1.45.25] - 2026-12-29

- Resuelve ubicaciones verificadas antes de asignar el equipo receptor y generar el plan de apertura, con diagnóstico para referencias faltantes o ambiguas.

## [1.45.24] - 2026-12-29

- Calcula los totales FTL/FCL por las mercancías de cada equipo y conserva las mediciones históricas para conciliación.
- Proyecta la carga operativa en checklist, Carta Porte y BL mediante los contratos y permisos vigentes.

## [1.45.23] - 2026-12-29

- Ejecuta la recuperación puntual de IDTRA13121 mediante el reconciliador existente con el motor global desactivado.

## [1.45.22] - 2026-12-29

- Proyecta las etapas operativas por instancia y permite reconciliar el expediente regional reportado con diagnóstico previo y conservación de identidad.

## [1.45.21] - 2026-12-29

- Resuelve la etapa propietaria de Origen para planificación y mercancías, y recupera planes regionales directos con auditoría y outbox.

## [1.45.20] - 2026-12-29

- Valida responsables secuenciales y comprueba que Tránsito transversal no reciba transferencias.

## [1.45.19] - 2026-12-29

- Separa Origen, Tránsito transversal y Destino en rutas regionales directas FTL y LTL. Añade recuperación por trámite.

## [1.45.18] - 2026-12-29

- Autoriza Status Cliente por acceso al trámite y conserva auditoría, concurrencia y Outbox.

## [1.45.17] - 2026-12-29

- Guarda el detalle físico de contenedores y furgones de forma progresiva, con mediciones por equipo e identidad persistente.
- Recupera el checklist terrestre de Origen y sincroniza las actividades aplicables y sus evidencias.

## [1.45.16] - 2026-12-29

- Conserva todas las etapas verificadas al aprobar y recupera instancias faltantes con control de concurrencia, auditoría y Outbox.
- Proyecta Tránsito transversal en corredores verificados de Panamá y conserva las transferencias entre los responsables secuenciales.

## [1.45.15] - 2026-12-29

- Identifica al operativo puntual en el equipo Regional de la empresa y verifica que su asignación se haya persistido.

## [1.45.14] - 2026-12-29

- Ejecuta la asignación puntual al operativo Regional identificado por Auth y verificado contra el equipo de origen.

## [1.45.13] - 2026-12-29

- Aplica la prioridad de Origen Regional y recupera los propietarios de expedientes terrestres activos y legacy durante el despliegue.

## [1.45.12] - 2026-12-28

- Completa la cobertura regional de exportaciones terrestres de Costa Rica y preserva las etapas futuras durante la recuperación.

## [1.45.11] - 2026-12-28

- Aplica la cobertura operativa por etapa y reconcilia responsables en planes activos y expedientes legacy.

## [1.45.10] - 2026-12-28

- Permite transferir Aperturas al receptor verificado con la ubicación del servicio o el tramo posterior al POE pendientes de revisión.

## [1.45.9] - 2026-12-28

- Completa la revisión final del checklist al aprobar Aperturas, en la misma transacción que registra la transferencia.

## [1.45.8] - 2026-12-28

- Corrige la evaluación de Aperturas para ubicaciones verificadas y referencias opcionales, resuelve el corredor FOB LCL por Panamá y conserva la respuesta idempotente después de transferir.

## [1.45.7] - 2026-12-28

- Restablece la revisión manual de Aperturas, valida las acciones sobre la etapa real y recupera las asociaciones verificables del checklist sin aprobar expedientes.

## [1.45.6] - 2026-12-28

- Unifica la disponibilidad y la aprobación de Aperturas, resuelve su equipo receptor desde la ruta y recupera planes pendientes verificables sin aprobar expedientes.

## [1.45.5] - 2026-12-28

- Resuelve el corredor operativo FOB FCL vía Panamá y recupera planes bloqueados antes de la aprobación.

## [1.45.3] - 2026-12-28

- Reevalúa recepción, reserva y cutoffs aéreos con hechos operativos. Simplifica la verificación documental y retira el peso cobrable del checklist.

## [1.45.4] - 2026-12-28

- Restaura la revisión y transferencia de Aperturas, su checklist y la recuperación de expedientes activos.

## [1.45.2] - 2026-12-28

- Reconcilia el volumen LCL de solicitudes comerciales activas con la carga confirmada y publica la evidencia de la misma solicitud.

## [1.45.1] - 2026-12-28

- Registra la migración de solicitantes en el preflight de staging y verifica su aplicación.

## [1.45.0] - 2026-12-28

- Registra al usuario autenticado, su equipo y la fecha de envío en cada solicitud comercial. Recupera la identidad histórica verificable.

## [1.44.12] - 2026-12-28

- Alinea la versión de ensamblado y archivo con la versión publicada de Operations.

## [1.44.11] - 2026-12-28

- Recalcula medidas cobrables y publica etapas y tramos planificados en el resumen operativo.

## [1.44.9] - 2026-12-27

- Concilia la aceptación comercial aunque Redis entregue primero una decisión posterior de Pricing.

## [1.44.8] - 2026-12-27

- Planifica el destino local desde la llegada marítima y excluye del borrador los conceptos ya conciliados.

## [1.44.7] - 2026-12-27

- Recupera Destino Costa Rica y concilia costos de la revisión aceptada usando la evidencia del expediente.

## [1.44.6] - 2026-12-27

- Concilia decisiones por campo vigente y conserva la evidencia de los envíos comerciales.

## [1.44.5] - 2026-12-27

- Concilia y transmite pesos por equipo, y recupera la solicitud de IDTRA12971 mediante una actualización versionada.

## [1.44.4] - 2026-12-27

- Compara el sobrepeso por contenedor y agrega el borrador comercial a la solicitud activa mediante revisiones.

## [1.44.3] - 2026-12-27

- Alinea el bloqueo del borrador con las solicitudes activas de la QUO y sincroniza el envío explícito mediante la proyección comercial.

## [1.44.2] - 2026-12-27

- Identifica el rubro validado o asignado en la invalidación durable de costos. Verifica la asignación, la validación en cero y el borrador comercial por API.

## [1.44.1] - 2026-12-27

- Registra la migración aditiva de recuperación comercial en la lista aprobada del preflight de staging.

## [1.44.0] - 2026-12-27

- Acumula las diferencias desde los registros operativos y publica una revisión comercial únicamente por envío explícito. Concilia revisiones con cambios posteriores pendientes.

## [1.43.24] - 2026-12-27

- Persiste asignaciones por rubro e IDTRA y reconoce al equipo de Destino cuando la ruta física termina en puerto.

## [1.43.23] - 2026-12-27

- Valida y concilia líneas comerciales asignadas individualmente mediante Operations:CostOwnership:Idtra:{opción QUO}:{ID del rubro}. El valor es el IDTRA vinculado que asume la línea completa.

## [1.43.22] - 2026-12-27

- Desacopla los servicios de la asignación de costos, reconoce IDTRA históricos equivalentes y preserva las validaciones vigentes.

## [1.43.21] - 2026-12-27

- Resuelve la responsabilidad de costos con la categoría comercial, conserva las validaciones vigentes y publica invalidaciones acotadas de costos.

## [1.43.20] - 2026-12-27

- Desacopla el registro de equipo de la replanificación y restaura la validación comercial por asignación vigente.

## [1.43.19] - 2026-12-27

- Serializa las escrituras de Destino antes de consultar sus versiones, registra cambios de checklist por instancia y corrige la atribución de costos.

## [1.43.18] - 2026-12-27

- Proyecta las actividades operativas de Destino y de cada HUB desde sus evidencias. Resuelve costos locales con la ruta y la ubicación verificadas.

## [1.43.17] - 2026-12-27

- Identifica POL, POE, HUB y POD en el plan de instancias operativas.

## [1.43.16] - 2026-12-27

- Guarda y recupera el proveedor informado al registrar diferencias de costo.

## [1.43.15] - 2026-12-27

- Recupera cotejos históricos cuando coinciden la línea, el importe y la asignación comercial.

## [1.43.14] - 2026-12-26

- Mantiene un estado comercial coherente, protege la conciliación de eventos tardíos y retira el checklist de transferencia anterior.

## [1.43.13] - 2026-12-26

- Concilia diferencias de la solicitud asociada a la revisión aceptada y separa la edición de recolecta de la actualización de ruta.

## [1.43.12] - 2026-12-26

- Concilia solicitudes por evidencia de su propia revisión, registra recolecta EXW y reutiliza evidencia operativa para transferencias.

## [1.43.11] - 2026-12-26

- Reconcilia revisiones aceptadas de forma idempotente y conserva la referencia vigente y el historial.

## [1.43.9] - 2026-12-26

## [1.43.10] - 2026-12-26

- Usa la referencia comercial vigente, concilia costos totales y crea solicitudes independientes para cambios posteriores.

- Relaciona los cargos aceptados con los registros operativos y cierra la revisión comercial sin alterar el flujo del trámite.

## [1.43.8] - 2026-12-26

- Distingue mediciones informativas de discrepancias tarifarias y concilia decisiones con los valores vigentes.

## [1.43.7] - 2026-12-26

- Valida decisiones contra los valores vigentes y la referencia comercial de la solicitud cuando cambió la revisión vinculada.

## [1.43.6] - 2026-12-26

- Concilia decisiones por valores equivalentes y actualiza la revisión de la QUO vinculada al IDTRA existente.

## [1.43.5] - 2026-12-26

- Actualiza la revisión comercial del IDTRA existente con una aceptación de Pricing y archiva el snapshot anterior.

## [1.43.4] - 2026-12-26

- Registra la revocación de diferencias autorizadas y las devoluciones. Vincula la recolecta verificada con su solicitud comercial activa.

## [1.43.3] - 2026-12-26

- Procesa decisiones de discrepancia por valores exactos y concilia la revisión comercial aceptada con el IDTRA vigente.

## [1.43.2] - 2026-12-25

- Admite la validación individual sin cambio de tarifa con conciliación auditada de Operations.

## [1.43.0] - 2026-12-25

- Valida costos exigibles por etapa y tramo en traspasos y cierre, con responsabilidad y autorizaciones vigentes.

## [1.42.0] - 2026-12-25

- Concilia la revisión aceptada con el IDTRA vigente, preserva autorizaciones por valor y registra las diferencias que quedan pendientes.

## [1.41.0] - 2026-12-25

- Consolida cambios operativos y correcciones de Pricing en la solicitud vinculada, con versionado y auditoría por campo.

## [1.40.0] - 2026-12-25

- Valida costos individuales por etapa y tramo, conserva trazabilidad y concilia los cambios aceptados por Pricing.

## [1.39.0] - 2026-12-25

- Recalcula etapas, equipos y checklists de rutas dinámicas al modificar hechos operativos o aprobar servicios, con historial y notificaciones.

## [1.38.0] - 2026-12-25

- Distingue peso y volumen físicos y cobrables en datos de carga y conciliación, con valores manuales auditados.

## [1.37.0] - 2026-12-25

- Concilia discrepancias por campo contra el IDTRA vigente y conserva las validaciones, atribución e historial comercial.

## [1.36.15] - 2026-12-25

- Verifica en staging el operativo efectivo del relevo a Panamá y registra los motivos de las correcciones omitidas.

## [1.36.14] - 2026-12-25

- Diagnostica todo el inventario en modo de solo lectura antes de aplicar correcciones de rutas, checklists y asignaciones por versión.
- Verifica auditoría, Outbox e invariantes de staging y conserva los expedientes que requieren revisión autorizada.

## [1.36.13] - 2026-12-25

- Expone la etapa y revisión del espacio operativo, junto con los permisos, operativos elegibles y bloqueos de transferencia.

## [1.36.12] - 2026-12-25

- Mantiene los permisos de ejecución por etapa activa y persiste el relevo a Finanzas junto al cierre operativo.
- Comparte ETD y ETA con el responsable del tramo y publica las invalidaciones de realtime después de confirmar Inbox y checklists.

## [1.36.11] - 2026-12-25

- Comparte la resolución de rutas entre aperturas, vista previa y aprobación. Conserva los tramos verificados y la cobertura configurada por modalidad y país.
- Registra la causa de la asignación pendiente y permite transferir aperturas manuales validadas sin cotización vinculada.

## [1.36.10] - 2026-12-25

- Asigna revisores y materializa checklists en la creación automática. Activa las rutas preparadas al validar la apertura o completar una apertura manual.
- Comparte la proyección de responsabilidad entre listado, panel y expediente. Persiste los relevos y la asignación receptora en una transacción.

## [1.36.9] - 2026-12-25

- Reusa el relevo efectivo de itinerarios Panamá y Costa Rica al adoptar etapas antiguas. Conserva el vínculo original de los tramos y la identidad de las etapas terminadas.
- Resuelve códigos históricos de Incoterm en Config y reconoce el tramo regional directo con puntos comerciales verificados.

## [1.36.8] - 2026-12-25

- Resuelve referencias históricas con códigos y etiquetas normalizadas inequívocas de Config. Unifica la conciliación autenticada y de staging y conserva etapas futuras con identidad física verificada.
- Envía roles de ubicación en el formato requerido por Config durante Aperturas y verifica la segunda pasada después de las publicaciones.

## [1.36.7] - 2026-12-25

- Reconcilia expedientes históricos con evidencia comercial anterior al contrato v1 y conserva la identidad de las etapas con progreso compatible.
- Prepara el corredor CIF con recepción en destino y mantiene la activación sujeta a Aperturas.

## [1.36.6] - 2026-12-25

- Concilia equipos, operativos y rutas de todos los expedientes activos con el motor. Conserva el historial, protege el progreso y emite una matriz verificable en staging.

## [1.36.5] - 2026-12-25

- La ruta operativa comparte identidad, versión y recursos con las etapas del expediente. Tránsito, Origen, HUB y Destino usan sus recursos autorizados y la recuperación registra los casos que requieren revisión.

## [1.36.4] - 2026-12-24

- Persiste el plan operativo desde Aperturas y recalcula el alcance al aprobar. Conserva asignaciones y etapas ejecutadas durante la revisión.
- Cubre la persistencia de Tránsito, HUB Panamá y Destino Costa Rica en una apertura CIF FCL con flete externo.

## [1.36.3] - 2026-12-24

- Unifica el despacho y el relevo operativo con el plan de ruta, la elegibilidad y la carga laboral. Agrega recuperación auditada de asignaciones automáticas incompatibles sin actividad y diagnóstico en staging.

## [1.36.2] - 2026-12-24

- Aperturas manuales y automáticas usan el mismo plan operativo. CIF/CFR separa seguimiento y contratación. Persiste los responsables y el checklist de las etapas aplicables.

## [1.36.1] - 2026-12-24 (PATCH; Fase 5)

- Habilitación opt-in exclusivamente staging, allowlist de la migración aditiva de ejecución, diagnóstico PostgreSQL de solo lectura y regresión que verifica preservación de etapas y asignaciones históricas. No se habilita el piloto relacional ni se reescriben snapshots.

## [1.36.0] - 2026-12-24 (MINOR; candidato Fase 3)

- Persistencia aditiva y ciclo de ejecución dinámico opt-in; apertura, revisión de modificaciones, responsable por instancia, checklist, transferencia auditada y conciliación comercial. No migración de expedientes históricos ni despliegue.

## [1.35.0] - 2026-12-24 (MINOR; candidato Fase 2)

- Plan de itinerario dinámico de solo lectura: tramos verificados, múltiples HUB explícitos, asignación de equipos por empresa, matriz regional, identidad estable y vista previa autorizada. Sin activación ni persistencia del flujo.

## [1.34.0] - 2026-12-24 (MINOR; candidato Fase 1)

- Motor puro de alcance operativo basado en el snapshot comercial; identifica etapas aplicables, límites, cobertura y datos pendientes de revisión. No activa el flujo ni modifica expedientes.

## [1.33.0] - 2026-12-24 (DHOLE 7.34.0; candidato incompleto)

- Estado transversal Validación de gerencia en todas las etapas y modalidades; solicitud/resolución autorizadas, revisión independiente por instancia, evidencias, auditoría, outbox y filtro ACL sin sobrescribir avances logísticos o financieros.
- Catálogo de filtro oficial por responsabilidad y selección de la etapa del equipo consultado sin depender de los estados observados en la página.
- Diagnóstico paginado de solo lectura, restringido a administración operativa, para clasificar códigos históricos y detectar ambigüedades sin mutación de expedientes.

- Introduce el catálogo de 33 estados operativos y matriz declarativa por modalidad, conservando las opciones y automatizaciones vigentes de Origen. Expone metadatos de estados oficiales observados en los resultados autorizados del filtro existente.
- Persiste el avance por alcance Destino/HUB en el JSON operativo existente, proyecta datos de tramos reales en el listado y agrega una dimensión financiera nullable independiente con registro autorizado de evidencias y liquidación por doble aprobación. Incluye migración aditiva y pruebas.
- Pendientes: diagnóstico histórico real, cobertura integral de todas las transiciones y modalidades, validaciones autenticadas y CI/staging. No integrar ni desplegar hasta completar el alcance.

## [1.32.4] - 2026-12-24

- DHOLE 7.33.4: usa exclusivamente la regla activa de origen comodín única para históricos automáticos validados con país de origen ausente y destino conocido, sin inventar geografía ni usuarios.

## [1.32.3] - 2026-12-24

- DHOLE 7.33.3: recupera Origen validado histórico con evidencia persistida, respeta reglas específicas, diagnostica bloqueos de elegibilidad y exige comprobar los cuatro IDTRA en producción.

## [1.32.2] - 2026-12-24

- DHOLE 7.33.2: recuperación de responsabilidad operativa histórica, conservación de responsables válidos y evidencia PostgreSQL antes/después.

## [1.32.1] - 2026-12-24

- Reconcilia Origen automático validado aunque el expediente ya esté activo. Recupera el equipo faltante desde la asignación efectiva, conserva asignaciones y progreso, y reintenta únicamente equipos y miembros elegibles. Incluye diagnóstico de solo lectura y pruebas PostgreSQL.

## [1.32.0] - 2026-12-24

- Amplía el filtro de trámites en PostgreSQL con contenedores y furgones, GCF, MBL/MAWB, PO y Booking. Conserva los permisos de expediente, etapa y documento y la paginación existente.

## [1.31.2] - 2026-12-24

- Valida y guarda el identificador SRM de las aerolíneas en el expediente y en cada tramo aéreo.

## [1.31.1] - 2026-12-24

- Autoriza en el preflight de staging la migración aditiva de urgencia por su ID exacto y verifica la columna y su registro de migración después del arranque.

## [1.31.0] - 2026-12-24

- Ordena los trámites autorizados por urgencia, bloque y fecha operativa antes de paginar. Registra la prioridad independiente, audita cada cambio y publica la actualización del expediente.

## [1.30.0] - 2026-12-24 (MINOR; DHOLE 7.31.0 WIP)

- Retire the twenty generated checklist rule codes from rule generation, scoped projections and summary counts, preserving historical task rows and operational facts.
- Prevent direct collaboration mutation of retired rows; add policy regression tests.
- Enforce resource-level ACL for stages, scoped tasks, destination data and itinerary legs. Add private stage notes and attachment authorization on the existing data model; preserve historical notes without reassignment.
- Expose authorized stage note access and safe route summary. Add PostgreSQL regressions for cross-case, cross-company and cross-stage denial.
- Candidate remains gated on complete operational parity, CI and staging; no schema migration.

## [1.29.1] - 2026-12-23 (PATCH P0; candidato)

- Corrige la regresión de promoción 7.29.9/7.30.0 que exigía dimensiones en master, elimina la condición del checklist aéreo, conserva volumen manual con dimensiones ausentes o parciales y separa el formulario de mercancías de la tabla DH. Caso ENTREPISO: 2 bultos, 2368 KG, 10.35 CBM. CI y reproducción autenticada pendientes; sin Pricing, Dynamics, F10 ni migración relacional.

## [1.29.0] - 2026-12-23 (MINOR; candidato)

- Incorpora ETD inicial y ETA final al listado de trámites, con filtros inclusivos combinables, ordenamiento servidor y paginación PostgreSQL. Reutiliza componentes DH y la actualización realtime existente. Sin cambios de permisos, Pricing, Dynamics, F10 ni migración relacional.

## [1.28.7] - 2026-12-23 (PATCH P0; candidato)

- Confirma la reserva QUO ↔ IDTRA en ambos servicios, reintentos idempotentes y diagnóstico específico de conflictos. Caso real QUO-00000-001025 / IDTRA13107 pendiente de validación autenticada. Sin Dynamics, F10 ni migración relacional.

## [1.28.6] - 2026-12-23 (PATCH P0; candidato)

- Dimensiones de mercancías opcionales e independientes del volumen manual; cálculo automático solo con medidas y unidad completas. Conserva permisos, auditoría y realtime. CI y staging pendientes; sin Dynamics, F10 ni migración relacional.

## [1.28.5] - 2026-12-23 (PATCH P0; candidato)

- Corrige búsqueda y reserva QUO ↔ IDTRA AIR/AirConsol, conserva LCL marítimo, evita aceptación con búsqueda pendiente. CI y validación real pendientes; sin Dynamics, F10 ni migración relacional.

## [1.28.4] - 2026-12-23 (candidato P0)

- Recuperación individual de Air-LCL automático, persistencia AIR, metadatos de ruta y reconciliación del checklist. Requiere CI, staging y verificación individual de IDTRA999.13066; excluye Dynamics, F10 y migración relacional.

## [1.28.3] - 2026-12-23 (PATCH P0)

- Aviso de arribo opcional, no bloqueante; revisión de Origen coherente con la confirmación registrada y reparación idempotente del checklist. Regresión de transferencia sin aviso, sin alterar permisos ni historial. CI y staging obligatorios.

## [1.28.2] - 2026-12-23 (candidato P0, CI/staging pendientes)

- Corrige la clasificación de cotizaciones Air-LCL: QUO-00000-001013 / IDTRA999.13066. Conserva el snapshot y exige evidencia independiente para LCL histórico; sin reparación masiva, Dynamics ni F10.

## [1.28.1] - 2026-12-23 (borrador, no integrar)

- Seguimiento manual compatible con evidencia auditada; propiedad de entrega nacional final y transferencia sin esperar el tramo terrestre de Destino; códigos de bloqueo explícitos. Validación CI/staging pendiente.

## [1.28.0] - 2026-12-23 (candidato CI/staging)

- Base de transporte de consolidados LCL/LTL: entidad y revisión operacional independientes del calendario Pricing, ETA, buque, viaje, booking, equipos con marchamo e identidad estable. Migración aditiva específica y validaciones de selección de equipo por tramo. Añade asignaciones persistentes por caso y tramo y contrato GET/PUT de transporte con revisión optimista, permisos, auditoría e invalidación Outbox. Añade comandos de asignación, sincronización a casos, Booking Listo, protección de campos heredados y regresiones; integra los cambios de planificación HUB de 1.27.4. Promoción condicionada al CI y staging verificados.

## [1.27.5] - 2026-12-23 (candidato)

- ETD/ETA de planificación como fechas de calendario, sin hora ni zona horaria en UI; sincronización bidireccional Origen POL/POE e itinerario, estimaciones independientes por tramo HUB y proyección compartida de Destino. Conserva fechas reales, ACL, historial y calendario oficial; sin migraciones, Dynamics ni F10.

## [1.27.4] - 2026-12-23 (candidato)

- Corrige planificación de itinerarios y HUBs para operativos asignados de Origen, Tránsito y Destino, preparación sin checklist, asociación de consolidados por tramo, proyección de servicios operativos y tabla de carga sin superposición. Conserva ejecución por propietario, controles de compañía y auditoría/realtime. Sin migraciones, Dynamics ni F10. CI y validación autenticada pendientes.

## [1.27.3] - 2026-12-23 (candidato)

- Avanza a BOOKING_READY al guardar un número de booking válido en Origen, sin exigir fechas ni Shipping Order; conserva estados superiores, validaciones documentales, auditoría y Outbox transaccionales.

## [1.27.2] - 2026-12-23 (borrador, no integrar)

- Separa navegación de Origen/Tránsito de la mera lectura del expediente. Verifica responsabilidad por etapa en consultas protegidas de Origen; preserva roles globales autorizados. Añade regresión PostgreSQL pendiente de CI. No modifica esquema ni Dynamics. Release coordinado 7.28.2 pendiente de completar.
- Habilita planificación de la ruta compartida mediante scope explícito y asignación activa; mantiene autorización de movimientos reales por tramo. Resuelve POE histórico mediante catálogo si falta país persistido. Reconcilia checklist tras guardar estimaciones en la misma transacción.
- Permite rectificar planes HUB no ejecutados y no vinculados conservando IDs; actualiza estimaciones compartidas con ACL explícita y recalcula checklist según evidencia persistida y propietario regional.

## [1.27.1] - 2026-12-22 (candidato)

- PATCH del release 7.28.0: permite exclusivamente la migración aditiva de asociación HUB en staging, bloquea cualquier otra pendiente, verifica FK/columnas y ejecuta diagnóstico de solo lectura IDTRA13110.

## [1.27.0] - 2026-12-22 (borrador, no integrar)

- Protege las mutaciones de planificación de Origen después del traspaso, añade resumen autorizado de tramos de Tránsito y clasificación diagnóstica de rutas HUB estándar. Pendientes rectificación auditada, generación/persistencia de asociaciones por tramo, ejecución HUB y validaciones.
- Valida la secuencia de nuevos itinerarios FCL/LCL/LTL, persiste el consolidado de cada tramo con FK y referencia histórica, aplica permisos por etapa y revisiones optimistas, audita y emite evento. Protege también la asociación de Origen al expediente después del traspaso. Prueba de integración de asociación aprobada.
- Rectificación POL documentada por Jefe Operaciones/SuperAdmin, mismo país y terminal verificados, conserva actuals y referencias, activa conciliación comercial. Transferencia regional encadenada por arribo real y servicio aprobado, cierra únicamente la etapa propietaria y activa la siguiente. CI pendiente del nuevo candidato.

## [1.26.5] - 2026-12-22 (candidato)

- Corrige la presencia de QUO confirmadas (ACCEPTED y LINKED), múltiples asociaciones vigentes, búsqueda y reconciliación realtime del listado. Sin migraciones, cambios comerciales, permisos, Dynamics ni F10. CI y staging pendientes.

## [1.26.4] - 2026-12-22 (candidato)

- Filtros de trámites por Status operativo vigente, operativo responsable y vínculo QUO vigente. Respeta el alcance autorizado, la paginación y reconciliación realtime. CI y staging pendientes.

## [1.26.3] - 2026-12-22 (candidato exclusivo staging)

- Normaliza los campos históricos de Aperturas observados en 109 expedientes de staging: servicios y selecciones ordenadas, referencias compartidas, campos de cuenta y cronograma, documentos de soporte y condiciones unitarias de equipo. Conserva tipos, presencia, orden y duplicados; las formas no reconocidas siguen bloqueando conciliación. JSONB y fuentes operativas intactas.

## [1.26.2] - 2026-12-22 (staging exclusivamente)

- Migración directa con conexiones adicionales permitidas sin terminarlas; pg_dump y hashes comparten snapshot exportado, y la transacción comprueba ese respaldo bajo bloqueos de escrituras antes de migrar. Si la fuente cambia, se detiene sin alterar los JSONB.

## [1.26.1] - 2026-12-22 (staging exclusivamente)

- Compatibilidad directa con PostgreSQL 16 y 17 (DholeSystem staging declara 17); verifica versión real, identidad y respaldo antes de EF. Pruebas en ambas versiones. No cambia PostgreSQL, Dynamics ni producción.

## [1.26.0] - 2026-12-22 (piloto, no promover)

- Preparación de persistencia relacional de mercancías: esquema aditivo, proyección transaccional deshabilitada por defecto, backfill manual y conciliación exacta; JSONB permanece como fuente de verdad. CI, restauración histórica y coordinación pendientes.

- Incremento Aperturas/Origen: proyección tipada de encabezado, rutas, participantes, facturas, equipos y puntos; preserva representaciones históricas y marca fragmentos pendientes de normalizar. No activar ni promover.

- Incremento Tránsito: observaciones, revisión de Origen y llegada/ETA legadas en tablas tipadas por etapa, conciliación exacta y cuarentena; pruebas de carrera entre backfill y escritor, y consistencia de representación numérica de Aperturas. Sin activación.

- Incremento Destino, itinerarios y pesos: proyecciones por alcance y por tramo, campos comunes, unidades, impuestos, perfil configurable y pesos ordenados; proyección deshabilitada, backfill explícito y conciliación. Sin activación.

- Incremento borradores editables: HBL, documentos terrestres, líneas y revisión OCR, metadata del borrador manual con residual explícito. Mantiene evidencia original e identidades.

- Piloto de lectura EF Core de mercancías con flag deshabilitado, comparación exacta y retorno a fuente legada ante discrepancia. Adaptador preparatorio de Aperturas.

- Proyección tipada de evidencia de discrepancias comerciales; 34 modelos EF de consulta, lectura tipada de mercancías con paridad exacta, y gate de integridad de copia restaurada. Sin activación.

## [1.25.0] - 2026-12-22 (candidato)

- Ampliación documental coordinada: contacto Shipper, formatos protegidos sin visor y comentarios por archivo y versión. CI y staging pendientes.

## [1.24.5] - 2026-12-22 (candidato)

- Normaliza la modalidad aérea al perfil operativo AIR, persiste transporte explícito, resuelve países de todas las modalidades por identidad de catálogo y mantiene el snapshot comercial inmutable.
- Regresión PostgreSQL de apertura aérea EXW, pool USA sin operativo y checklist; diagnóstico SQL exclusivamente de lectura. No promover hasta CI y staging.

## [1.24.4] - 2026-12-22 (hotfix de alcance reducido)

- Diagnóstico SQL de solo lectura, sin modificar expedientes.
- Pendiente la conciliación autenticada y confirmación integral de reservas preaceptación.

## [1.24.3] - 2026-12-22 (candidato)

- Consulta global de resumen: read + read-all autorizan exclusivamente detalle, workspace y pestañas; mantiene ACL de empresa y scopes separados para costos, documentación, edición y acciones. CI, staging y validación autenticada pendientes.

## [1.24.2] - 2026-12-22 (candidato)

- Permiso explícito read-all para consultar todos los trámites de la empresa sin membresía operativa; conserva autorización de escritura y añade regresión PostgreSQL.

## [1.24.1] - 2026-12-22 (candidato)

- Permiso específico para confirmar salida y zarpe, validación por responsabilidad operativa y empresa; bloqueo de QUO temporalmente configurable con recuperación idempotente. CI y staging pendientes.

## [1.24.0] - 2026-12-22 (candidato, no promover)

- Candidato parcial: referencias de factura conservadas, registro explícito de versiones de imágenes y facturas, eliminación lógica de referencias de Aperturas con exclusión de QUO.
- Validación integral y CI pendientes.

## [1.23.5] - 2026-12-21 (candidato)

- Edición autónoma por scope: itinerarios Operations de la propia empresa y fechas del calendario global Pricing, sin dependencia de rol, equipo, IDTRA, etapa o ETD. Crear/vincular/ver expedientes conserva sus controles. Concurrencia, auditoría y Outbox sin cambios.
- Regresiones HTTP PostgreSQL para calendario global sin IDTRA, compartido, histórico y límites empresariales de itinerarios propios. CI y evidencia autenticada pendientes.

## [1.23.4] - 2026-12-21 (candidato)

- Validar la credencial exclusiva de itinerarios procedente del entorno canónico antes del despliegue, sin cambios de permisos de usuario ni contrato funcional.
- CI y staging pendientes.

## [1.23.3] - 2026-12-21 (candidato)

- Itinerarios: autorización por acción, ruta, empresa y relación con expediente; contrato de fechas interno, rechazo de calendarios compartidos entre empresas, auditoría y concurrencia.
- CI y staging pendientes; sin validación autenticada de producción por autorización expresa.

## [1.23.2] - 2026-12-21 (candidato)

- Corrección de capacidades granulares de itinerarios por acción, empresa y equipo responsable de ruta; preserva DH, GCF, Pricing y Outbox. CI, staging y autorización efectiva pendientes.

## [1.23.1] - 2026-12-21 (candidato)

- Guardado de Aperturas separado de aprobación; actualización parcial de Destino común y perfil por tramo; seguimiento ordinario de Tránsito sin exigir evidencia ajena al avance. 
- Validar dependencias de volumen y valor cuando cambian, no recalcular equipos ni revalidar transportista terrestre al editar participantes ajenos a esos datos.

## [1.23.0] - 2026-12-21 (candidato)

- Modificación atómica de cuenta y división CRM de expedientes, permisos separados, comprobación CRM, auditoría, revisión comercial y evento realtime.

## [1.22.3] - 2026-12-20

- Corregir HTTP 500 al interpretar respuesta CABYS por código (array), normalizar contrato y mantener validación de catálogos; peso neto opcional para confirmar.

## [1.22.2] - 2026-12-20

- Persistir conjuntamente equipos físicos, mercancías y estado de Origen; conservar identidad y metadatos históricos, validar totales y reconciliar checklist con carga confirmada.

## [1.22.1] - 2026-12-20

- Candidato de corrección: edición operativa inline y registros secundarios en borrador compartido; persistencia de mercancías coordinada y permisos por etapa. Validación integral pendiente.

## [1.22.0] - 2026-12-20

- Fase 4: contratos y agregaciones documentales, snapshots de preparación inmutables, autorización e historial con huella de cambios; emisión definitiva deshabilitada sin plantilla aprobada.
- Fase 3: discrepancias por modalidad con evidencia de carga independiente, dimensiones y estibabilidad por unidad, y límites de peso cotizados.
- Modelo de mercancías, cálculos, permisos, auditoría y migración aditiva.
- Fase 2: confirmación persistida, invalidación al modificar líneas y proyección de permisos de edición/confirmación.

## [1.21.4] - 2026-12-19

- Corrección del registro y versionado documental, historial, eliminación lógica y requisitos sin aprobación. Release candidato; CI y staging pendientes.

## [1.21.3] - 2026-12-19 (Dhole 7.21.4)

- Reconciliar propietarios Regional de destinos previstos incorrectamente asignados, sin iniciar etapas ni perder checklist; recuperar asignaciones con equipo u operador obsoleto.
- Regresión PostgreSQL para FTL/LTL, Belice, Panamá, nacional y marítimo.

## [1.21.2] - 2026-12-19

- Evidencia documental recibida sustituye aprobación interna en checklist, transición y documentos de soporte; conserva requisitos de tipo, alcance, exclusión de archivos retirados/rechazados y auditoría histórica.

## [1.21.1] - 2026-12-19 (Dhole 7.21.2)

- Habilita la recuperación idempotente de destino como valor predeterminado (con opt-out explícito); aísla errores por expediente.
- Proyecta actividades previstas del destino final antes de asignación sin conceder acceso a evidencia, IDs de tareas ni escritura.

## [1.20.0] — 2026-12-19 (Dhole 7.20.0)

## [1.21.0] - 2026-12-19
- Planificación y checklist de Destino desde la apertura; consulta futura de solo lectura, recuperación idempotente y reutilización de la timeline operativa.

- Canonical workbook document catalog with stable existing codes and compatibility variants.
- Case-wide versioned/unlimited documents, per-version storage ownership, upload identity, removal with audit and current-valid version fallback.
- Authorized Master links across cases and independent child relationships, shared operational document numbers, protected file access checks.
- Documentary checklist current facts and cross-stage evidence with outbox case invalidation.
- Idempotent documentary comments and safe reverse synchronization of unambiguous operational transport references.

## [1.19.3] - 2026-12-19

- Origen único para todos los equipos; Cutoffs por modalidad, herencia de itinerarios y registro manual con zona horaria. Candidato, CI y staging pendientes.

## [1.19.2] - 2026-12-19

- Expose optional confirmed case notification details via existing authenticated internal binding endpoint; preserve default Dynamics contract.

## [1.19.1] - 2026-12-19

- Hotfix coordinado: migración del número de tracking conserva registros cancelados y restaura su protección; prueba de regresión PostgreSQL.

## [1.19.0] - 2026-12-19

- Número de tracking IDTRA compartido entre Origen y USA, guardado manual, permisos y realtime; consulta transversal. Candidato, validaciones remotas pendientes.

## [1.18.0] - 2026-12-18

## [1.18.1] - 2026-12-18

- Correct international Central American FTL/LTL regional operational ownership; preserve Panama and other routes.


- Cancelación terminal de expedientes IDTRA, release coordinado 7.17.0.

## [1.17.0] - 2026-12-18

- Selección automática del responsable al editar equipos, usando capacidad y elegibilidad; conservar asignaciones vigentes y la decisión manual de equipo frente a reconciliación de ruta.
- Preservar historial, auditoría, transacción y Outbox.
- Candidato: CI y staging pendientes.

## [1.16.0] - 2026-12-18

- Add versioned instruction editing and audited soft deletion, case-wide operational visibility, permission checks and existing collaboration Outbox events.
- Candidate: mandatory CI and staging validation pending.

## [1.15.9] - 2026-12-18

- Decouple global case read/edit authorization from membership and assignment; preserve tenant, action, workflow and audit rules.
- Candidate: CI and staging pending; production not authorized.

## [1.15.8] - 2026-12-18

- Multiple customer selection and independent creation/update date ranges, server-side filtering and stable sorting.
- Candidate: mandatory CI and staging pending; production not authorized.

## [1.15.7] - 2026-12-18

- Filter authorized cases by inclusive Costa Rican creation dates before paging, add stable server-side creation sorting and an additive date index.
- Candidate: CI and staging pending; production not authorized.

## [1.15.6] - 2026-12-18

- Verify the persisted Status Cliente audit clock and transactional collaboration invalidation; retain the existing versioned PUT and permissions.
- Candidate: CI, staging and production authorization pending.

## [1.15.5] - 2026-12-18

- Recover inactive-executive quarantine entries once per event and preserve institutional commercial identity separately from acceptance actor.
- Candidate 7.13.8: CI and staging pending.

## [1.15.4] - 2026-12-18

- Retire invalid Origin/Transit coverage, repair active legacy Origin assignments through the durable pool, and preserve historical assignment records. Guard leadership from automatic assignments.
- Candidate only: CI and staging verification pending.

## [1.15.3] - 2026-12-17

- Extend confirmed route edits to authorized current-stage users and leadership without mutating closed Origin work. Add audited supporting team assignments, explicit active-stage responsible replacement, and read-only edit context.
- Revalidate draft itinerary anchors and future arrival targets against Config while preserving actual legs, and route material commercial changes to the existing Pricing discrepancy workflow.
- Candidate only: CI and staging verification pending.

## [1.15.2] - 2026-12-17

- Verify operational route countries against selected catalog records, recalculate Origin ownership and pending destination stages, preserve historical assignments, support validated equipment plans and explicit authorized Origin responsibility overrides.
- Preserve physical and itinerary integrity constraints; route updates and reassignment remain auditable and realtime through existing transactional Outbox.
- Candidate only: CI and staging verification pending.

## [1.15.1] - 2026-12-17

- Preserve committed IDTRA and monotonic allocation; recover missing links from matching immutable acceptance evidence and never rekey on replay.
- Recover trusted quarantine events for transient CRM failures atomically, retain retry backoff and surface sanitized CRM failure codes.
- Recognize framework and legacy realtime envelopes and route Pricing review events to their dedicated group.
- Provision dedicated CRM acceptance credentials under the deployment lease; candidate CI and staging pending.

## [1.15.0] - 2026-12-17

- Derive the existing detail updatedAtUtc from persisted case and related audit clocks, without changing case versions, inventing historical dates or mutating data on read.
- Candidate only; CI, authenticated staging and promotion pending.
- Reconciled with current 7.12.5 develop and master trees; earlier hotfixes preserved.

## [1.14.5] - 2026-12-17

- Prefer dedicated acceptance projection credential while retaining bounded pending recovery, quarantine and live binding reconciliation.
- Candidate only: fresh CI, authenticated staging and production recovery evidence pending.

## [1.14.4] - 2026-12-17

- Add private credential-scoped authoritative binding resolution and bounded transactional outbox replay, preserving operational IDs.
- Reconciled with the existing 7.12.3 CRM/Pricing Inbox release in both target branches; fresh CI and real staging evidence pending. Do not merge or deploy.

## [1.14.3] - 2026-12-17

- Restore missing documentary stages in authorized historical recovery without changing primary workflow; expose documentary dashboard projection and read-only reconciliation scan.
- Classify CRM failures, back off pending messages, quarantine before ACK, provide controlled replay, add opt-in historical unassigned land origin recovery and Redis integration gate.
- Resolve missing accepted land route countries by exact active Config catalog IDs; preserve existing country values and test metadata and role verification.
- Incomplete candidate only; no merge, staging or production validation yet.

## [1.14.2] - 2026-12-17

- Candidate (incomplete): transversal dashboard predicate, documentary stage and checklist at opening, protected document ownership, team-filter parity and verified Central American Origin coverage. Intermediate CR workflow and staging acceptance pending.

## [1.14.1] - 2026-12-17

- Add targeted historical binding replay with dry-run default and no new Dynamics enqueue.
- Candidate only: CI, real payload, authenticated staging, reconciliation and production authorization pending.

## [1.14.0] - 2026-12-17

- Enable assigned operators to create internal notes, remove the collaboration note length cap and retain team-owned history across stages; preserve legacy Origin and attachment ACLs.
- Candidate only; CI, previous release readiness, staging and production approval pending.

## [1.13.4] - 2026-12-17

- Draft: add opt-in confirmed-only QUO–IDTRA discovery to the existing scoped Pricing candidate route, excluding pending/replaced links and blocking in-flight changes; preserve multiple confirmed cases.
- Incomplete: wire the confirmation contract into Pricing and Dynamics; do not integrate or deploy.

## [1.13.3] - 2026-12-17

- Normalize IDTRA lookup and archive replaced/unlinked relationships with transactional outbox/inbox; retain case data and prior commercial snapshots.
- Candidate: .NET build, CI, authenticated staging and production pending.

## [1.13.2] - 2026-12-17

- Transversal documentary ACL, scoped workspace and checklist; audit-based regional Origin pool recovery and route coverage.
- Candidate; CI and staging validation pending.

## [1.13.1] - 2026-12-17

- Reserve a replacement separately while retaining the previous reservation; release the old pending link only after authenticated Pricing confirmation. Preserve existing cases, sequence and accepted commercial snapshots.
- Candidate: CI and authenticated staging validation pending; no production changes.

## [1.13.0] - 2026-12-17

- Persist customer status and immutable audit revisions; extend existing manual checklist commands, stage gate and collaboration outbox events with assignee, due date and blocking flag.
- Candidate; compilation, CI and staging validation pending.

## [1.12.1] - 2026-12-16

- Prevent acceptance reservation from adding a second IDTRA to the same already linked quote option.

## [1.12.0] - 2026-12-16

- Serialize existing-IDTRA reservation with acceptance on the QUO option key and reuse a matching pending manual case even if acceptance arrives first. Add PostgreSQL regression coverage for unchanged sequence. CI pending.
- Candidate: tenant-scoped IDTRA search, role-gated quote linking, exact compatible historical manual case reuse and authorization regression test. Pre-acceptance reservation and unlink/replace pending. CI and staging pending.

## [1.11.8] - 2026-12-16

- Preserve administrator navigation, prepare real documentary checklist stages independently of itinerary, allow administrator completion of persisted documentary tasks, support explicit protected document replacement and audited logical removal with retained history; exclude withdrawn documents from current evidence. CI and authenticated staging pending.

## [1.11.7] - 2026-12-16

- Allow case-authorized documentary uploads in active and aperture-review states without changing workflow assignments. CI and staging pending.

## [1.11.6] - 2026-12-16

- Permit deferred opening data and PO reference; gate handoff on accepted commercial evidence; version prealert documents and allow authorized active teams to prepare documentation; enable protected documents in production. CI and staging pending.

## [1.11.5] - 2026-12-16

- Recover missing, identity-verified historical QUO document references without mutating the accepted snapshot, IDTRA, ACL or existing documents; include them in the existing workspace projection and publish transactional realtime invalidation. CI and staging pending.

## [1.11.4] - 2026-12-16

- Recover the specifically authorized invalid IDTRA13073 only after matching historical reconciliation audit, QUO-00000-000722, free tail and predecessor; retain ordinary monotonic configuration and audit the one-time repair. CI and staging pending.

## [1.11.3] - 2026-12-16

- Enable production checklist reconciliation and allow the active, assigned automatic-opening reviewer to complete authorized checklist tasks.

## [1.11.2] - 2026-12-16

- Reconcile a single verified historical IDTRA with an unstarted automatic opening under the same QUO, preserving case UUID, relations, audit and realtime. Never overwrite an occupied IDTRA or reduce the global sequence. CI and staging pending.

## [1.11.1] - 2026-12-15

- Align component and native build metadata with coordinated Dhole 7.9.5 recovery; preserve existing application behavior and require CI/staging before production promotion.

## [1.11.0] - 2026-12-15

- Persist EXW and THC/D selections and manual THC/D amount in the existing HBL draft, recover separate QUO sales and verified Panama–Costa Rica multimodal road freight, and render charge rows without altering the pinned template.

## [1.10.9] - 2026-12-15

- Support explicit, authorized recovery of the existing legacy EXW review through the canonical comparison command, with exact case and version checks, no duplicate work item, transactional outbox and full structured evidence. Preserve long descriptions in structured rows and normalize legacy service-code comparison.

## [1.10.8] - 2026-12-15

- Persist FCL package type per physical container, preserve legacy edits, and print the type under each HBL package count without changing the template.

## [1.10.7] - 2026-12-15

- Resolve historical Incoterm catalog identities through Config for Operations comparison, EXW recovery and accepted revision reconciliation; preserve original snapshots and lease identity. Add regression for FOB to EXW with pickup and cargo changes.

## [1.10.6] - 2026-12-15

- Recover case-authorized HBL freight from the exact accepted QUO; preserve commercial handoff 7.8.9.

## [1.10.5] - 2026-12-15

- Compare legacy pickup addresses from the accepted inland-service snapshot rather than misclassifying an unchanged address as a new one when recovering EXW requests. Preserve exact historical identity and existing guards.

## [1.10.4] - 2026-12-15

- Fix FCL per-container package counts and goods descriptions, retaining legacy unallocated totals until confirmed.
- Format HBL numbers with decimal comma and grouped thousands; use accepted QUO freight sale subtotals in a single verified currency.

## [1.10.3] - 2026-12-15

- Recover original persisted historical operational discrepancy evidence and exact accepted revision through existing messaging; preserve identity and verified EXW pickup. Full request lifecycle parity remains outside this patch.

## [1.10.2] - 2026-12-15

- Own HBL drafts use case IDTRA and active GCF, PO/invoice, POL/POE/POD, fixed agency and CY-SD terms, Incoterm payment, individual equipment and printed cargo totals. Official issuance remains disabled.

## [1.10.1] - 2026-12-15

- Validate the exact accepted quotation identity for modification requests submitted through the shared Pricing endpoint, under the existing case authorization, snapshot, fingerprint, transactional outbox and amendment checks. Compare explicit single-line LCL/LTL dimensions and existing single delivery address against accepted snapshot. Coordinated CI and staging pending.

## [1.10.0] - 2026-12-15

- Own maritime HBL draft: protected data projection, versioned document-owned inputs, audited saving and original-layout Word/PDF rendering. Official issuance remains disabled.

## [1.9.3] - 2026-12-15

- Allow explicit cost-only requests with a scope-bound fingerprint, preserved confirmed costs, and versioned amendment of the same scoped request. Coordinated CI and authenticated staging acceptance pending.

## [1.9.2] - 2026-12-15

- Cache public LibreOffice/font runtime layer across hosted builds, refresh weekly and verify exact image tags plus PDF renderer in PR CI. Preserve verified staging/production image artifacts and deploy gates. CI/staging pending.

## [1.9.1] - 2026-12-15

- Publish the derived preferred Pricing step for cost-only and mixed commercial requests, retaining immutable evidence and idempotent replay. Coordinated candidate; CI and authenticated staging pending.

## [1.9.0] - 2026-12-15

- Register multiple catalog service proposals atomically using the existing QUO endpoint. Preserve the single-service contract, stable per-service retry keys, consolidated commercial review and one realtime update per transaction.

## [1.8.1] - 2026-12-15

- Fix PostgreSQL service source constraint rejecting QUOTE_PROPOSAL. Preserve accepted QUO and legacy service types, enforce proposal retry identity with a dedicated unique index, and exercise real migrated PostgreSQL persistence, duplicate rejection and invalid source rejection.

## [1.8.0] - 2026-12-15

- Persist catalog service proposals independently of the accepted QUO; include them in consolidated review fingerprints and verify exact service identity against the accepted revision before reconciliation. Retry canonical review events by stable correlation ID instead of JSON substring searches. Coordinated CI and staging validation required.

## [1.7.8] - 2026-12-15

- Preserve exact changed catalog identities, registered additional charge source identity and confirmed cost line IDs in immutable commercial handoff evidence; retain v1 fingerprints and verify source identity on reconciliation. Coordinated candidate 7.5.11; CI and staging required.

## [1.7.7] - 2026-12-14

- Candidate: route verified new EXW pickup changes through the canonical commercial discrepancy review, preserving service and alert identity; reconcile only with the accepted commercial revision and verified pickup cost. Add idempotent recovery of the original pending EXW service request on authorized Pricing claim, using the verified current comparison and preserved request ID. Coordinated CI and staging validation pending. Do not merge independently.

## [1.7.6] - 2026-12-14

- Start authorized destination stages explicitly or on successful progress save. Preserve assigned-stage ACL, optimistic versions, checklist completion gates, audit and outbox. CI and staging pending.
- Restore optional Costa Rica DUA anticipado/redestino and local customs references; Panama outbound DMC, DUCA-T/F and reexport certificate references with approved stage-owned documents and verified outbound road applicability. No new mandatory customs gates.

## [1.7.5] - 2026-12-14

- Pin the previously validated Ubuntu 24.04 runner for road PDF QA, reuse APT package downloads, and bound preparation, rendering and total CI duration. Retain every PDF layout, font and decimal assertion; no runtime or authorization change. CI and staging pending.

## [1.7.4] - 2026-12-14

- Use a canonical operational responsibility projection for case list, dashboard and workspace; parallel Documentation no longer supersedes active or queued cargo handoffs. Preserve workflow and assignment state. CI and staging pending.

## [1.7.3] - 2026-12-14

- Preserve accepted snapshot catalog identifiers in operational summaries.

## [1.7.2] - 2026-12-14

- Configure the itinerary feature flag on the Operations worker as well as the API. Panama historical handoff recovery requires both flags; validate both in CI and on running containers. Preserve the reported-case staging acceptance gate, audit, idempotency and existing production feature settings. Ecosystem 7.4.2; CI and staging pending.

## [1.7.1] - 2026-12-14

- Distinguish verified Panama arrival from actual Transit closure and receiver state; recover incomplete historical handoffs transactionally, preserve authorized assignments and checklist facts, add PostgreSQL regressions and staging acceptance for the reported case. Preserve 1.7.0 additional catalog cost changes. Ecosystem 7.4.1; CI and staging pending.

## [1.7.0] - 2026-12-14

- Preserve catalog identity and charge category on additional operational charges; retain historical compatibility. Ecosystem 7.4.0; CI and staging pending.

## [1.6.1] - 2026-12-14

- Distinguish persisted administrative handoff from physical Panama arrival. Allow authorized retry of the existing transactional handoff on verified arrival; preserve concurrent commercial workflow, scopes, audit, outbox and assignments. Add policy regression. Ecosystem 7.3.1; CI and staging pending.

## [1.6.0] - 2026-12-14

- Persist FCL/FTL unit weights and volumes and derive complete totals; validate EXW collection locations and catalog service inside origin planning, with audited service review and outbox. Permit stage-authorized transit freight checks and additional costs, preserving cost allocation and the original accepted quote. CI and authenticated staging pending; ecosystem 7.3.0. No production authorization.

## [1.5.1] - 2026-12-14

- Close maritime Transit automatically at verified Panama entry arrival; keep the assigned Panama stage active for the final road leg, allow its scoped tracking and estimates, queue final destination on actual arrival, recover historical cases transactionally, and preserve unrelated checklist evidence. Ecosystem 7.1.1; CI and staging pending.

## [1.5.0] - 2026-12-14

- Register independent additional cost lines against the exact operational cost reference, with stage and scope guards, versioned audit/outbox, idempotent identity, structured Pricing evidence and fail-closed saved-revision reconciliation. Preserve existing pickup and accepted quotation. Ecosystem 7.1.0; CI and authenticated staging pending.

## [1.4.12] - 2026-12-14
- Validate completed transit legs using ordered actual dates, ignore cancelled legs and retain estimate requirements for unfinished legs; accept recorded arrival as the historical date basis for destination arrival notice.

## [1.4.11] - 2026-12-14

- Opt-in atomic preservation of valid destination progress when checklist validation is blocked; authoritative pending checks, reconciliation and existing outbox. Hide unconfirmed documentary release timestamp. Preserve concurrently integrated actual-confirmation fixes; ecosystem 7.0.42, CI and staging pending.

## [1.4.10] - 2026-12-14

- Align actual leg confirmation capability with scope, assigned stage, origin completion and prior-leg prerequisites; return actionable codes for invalid chronology. Preserve audit, outbox, idempotency and version checks. Ecosystem 7.0.40; CI/staging pending.

## [1.4.9] - 2026-12-14

- Read road document party addresses from the authorized CRM projection; preserve legacy rolling-deploy fallback and use legal names.
- Coordinated ecosystem 7.0.37; CI and staging pending; no production authorization.

## [1.4.8] - 2026-12-14

- Validate persisted case-level ETD/ETA and tracking independently of connection planning; preserve leg-specific validation and arrival guards. Recover historical route identities through Config using persisted anchors and audit canonical substitutions without rewriting the commercial route.

## [1.4.7] - 2026-12-14

- Restore worker workflow configuration parity with the API, enforce CI/runtime checks, and capture read-only staging acceptance evidence for the reported unassigned case. Preserve 1.4.6 transit checklist changes, existing feature opt-in, tenant isolation, permissions and outbox. Staging acceptance pending.

## [1.4.6] - 2026-12-14

- Reconcile transit checklist against persisted Origin departure, verified itinerary estimates and arrival notice; reserve destination handoff completion for the actual transaction. Inherit actual first-leg departure from completed Origin when catalog anchors match. Preserve realtime outbox and granular authorization. CI and staging pending.

## [1.4.5] - 2026-12-14

- Recover standard Documentation, Finance and Destination pools when older tenants have a unique active catalog team but no department assignment rule. Preserve all existing rules, company isolation, assigned-team constraints, recipient authorization, durable retries and realtime events. Add PostgreSQL regressions. CI and authenticated staging pending.

## [1.4.4] - 2026-12-14

- Resolve Origin assignment using effective shipment modality for multimodal and consolidated air cases. Preserve company isolation and authorized pool selection. Staging validation pending.

## [1.4.3] - 2026-12-14

- Report functional readiness from the existing durable Operations Outbox and Redis Inbox cycles, including retained retries, failed entries and successful idle scans. Preserve transaction, recovery and acknowledgement semantics. CI/staging pending.

## [1.4.2] - 2026-12-13

- Allow bounded 128 KiB total request headers for granular-scope JWTs in HTTP/1 and HTTP/2 without relaxing signature, scope, lifetime or rate-limit checks. CI and staging pending.

## [1.4.1] - 2026-12-13

- Reconcile master production exact-image hosted build, checksum and retry verification, deployment SLO and host lease protections with current Operations granular scopes, later business workflows and staging verification. Preserve both histories; coordinated CI and staging pending.

## [1.4.0] - 2026-12-13 (candidate batch 67)

- Require independent scopes for delegated document upload/read authorization. Keep every resource-specific predicate for stage, private notes, inventory and finance receipts, feature flags, forwarded bearer and status semantics unchanged. Coordinated Storage/Auth rollout required.

## [1.3.0] - 2026-12-13 (candidate batch 66)

- Require 19 independent transit tracking, itinerary, consolidation and workflow scopes. Retain company, stage, team, country, checklist, optimistic concurrency and existing outbox rules. Coordinated Auth, UI and staging validation required.

## [1.2.0] - 2026-12-13 (candidate batch 62)

- Add 22 action-specific gates to collaboration, documents, terrestrial drafts/OCR, manifest and customer notification endpoints. Preserve case/company/team/stage ACL, idempotency, row versions, audit and outbox. Retain shared Storage owner access callbacks until coordinated consumer audit.

## [1.1.0] - 2026-12-13 (candidate batch 56)

- Require 20 independent endpoint scopes; retain case, department, company, owner and commercial restrictions.

## [1.0.0] - 2026-12-12 (partial candidate; not deployable)

- MAJOR, batch 37: require the dedicated Operations route inventory machine capability and exact source/target claims, rejecting legacy, wildcard-only, conflicting subject, session and impersonation credentials. Coordinate Gateway rollout; preserve business REST, case and stage ACLs, persistence and realtime contracts.

## [0.89.0] - 2026-12-12 (staging candidate)

- Preserve a uniquely routed Documentation, Finance or Destination team even when its eligible operator is unavailable; keep active progress on recovery and preserve tenant boundaries and existing rules.
- Recover pending/active workflow stages with a durable queue receipt and missing active assignment without receipt starvation. Add audited, idempotent supervisor alerts using the existing Outbox and realtime invalidations; reconcile receiving checklists transactionally.
- Add server-authoritative organization classification and atomic, tenant-scoped membership batch across explicitly selected active responsibilities; validate Auth and retain existing roles/capacity, with durable permission invalidation.
- Add the case-authorized, pre-pagination unassigned filter and department projection; exclude planned arrival and dual-validator opening stages.
- Regression coverage for missing eligible members, retries, tenant isolation and recovery. Current-head CI and authenticated staging pending. No production authorization.

## [0.88.0] - 2026-12-12 (staging candidate)

- Add dedicated Costa Rica regional partial stage, scoped membership and service applicability; retain local Costa Rica import/delivery/warehouse/tax ownership and Panama isolation. Verify the catalog and scope boundaries.

- Add stage-scoped regional coordination, transport reservation, warehouse quantities and transfer references for GT, SV, HN, NI, CO and CW, with evidence-derived REG checks and existing versioned destination persistence.
- Add regional export and pickup, border evidence, multimodal references, tax requests and separate financial confirmation, independent inventory ledger, reconciliation, and durable realtime invalidations.
- Pending: full QA of current head and staging. Financial confirmation records evidence in Operations; no external accounting synchronization is asserted. No production authorization.

## [0.87.0] - 2026-12-12 (staging candidate)

- Add Panama stage-scoped port, local transfer reference and connection evidence, and applicable PAN-01/02/06/07/09/10/11 checks using current facts and existing versioned destination saves. Preserve Costa Rica and shared rules.
- Add scoped TI, DMC, Zona Libre, traspasos and operational settlement, approved document references, catalog validation, explicit applicability when not derivable, and local export stage support. Financial approval remains independent. CI and authenticated staging pending.

## [0.86.0] - 2026-12-11 (staging candidate)

- Add Costa Rica scoped warehouse receipt, deconsolidation evidence, DUA label, local coordination, and evidence-driven CRC-01–07. Preserve country authorization, existing DES rules and outbox. CRC-08 adds an explicitly prepared, permission-scoped local export stage without fabricated arrival.

- CRC-08: local maritime and air export coordination, dates and recorded handoff independent of international arrival; receipt differences calculated against known shipment package counts.

## [0.85.0] - 2026-12-11 (staging candidate)

- Add authorized stage/leg common Destination records, additive PostgreSQL persistence, versioned progressive saves, scoped catalog/document references, and existing approved profile fields.
- Reconcile applicable DES-01–12 from current facts, verify documentary release and evidence, compute calendar free days per equipment, validate direct final stages and explicit-leg handoff, retain audit and existing realtime outbox.
- Add regression coverage for scope, date and free-day calculations, rejected evidence, applicable checklist and direct operations. Authenticated staging pending; no production authorization.

## [0.84.2] - 2026-12-11 (staging candidate)

- PATCH: keep authorized Transit history readable after the owning Origin or maritime Transit stage completes; preserve current case access, active team membership and existing write guards. Direct road/air ownership, real-arrival handoff, REST and realtime contracts unchanged.
- Add PostgreSQL regression checks for released assignments, administrators, tenant isolation, revoked team access and completed-stage write denial. CI and authenticated staging pending.

## [0.84.1] - 2026-12-11 (staging candidate)

- Restore independent Transit tab for direct road and air, using existing Origin assignment and scopes, not a second team or stage. Read-only before actual departure; existing tracking commands afterward. Maritime ownership unchanged.
- Reuse DH components, checklist and history. Keep the concurrent Pricing 3.43.1 changes. CI and authenticated staging pending; no production authorization.

## [0.84.0] - 2026-12-11 (staging candidate)

- Direct ROAD/AIR movements without explicit legs stay with the responsible Origin team through real arrival; no Transit pool assignment or Transit checklist. Preserve maritime behavior and manual scopes.
- Transactionally repair active historical misrouted direct cases, retain their observations and audit, release Transit assignments and recover the standard company-scoped Origin pool; never invent arrival or resolve conflicting histories by overwriting.
- Scope-authorized direct tracking through the existing API, queue destination after verified actual arrival and applicable Origin checklist; publish realtime changes. Notify ETA/ETD changes by leg.
- Internal maritime arrival-notice reminder from persisted ETA at 15 calendar days, idempotent by case/leg/date/recipient. This is not an external notice or proof of delivery.
- Full per-leg ownership/consolidation association, carrier adapter ingestion, exceptional Origin correction and external prealert/arrival notice issuance remain outside this candidate. CI and authenticated staging pending.

## [0.83.0] - 2026-12-11 (scoped staging candidate; staging validation pending)

- Include canonical linked consolidation identity in maritime Origin review fingerprint, preserving previous fingerprints when no linked identity exists; add regression test.
- Maritime-only workflow routing, migration, exceptional correction, arrival notices and carrier tracking remain outstanding; excluded from this release; no production deployment.

## [0.82.0] - 2026-12-11 (staging candidate; ETA/status and Origin review scope)

- Allow routine maritime tracking with optional location and observations; keep incident evidence requirements and existing version, audit and Outbox protections.
- Queue internal schedule-change notifications for persisted Origin ETD and maritime Transit ETA revisions (direct and itinerary legs), addressed to the assigned operational users and executive via transactional Outbox; delivery is not yet validated.
- Persist a fingerprint, reviewer, timestamp and reason for Origin review within existing Transit tracking data; changes to the canonical route, equipment or shipment references invalidate the review.
- Synchronize the maritime Origin review checklist from the persisted review fingerprint, invalidate stale evidence and block manual completion or destination handoff without current review. Routine maritime tracking no longer requires fictitious location or details for automatic checklist evidence.
- New maritime-only routing, exceptional correction workflow, external Track & Trace and 15-day arrival notices are excluded from this release and remain pending.

## [0.81.8] - 2026-12-11 (candidate)

- PATCH: print weights, freight, insurance and totals with a comma, at most two decimals, no trailing zeros and no grouping; round only at render time. Retain the 0.81.7 font and alignment fixes, original templates and operational precision. CI and staging validation pending.

## [0.81.7] - 2026-12-11 (candidate)

- PATCH: one Calibri-compatible font family throughout generated road documents; explicit matching sizes, emphasis and alignment for cargo rows, freight/insurance/total, and manifest totals. Preserve pinned template geometry and legal content. Add DOCX field regression and rendered-PDF font checks. CI and authenticated staging pending.

## [0.81.6] - 2026-12-11

- PATCH: print full Spanish country names without changing operational ISO codes. Keep physical loading, unloading and final delivery locations as independent manual draft fields; map final delivery to manifest only. Preserve template styles, draft ACL, optimistic concurrency, outbox and grouped manifest common-value semantics.

## [0.81.5] - 2026-12-11

- PATCH: preserve original DOCX run/paragraph styles, labels, spacing, tabs and table/page geometry; remove hard-coded Arial/size/alignment overrides, retain legal wording and use metric-compatible Office font families for PDF conversion. Add structural regression checks for both pinned templates; authenticated visual acceptance pending.

## [0.81.4] - 2026-12-11

- PATCH: resolve authorized CRM participants, fiscal identifiers and unambiguous addresses in the same server projection used for Word/PDF and the draft UI; prefer canonical Origin fields, use saved draft date, normalize generated value typography and numeric alignment while retaining pinned templates. Regression tests added; visual and staging acceptance pending.

## [0.81.3] - 2026-12-11

- PATCH: bundle sanitized, fingerprint-pinned Carta Porte and manifest DOCX forms; remove missing host-template and manual review flag dependency for previews. Preserve original first-page layout and ACL, render drafts clearly marked, validate Word binding and container PDF conversion. Official issuance and authenticated staging validation remain pending.

## [0.81.2] - 2026-12-11 (draft candidate; not for merge)

- PATCH: distinguish unreviewed and missing road templates, and retryable PDF renderer failures from draft conflicts; check pinned template fingerprints and renderer inside staging API after deployment. Template provisioning and authenticated download validation remain blocked.

## [0.81.1] - 2026-12-11 (draft candidate; not for merge)

- PATCH: authorized, version-bound Word and PDF previews for own carta porte and individual, master and country manifests. Separates preview and issuance readiness; uses real GCF hierarchy, complete access-checked snapshots, pinned reviewed original templates mounted read-only, bounded PDF conversion, and controlled errors. Adds regression tests and protected provisioning instructions. Original files, visual and authenticated staging acceptance, official immutable issuance and latest CI remain pending.

## [0.81.0] - 2026-12-11
- MINOR: versioned Transit execution, persisted tracking observations, direct and final-leg physical arrival, checklist-gated destination handoff and audit/outbox.

## [0.80.1] - 2026-12-10
- Add persisted Transit tracking, evidence, conditional events and direct legacy arrival/handoff with versioning, audit and outbox. Enable itinerary workflow explicitly in staging only.
- Fix Transit tab editability for active, authorized assigned stages in both navigation contracts; preserve explicit read/update scopes and stage ACL.

## [0.80.0] - 2026-12-10 (staging candidate)

- MINOR: expose actual transit duration and signed arrival deviation against the persisted plan in the existing authorized itinerary projection. Missing dates stay unknown; no new state transitions, persistence or checklist rules. New connection/incidence workflows, tracking integrations and SLA are outside this delivery.

## [0.79.3] - 2026-12-10

- PATCH: road FTL/LTL initial driver, vehicle and customs plan fields are canonical Origin data, not editable document copies. Preserve historical print-only evidence on unrelated saves. Shares a minimal operational CP draft reference and proposes authorized, unambiguous QUO sale subtotals. Official issuance remains disabled.

## [0.79.2] - 2026-12-10

- PATCH: project canonical road-document fields from persisted case and prevent duplicate draft overrides; preserve source ownership and multi-equipment seal information. Official issuance remains disabled.

## [0.79.1] - 2026-12-10

- PATCH: road-document draft and OCR preparation use an authorized real document-owning stage when Documentation is only planned; preserve actual active documentation stage ownership and tenant boundaries. Verify road-document schema on deploy. Official issuance remains disabled.

## [0.79.0] - 2026-12-10 (candidate; issuance blocked)

- MINOR: protected case-scoped OCR for current invoice, packing list and loading order, reusing DataExtraction. Source hash verification, source-backed field and row proposals, manual review and version checks; audited draft persistence. Official DOCX/PDF issuance and staging validation remain pending.

## [0.78.1] - 2026-12-10 (candidate; issuance blocked)

- PATCH: enforce transport and shipment applicability for case road documents and full-consolidation preparation. Correct the original manifest template identity and field coordinates for MANIFIESTO DE CARGA 13018.docx. Official issuance, visual and integration validation remain blocked.

## [0.78.0] - 2026-12-10 (draft, not for deployment)

- MINOR: terrestrial document validation, protected draft PostgreSQL aggregate, approved evidence, authenticated REST, audit/outbox, and complete-consolidation manifest preparation. Original DOCX binder remains draft-only; PDF/layout, Storage/Pricing/SRM, official issuance and CI/staging are pending. Do not merge or deploy.

## [0.77.0] - 2026-12-10 (candidate)

- MINOR: DH-20261210-GCF-HISTORY-3320: registro GCF paginado autorizado, búsqueda por referencias vigentes e históricas y trazabilidad de emisión/retiro. CI y staging pendientes.

## [0.76.0] - 2026-12-10 (candidate)

- MINOR DH-20261210-GCF-3310: registro transaccional de GCF anual, jerarquía master/país/hijo, reserva de referencias históricas, configuración administrativa y pruebas de concurrencia PostgreSQL. CI final y staging pendientes.

## [0.75.1] - 2026-12-10

- PATCH DH-20261210-ITINERARY-SELECTION-3302: selección de itinerario compartido LCL/LTL por identidad validada dentro del guardado de Aperturas/Origen; fecha y referencia autoritativas, compatibilidad con clientes anteriores y agrupación existente. Corrección de dependencia Microsoft.Bcl.Cryptography 10.0.2 → 10.0.16 (GHSA-jhxf-6qff-p2jg); sin deshabilitar NuGet Audit. CI y staging pendientes.

## [0.75.0] - 2026-12-09 (candidate)

- MINOR DH-20261209-SHARED-CONSOLIDATION-ITINERARIES-3300: itinerarios compartidos de consolidados, catálogo marítimo proyectado desde Pricing por Inbox versionado, itinerarios manuales por empresa, vinculación explícita de IDTRA, agrupación por país y reconciliación automática de fechas planificadas. Invalidaciones SignalR y protección contra versiones antiguas. CI y staging pendientes.

## [0.74.4] - 2026-12-09

- PATCH: La salida real de LTL no requiere tracking; conserva consolidación y demás validaciones, y reconcilia expedientes existentes con prealerta registrada. CI y staging pendientes.

## [0.74.3] - 2026-12-09

- PATCH: LTL no depende de dimensiones en la validación de carga; mantiene compatibilidad con datos históricos y actualiza el checklist. CI y staging pendientes.

## [0.74.2] - 2026-12-09

- PATCH DH-20261209-ORGANIGRAM-TEAM-CATALOG-3295: no aprovisionar equipos terrestres genéricos FTL/LTL/Terrestres; retirar de nuevas asignaciones, archivar sin expedientes abiertos bajo el bloqueo de asignación, conservar historial y emitir auditoría/Outbox. Los equipos con expedientes abiertos permanecen disponibles para concluirlos. CI/staging pendientes.

## [0.74.1] - 2026-12-09

- PATCH DH-20261209-REGIONAL-ORIGIN-LAND-3294: Origen regional conserva el alcance regional y obtiene gestión terrestre FTL/LTL; pruebas de importación, exportación, rutas intrarregionales y excepciones Panamá/México/USA. No amplía visibilidad global ni reasigna expedientes. Ecosistema 3.29.4; CI y staging pendientes.

## [0.74.0] - 2026-12-09

- MINOR DH-20261209-ORIGIN-ALL-MODES-DEPARTURE-3290: confirmación de salida por fecha en FCL, LCL, FTL, LTL y aéreo; fechas de coordinación documental/exportación/fronteras terrestres con checklist automático. Reutiliza prealerta System/Email, Outbox y pool de Tránsito con control de requisitos e idempotencia. Ecosistema 3.28.10 → 3.29.0, Operations 0.73.5 → 0.74.0. CI/staging pendientes; producción no autorizada.

## [0.73.5] - 2026-12-09

- PATCH FTL/LTL: aceptar reglas explícitas por modalidad y países cuando el equipo estándar no está disponible; conservar equipo único aunque no exista operativo disponible; inicializar checklist en la transacción de asignación. Reintentos por el worker existente; CI y staging pendientes.

## [0.73.4] - 2026-12-09

- PATCH: registrar prealerta con destinatario real y separar pendientes de enrutamiento por departamento del traspaso a Tránsito. Recuperar destinatarios faltantes incluso después de cerrar Origen sin duplicar notificaciones; no implica entrega SMTP confirmada. CI y staging pendientes.

## [0.73.3] - 2026-12-09

- PATCH: prealerta marítima siempre genera solicitudes Sistema y Email separadas en el mismo Outbox; resolución de email autorizado mediante Auth al publicar, recuperación de prealertas recientes de expedientes activos y claves idempotentes por canal. CI y staging pendientes.

## [0.73.2] - 2026-12-09

- PATCH Origen: checklist aplicable por modalidad, Incoterm, servicio y equipo; referencias BL automáticas. Conserva la corrección de Tránsito de 3.28.1. CI y staging pendientes.

## [0.73.1] - 2026-12-09

- PATCH: prealerta departamental sin bloqueo por múltiples equipos de la misma compañía, intento de asignación e inicio de Tránsito inmediatamente después del commit de zarpe y recuperación dirigida de expedientes históricos. Conserva reglas y elegibilidad del pool; prueba PostgreSQL de múltiples equipos de Documentación. CI y staging pendientes.

## [0.73.0] - 2026-12-09

- LCL marítimo: checklist automático por datos reales, recepción y consolidación, sin dimensiones obligatorias; confirmación de zarpe por fecha, prealerta y transferencia idempotente a Tránsito mediante el flujo existente. Pruebas de política añadidas; CI y staging pendientes.

## [0.72.1] - 2026-12-09

- FCL: prealerta a miembros autorizados de cada departamento incluso sin supervisor o asignación previa, recibos separados idempotentes y recuperación de transferencias existentes. Reutiliza pool de Tránsito; fallback solo para equipo activo único sin reglas configuradas. Prueba PostgreSQL de recuperación y asignación sin duplicados. CI y staging pendientes.

## [0.72.0] - 2026-12-09

- FCL: confirmación de zarpe por fecha sin adjunto, prealerta interna duradera a Documentación y Tránsito, transferencia automática cuando se completa el checklist y asignación mediante pool. CI y staging pendientes.

## [0.71.0] - 2026-12-09

- FCL: Booking listo por número y fechas válidas, reconciliación de estados históricos mediante checklist y outbox; confirmación de zarpe con documento aprobado completa carga a bordo y salida real. Mantiene validación de transferencia. CI y staging pendientes.

## [0.70.2] - 2026-12-09

- FCL: reconciliación de checklist dentro de la transacción de planificación y registro/revisión documental, además del flujo outbox/inbox existente. Evidencia persistida para peso, fechas, reserva y todos los contenedores. Rutas históricas con etiquetas conservadas. CI y staging pendientes.

## [0.70.1] - 2026-12-09

- FCL: reconciliar CRD, ruta, medidas, reserva, cutoffs, SI, VGM, CY y cargue con datos persistidos; reabrir al retirar evidencia; auditar y publicar por outbox. Avanzar Booking listo y puerto de carga según evidencia, sin simular zarpe. CI y staging pendientes.

## [0.70.0] - 2026-12-09

- Aperturas: bultos, peso estimado y volumen ausentes pasan a confirmación de Origen; valores proporcionados inválidos siguen bloqueando. La cuenta general no necesita división. Validación de condiciones IMO y sobrepeso por unidad FCL planificada, manteniendo flags de expediente y contratos históricos. CI y staging pendientes; producción no autorizada.

## [0.69.0] - 2026-12-08 (candidate, incomplete)

- Extend the explicit operational documentation catalog without changing Storage ownership, historical drafts or transversal permissions. Full version/review/release workflow, checklist evidence, CI and staging remain pending. No production authorization.

## [0.68.0] - 2026-12-08

- Coordinación de Origen Aéreo y checklist AER: corrige aserción MSTest y sincroniza versión del perfil operativo.

## [0.67.0] - 2026-12-08

- LTL: persistencia de referencia manual sin identidad de catálogo y validación de TER-05 con WHS, recepción y consolidación registrada.

- Candidato Origen LTL: perfil terrestre y campos WHS/consolidación, reglas TER compartidas con FTL, documentación y validación de proveedor SRM. Pendiente de CI, integración, cobertura completa y staging.

## [0.66.0] - 2026-12-08 (candidate, incomplete)

- Integrate SRM route coverage and audited FTL-specific checklist activities; preserve stage ownership and existing evidence gates.

- Add provisional ROAD FTL origin profile, shared reservation and pickup/loading fields, and validated per-vehicle detail using existing equipment allocation. Provider, route/evidence checklist and staging validation remain pending.

## [0.65.0] - 2026-12-08

- Candidato parcial Origen LCL: campos compartidos de recepción WHS, referencia de recibo, diferencias, fechas de consolidación, espacio confirmado, dimensiones e identificación IMO/UN. Valida tipos y modalidad sin alterar gate ni crear evidencias automáticas falsas. Pendientes: catálogo de consolidador, capacidad y mediciones cobrables, documentos específicos y reglas completas.

## [0.64.0] - 2026-12-08

- Candidato parcial Origen FCL: persistencia compartida de solicitud de booking y fechas límite/reales SI, VGM y CY con zona horaria explícita. No altera el gate ni marca tareas sin evidencia.

## [0.63.2] - 2026-12-08

- Permite agregar servicios de catálogo en aperturas editables mediante la solicitud de revisión comercial existente, con identidad Config, autorización de etapa, concurrencia, deduplicación y actualización del expediente en la misma transacción.

## [0.63.1] - 2026-12-08

- Diferencia datos obligatorios, datos diferibles, acciones de revisión y eventos automáticos del checklist de Aperturas; conserva la evidencia histórica de asignación y evita duplicar bloqueos.

## [0.63.0] - 2026-12-08

- Aperturas: proyección de APE-01 a APE-12 sobre completitud y hechos persistidos, captura de participantes CRM y referencia de compra. Conserva el gate de etapas ya integrado en 0.62.0.

## [0.62.0] - 2026-12-08

- Enforce applicable stage checklist completion at Aperturas, origin transfer/departure, transit handoff, destination, documentation and financial closure. Preserve stage/team authorization, evidence-backed atomic transition tasks, shared transaction locking and realtime events.

## [0.61.1] - 2026-12-08

- Checklist: proyección de actividades previstas por equipo asignado y etapa autorizada, sin repetir reglas registradas ni exponer planes de otros equipos.

## [0.61.0] - 2026-12-08

- Proyección de checklist por departamento, identificación autorizada de actividades, aplicabilidad territorial por tramos reales y distinción de etapas sin reglas configuradas.

# Changelog

## [0.60.0] - 2026-12-08

- Proyección consolidada de checklists del IDTRA, etapas aplicables, tareas previstas y deduplicación por etapa sin nuevas escrituras.

## [0.59.0] - 2026-12-07
- Completa automáticamente tareas generadas de Aperturas, Origen, Tránsito y Documentación con evidencia operativa persistida y auditada. Incluye CRD, ruta, recepción en bodega, estibabilidad, reserva marítima, estimaciones de itinerario, aviso de arribo y aprobación de draft HBL.
- Conserva permisos, reaperturas manuales, idempotencia, trazabilidad, backfill y notificaciones realtime existentes; las tareas sin evidencia verificable siguen manuales.

## [0.58.1] - 2026-12-07
- Expone la definición aplicable de checklists antes de asignar o activar departamentos; distingue planes de tareas persistidas y respeta los permisos existentes. Evita duplicados y nuevas actividades históricas.

## [0.58.0] - 2026-12-07
- Amplía los checklists de Aperturas, Tránsito y Documentación conforme al manual GCF 2027; actividades por transporte e itinerario explícito, sin nuevos bloqueos ni cambios de permisos.
- Conserva reconciliación, auditoría y outbox de colaboración.

## [0.57.0] - 2026-12-07
- Checklist de origen 2027 por modalidad, país, servicios e Incoterm; conserva los disparadores auditados y no altera bloqueos de transferencia.
- Reutiliza reconciliación, backfill y eventos de colaboración existentes.

## [0.56.0] - 2026-12-07 · DH-20261207-OPERATIONS-2027-3100

- MINOR (partial candidate): country-scoped Colombia and Curaçao destination catalog and membership synchronization; restore existing Central American country membership projection, route manual Mexico FTL/LTL into existing international pools, and initialize a Transit assignment rule without replacing existing rules. No automatic user provisioning; full regional stage routing, dual closure and new departmental workflows remain pending. CI/staging and coordinated Auth compatibility required before merging.
- Add a conservative origin coverage matrix for identified non-historical cases, distinct from destination country ownership; reuse regional and international origin pools, add local origin teams and configuration-only inventory/corporate/Pricing queues. Unknown coverage remains pending. No user assignment or automatic access grants for the configuration-only queues.
- Persist separate version-bound operational and financial attestations, require distinct approvers with active leadership memberships and exact checklists, validate persisted stage, itinerary, document, task and commercial readiness, audit and publish case changes atomically. Mutation remains disabled by default until destination/financial execution and staging validation are ready. Financial evidence is human attestation, not an automated accounting reconciliation.
- Add opt-in preparation of documented destination stages, confirmed chronological departure/arrival, per-leg destination completion with approved Config profile fields, documentation completion and Finance queue after operational stages. Durable queue audit receipts, eligible worker assignments and outbox notifications. Feature gate stays disabled until authenticated end-to-end validation.
- Align the least-privilege regression with the explicit transit and country-scoped execution grants and finance role separation; preserve negative checks for unrelated privileges.

## [0.55.2] - 2026-12-03 · DH-20261203-APERTURE-REVIEW-AUTHORITY-1885

- PATCH: apertura sin bloqueantes permite decisión explícita del revisor asignado, superadministrador o supervisor autorizado del mismo equipo de Aperturas. Conserva empresa, scope, orden y auditoría del actor real; devuelve motivo de bloqueo y capacidad de asignación. Versión esperada opcional. CI pendiente.

## [0.55.1] - 2026-12-03 · DH-20261203-OPENING-PRICING-PROJECTION

- PATCH: aceptar el eco idéntico de la proyección originDetails emitida por GET, descartarlo antes de actualizar apertura, conservar medidas protegidas y rechazar alteraciones; prueba de regresión de QUO aceptada con volumen pendiente.

## [0.55.0] - 2026-12-03 · DH-20261203-OPERATIONS-ORIGIN-LIVE-FIELDS

- MINOR: guardar aerolínea en el expediente aéreo mediante mutation versionada con auditoría y outbox; validar aplicabilidad de POD y naviera en Origen y omitir comparaciones QUO no aplicables. Pruebas agregadas; CI/staging pendientes.

## [0.54.0] - 2026-12-02

- Comentario opcional persistido por versión de documento, validado en servidor y conservado en reintentos. Proyección de IDs de adjuntos de la QUO aceptada sin duplicar archivos ni ampliar permisos. Migración aditiva y pruebas de regresión. Ecosistema candidato 1.186.0; CI y staging pendientes.

## [0.53.5] - 2026-12-02 · DH-20261202-OPERATIONS-FCA-EXW

- PATCH: política de aperturas V9: WHS FCA en todas las modalidades y servicio de recolección EXW obligatorio desde catálogo; revisiones previas conservan sus reglas y las ubicaciones pendientes se confirman en Origen. CI y staging pendientes.

## [0.53.4] - 2026-12-02

- PATCH candidate: reconcile only explicitly commercially accepted Pricing revisions, keep original accepted snapshot immutable, include verified derived costs and unit weight data in approved operational cost reference. New costs require independent validation. Legacy unapproved messages do not resolve requests. Coordinated CI/staging pending.

## [0.53.3] - 2026-12-02

- PATCH candidate: versioned amendment of the same open Pricing review; prior evidence in audit/outbox, optimistic concurrency and stale decision guard. Do not merge independently: coordinated consumer, tests and staging required.

## [0.53.2] - 2026-12-02

- PATCH candidate: compare confirmed route/provider and warehouse catalog IDs instead of relying on labels alone, preserve legacy unconfirmed data, and compare explicit overweight flags. Add regression tests; CI not yet verified.
- Incomplete coordinated release: amendment of an existing Pricing review, additional commercial comparisons and authenticated staging validation are pending. Do not merge independently.

## [0.52.2] - 2026-12-02

- PATCH: expose the open Pricing review independently of the current commercial fingerprint and bounded history; return safe lifecycle metadata on competing-request conflicts. Preserve immutable evidence, cost ACL and transactional duplicate protection.

## [0.52.1] - 2026-12-02

- PATCH: issue authenticated, one-use 60-second Redis tickets for the Operations hub; redeem atomically and validate the original JWT without placing large credentials in WebSocket URLs. Preserve legacy clients and per-case ACLs. CI and staging pending.

## [0.52.0] - 2026-12-02

- Authorize Origin edits to shipment, transport, carrier and agent on the shared case; validate compatible classification, active providers, itinerary, route and equipment guards, audit changes and include transport in commercial comparison.

## [0.51.0] - 2026-12-01

- Resolve destination navigation and document classification from the POD country and explicit itinerary transfers instead of fixed country tabs; retain legacy stage codes and permissions.

- Use a single canonical operational case for all teams; promote legacy Origin values on reads and writes, preserve the accepted commercial snapshot, and expose the same facts to commercial comparison and document consumers.

- Enforce opening equipment quantities in Origin, allow pending individual identifiers and protect operational details from Aperturas writes. Validate Origin route and Incoterm corrections and persist actual weight in the same versioned planning transaction.

## [0.50.0] - 2026-12-01

- Persist authorized maritime Origin operational fields, cargo measurements, warehouse references and multiple equipment rows without overwriting the commercial snapshot; audit and publish existing case updates.

## [0.49.2] - 2026-12-01

- Route staging/production jobs to dedicated runner pools, coordinate shared host deployment leases and remove per-deploy image pruning. Preserve health checks, migrations and runtime contracts.

## [0.49.1] - 2026-12-01

- Reapply bounded artifact retry, SHA256 image validation preservation and queue-inclusive deployment SLO to the current Operations baseline. Preserve existing hosted builds, readiness and schema verification; staging validation pending.

## [0.49.0] - 2026-12-01

- Candidato parcial: persistencia de datos de booking con control de versión, avance automático con Shipping Order registrado, número y fecha, auditoría y Outbox. Pruebas unitarias añadidas, ejecución CI y staging pendientes.

## [0.48.0] - 2026-12-01

- Clasificación documental transversal independiente de la etapa propietaria de seguridad, con catálogo de todas las áreas operativas, tipos GENERATED_* y MIME de PDF e imágenes rasterizadas. Conserva permisos, versiones, auditoría y Outbox; migración aditiva.

## [0.47.0] - 2026-12-01

- Documentación transversal visible para cualquier usuario con acceso al expediente; catálogo ampliado de tipos operativos y propietarios de carga autorizados por el servidor.
- Conserva autorización de Storage, aislamiento de notas privadas, control de concurrencia y outbox existentes. Separa borradores generados de documentos originales mediante tipos DRAFT_*; habilita registro en Operations staging y conserva producción deshabilitada por defecto. Formatos adicionales y validación staging pendientes.

## [0.46.0] - 2026-11-30

- MINOR candidato: amplía la proyección autorizada de la QUO aceptada con códigos de ruta, consolidado, sobrepeso, comentarios de naviera, puntos de recolecta/entrega y líneas de mercancía. No cambia el snapshot histórico ni expone importes de venta. CI y staging pendientes.

## [0.45.0] - 2026-11-30

- MINOR: registra costo adicional de recolecta no cotizada con permisos de origen, y concilia cambios de Incoterm, ruta, recolecta y costos contra la revisión guardada sin alterar la aceptación original. CI y staging pendientes.

## [0.44.4] - 2026-11-30

- PATCH DH-20261130-OPERATIONS-REAL-CURRENCY: resolver código histórico de moneda mediante identidad del catálogo Config, conciliar costos persistidos sin convertir ni modificar la aceptación original, recuperar moneda y revisión histórica verificables en Pricing y mostrar moneda real en Operations. Evitar abrir automáticamente otra edición cuando ya existe una revisión guardada. Pruebas y staging pendientes.

## [0.44.3] - 2026-11-30

- PATCH DH-20261130-OPERATIONS-SAVED-REVISION: retorno al IDTRA tras guardar una revisión operativa persistida, entrega durable y conciliación de costos verificables por identidad, revisión, rubro, moneda, cantidad e importe. Conserva aceptación comercial original, historial, permisos y estados de aprobación. Reintentos sin guardar otra revisión. CI, migración y staging pendientes.

## [0.44.2] - 2026-11-30

- Transportar evidencia original estructurada y contexto de costos de revisión aceptada; recuperar evidencia mediante reintento de la misma solicitud sin duplicarla. CI y staging pendientes; producción no autorizada.

## [0.44.1] - 2026-11-29

- Incluir identificador de mensaje en eventos hacia Pricing; reintento autorizado de entrega con identidad comercial y payload original, sin duplicar solicitud. CI y validación de staging pendientes; no producción.

## [0.44.0] - 2026-11-29 

Alcance autónomo para develop: comparación de costos y condiciones, semáforo informativo y envío manual consolidado mediante contrato v1. El flujo automático integral, edición de propuesta, nuevos rubros y HOLD efectivo quedan fuera del release; staging pendiente.

- Release de comparación comercial: agregar costos validados a comparación, detectar recolecta nueva, semáforo estructural y umbral configurable de seis costos, revisión manual consolidada v1. Pendientes propuesta editable, contrato versionado, envío automático, HOLD y ciclo de aceptación. CI/staging pendientes; producción no autorizada.

## [0.43.1] - 2026-11-29

- Permitir conciliación de todos los rubros válidos del expediente abierto para jefe, gerente y superadmin sin depender de etapa; preservar ACL de operativos y auditoría. CI/staging pendientes; producción no autorizada.

## [0.43.0] - 2026-11-29

- Persistir validaciones de costos por revisión y rubro, ACL por etapa, auditoría, diferencia e invalidación realtime; migración aditiva. Envío a Pricing y rubros nuevos excluidos. CI/staging pendientes; producción no autorizada.

## [0.42.1] - 2026-11-29

- Fix collaboration team selection: include active authorized company teams before workflow assignment; persist explicit checklist ownership without fabricating stages, preserve stage authorization and tenant isolation. CI/staging pending.

## [0.42.0] - 2026-11-28 (incomplete candidate)

- Restrict legacy Origin notes to authorized leadership and resolve authors after case authorization. Add PostgreSQL authorization regression coverage. Add team-owned notes, team-scoped instructions with follow-up history, and versioned manual checklist CRUD/completion. Register private PDF note attachments using the existing protected Storage authorization handshake; legacy notes remain read-only in the new projection. Add non-blocking dimension/service/cargo-aware starter checklist rules, audited automatic completion via durable events and periodic reconciliation, and per-case custom triggers. Automatic rule worker is gated by OperationsChecklist:Enabled; Add immutable customer-status communication snapshots, CRM recipient verification, PDF email attachments and idempotent Notifications outbox requests; explicit sending is gated by OperationsCustomerNotifications:Enabled and no automatic external sending is enabled. Not released.

## [0.40.0] - 2026-11-28 (unpublished candidate)

## [0.41.0] - 2026-11-28

- Proyección autorizada de etapas de destino por país y catálogo de equipos centroamericanos; documentos operativos agrupables por propietario. Candidato pendiente de CI y staging.


- Origin profiles, scoped documents, cost projection, transfer rules, carrier observation core, itinerary and realtime hardening. Additive migrations; candidate flags remain off.
- QA, tag verification, staging and scope acceptance pending; production not authorized.

## [0.39.3] - 2026-11-27

- Allow legacy zero volume as unspecified in existing opening edits; keep positive-measurement validation and Origin ownership. Add regression coverage. CI and staging pending.

## [0.39.2] - 2026-11-27

- Build staging images on GitHub-hosted runners and load checksum-verified, commit-specific images locally; preserve production workflow and runtime configuration. CI and staging pending.

## [0.39.1] - 2026-11-27

- Gate delivery on quoted services and map provider IDs, delivery points and cargo descriptions from the accepted quote.

## [0.39.0] - 2026-11-27
- Expose related IDTRAs sharing a confirmed QUO, restricted to the same company, customer and existing case visibility policy. CI and staging pending.

## [0.38.2] - 2026-11-27
- Align stackability applicability with LCL/LTL/air and derive new opening pickup from EXW or agreed collection service. Preserve historical validation contract.

## [0.38.1] - 2026-11-27
- Persist accepted consolidation identity and name; preserve the link across compatible opening and Origin updates.
- Preserve consolidation capture in Aperturas, show cargo condition completeness for all modes, and hydrate accepted quote pickup locations and explicitly known cargo conditions. Existing audit/outbox paths retained. CI and staging pending.

## [0.37.0] - 2026-11-27

## [0.38.0] - 2026-11-27
- Validate CRM divisions and selected operational contacts on case creation and edit; expose case-scoped directory and filter case contacts by division.


- MINOR: vinculación QUO en creación y expediente manual visible mediante scope operativo específico, conserva autorización de expediente, concurrencia, audit y Outbox/Inbox. Resolver CRM usa contrato de apertura mínimo; perfiles de equipos alineados con Auth. No altera condiciones comerciales ni permite reemplazar vínculos confirmados. CI y staging pendientes.

## [0.36.0] - 2026-11-26

- MINOR: notificación por correo al responsable elegible de una apertura automática, junto con notificación de sistema; conserva protección contra reenvíos históricos, idempotencia y permisos. No modifica el enrutamiento de otros equipos.

## [0.35.0] - 2026-11-26

- MINOR candidato: separación de permisos de consulta, asignación y retiro de integrantes, perfiles operativos por equipo y sincronización con Auth. CI y staging pendientes. No habilita borrado de expedientes.

## [0.34.0] - 2026-11-26

- MINOR candidato: responsabilidades por integrante, acceso transversal de jefatura/gerencia y supervisión de origen, perfiles de scopes por departamento y sincronización duradera con Auth. Los cargos transversales no entran al pool. Preserva el catálogo y enrutamiento existentes. CI y staging pendientes; aprovisionamiento de empleados pendiente.

## [0.33.0] - 2026-11-26

- MINOR: sincronización automática de membresías con Auth mediante Outbox, Redis Streams, reconciliación inicial/periódica y checkpoint durable. Alta, baja, cambios de responsabilidad y activación de equipos. CI y staging pendientes.

## [0.32.0] - 2026-11-26

- MINOR candidato: expone los perfiles de scopes de Aperturas y Origen en el catálogo de equipos sin otorgamiento automático. Agrega WHS para LCL, booking aéreo y recolecta cuando se declara el servicio; preserva autorización, transición real a tránsito, auditoría y Outbox. Pruebas añadidas; CI y staging pendientes. Conserva pendientes de 0.31.0.

## [0.31.0] - 2026-11-26

- MINOR (WIP, no integrar): DH-20261126-OPS-QUO-OPENING. Reserva transaccional opcional de QUO aceptada con el IDTRA manual y Outbox existente; requiere permiso comercial. Pendientes aceptación de QUO no aceptada, pruebas CI y staging.

## [0.30.2] - 2026-11-26

- PATCH: DH-20261126-OPS-WHS-AGENT-METADATA. Resuelve el agente activo en Config antes de validar el WHS, reconoce códigos y nombres existentes y rechaza relaciones ajenas o inválidas; no modifica los propietarios registrados. Compatibilidad REST y realtime preservada. CI y staging pendientes.

## [0.30.1] - 2026-11-26

- PATCH: DH-20261126-OPS-WHS-LEGACY-OPTIONS. Validación de nuevas aperturas conserva IDs activos de agente y WHS y admite almacenes sin propietario registrado, sin cambiar su metadata. Rechaza propietarios distintos y metadata de propiedad inválida. REST y realtime sin cambios. CI y staging pendientes.

## [0.30.0] - 2026-11-26

- DH-20261126-OPS-WHS-AGENT-RECONCILED: apertura manual v7 valida la identidad y propiedad WHS-agente con Config. Compatibilidad con aperturas anteriores, REST y realtime existente. CI y staging pendientes.

## [0.29.0] - 2026-11-26

- DH-20261126-OPS-MANUAL-WHS-ROUTING: validación de apertura manual v6 con WHS LCL/LTL y FCL/FTL FCA, verificada contra Config. Enrutamiento inicial por tránsito, Estados Unidos, Centroamérica y modalidad; catálogo de equipos de Origen ampliado. Conserva versiones anteriores, pool por carga y autorización, transacción, Outbox y recuperación de asignaciones pendientes. CI y staging pendientes.

## [0.28.0] - 2026-11-25

- Origin planning owns optional PO and invoice references with optimistic concurrency, audit and outbox; Aperturas preserves them.

- Candidate: manual opening validation v5; LCL/LTL warehouse, FCL carrier, integer package count and volume for all shipments. Defer detailed cargo description, air dimensions and inland planning to Origin. Legacy opening validations are preserved. Full acceptance/reassignment workflow is pending; do not promote.

# 0.27.0 — candidato de Operations

## [0.27.1] - 2026-11-25
- Permit assigned pending Aperturas reviewers to edit operational opening data without changing the accepted quote.
- Move ETD, ETA and consolidation planning to the stage-authorized Origin endpoint with concurrency, audit and outbox.

## [0.27.0] - 2026-11-25

- Separación del peso estimado de QUO y del peso confirmado por Coordinación Origen, con control de permisos, versión, auditoría y Outbox.
- Normalización de medidas originales en kg, CBM y cm en el backend.
- Justificación requerida en solicitudes de revisión de discrepancias.
- Candidato parcial; pendiente de CI, staging y resto de criterios 13–18.

## [0.26.0] - 2026-11-25

- Reserve and reconcile explicit accepted QUO links on existing manual IDTRA using durable events, preserving the operational record and commercial snapshot separately. CI/staging pending.

## [0.25.3] - 2026-11-25

- Validate and persist selected opening services using Config catalog identities; classify additional transport and cargo fields. CI and staging pending.

## [0.25.2] - 2026-11-25

- Classify booking, BL, container and airline individually and gate aperture approval with server-side field validation.

## [0.23.2] - 2026-11-25

- Enqueue distinct idempotent System and Email notifications in the persisted Origin assignment transaction; use registered Auth email and audit missing addresses. Existing durable realtime events and pool retained. Regression tests added; CI/staging pending.

## [0.23.1] - 2026-11-25

- Add authorized Operations dashboard invalidations over the existing Hub, durable assigned-reviewer System notifications with idempotency and backlog safety, and retry-safe Redis fanout. CI and authenticated staging pending.

## [0.23.0] - 2026-11-24

- Consume canonical Pricing cost values when supplied, preserve historical snapshot compatibility, expose charge basis and stable detail references, and restrict sale/tax/terms to finance permission. Correct catalog Incoterm validation, sea-only terms, land/air carrier applicability, consolidation and positive volume completion. Regression tests added; CI and staging pending.

- Route validated openings to the configured Origin pool using persisted origin country and modality, with geographic specificity before workload and Auth eligibility; repair existing unassigned cases and avoid starvation.

## [0.22.0] - 2026-11-24

- Allow explicitly listed historical IDTRAs to share the same accepted QUO; retain business idempotency for ordinary quotes, global IDTRA uniqueness, distinct immutable snapshots and per-case pool assignment. Add a shared-quote reconciliation task.
- CI and staging pending.

## [0.21.3] - 2026-11-24

- Require a single Aperturas reviewer, select one eligible user by weighted active workload, and release directly to Origin upon approval. Reconcile untouched legacy pairs and preserve recorded approvals and audit history.
- CI and authenticated staging pending.

## [0.21.2] - 2026-11-24

- Assign only the active Aperturas review, rebalance untouched legacy pairs, allocate a distinct second reviewer after the first approval, and scope dashboard and validation decisions to the active assignee.
- Expose accepted Pricing Storage references from immutable snapshots, including existing IDTRAs.
- Candidate: CI and authenticated staging validation pending.

## [0.21.1] - 2026-11-24

- Restrict operational case visibility by current team and personal assignment; route manual openings directly to origin and retain dual validation for automatic openings.

## [0.21.0] - 2026-11-24

- MINOR: comparación de snapshot QUO aceptada contra datos operativos persistidos, normalización de peso/volumen, semáforo, solicitudes por huella de discrepancias con historial independiente y respuesta de Pricing por Inbox. No crea servicios ficticios ni modifica la cotización. Contactos operativos de CRM mediante contrato interno autorizado.

## [0.20.3] - 2026-11-24

- PATCH: recuperar automáticamente aperturas pendientes nuevas e históricas; validar dos operativos disponibles y autorizados en Auth, conservar doble revisión, carga ponderada, bloqueo por empresa, auditoría y Outbox. No reasignar ni aprobar casos existentes. Mantener autorización de replay para validadores.

## [0.20.2] - 2026-11-24

- PATCH: retornar número QUO en listado y proyectar datos comerciales y todos los rubros originales del snapshot, sin exponer JSON ni ventas a usuarios no autorizados. Los rubros proyectados siguen separados del original.

- PATCH: ordenar Trámites por SequenceNumber descendente antes de paginar, incluyendo IDTRA históricos y nuevos; desempate estable, filtros y ACL conservados. Dashboard de aperturas recientes mantiene orden cronológico.

## [0.20.1] - 2026-11-24

- PATCH: no bloquear apertura por rubros históricos incompatibles con el esquema financiero. Preservar snapshot completo, proyectar rubros compatibles (incluidos de cantidad cero) y crear tarea explícita de conciliación para excepciones.

## [0.20.0] - 2026-11-24 · DH-20261124-OPS-HISTORICAL-IDTRA

- MINOR candidato: recuperación de IDTRA histórico numérico único desde snapshot Pricing, preserva identificador original y eleva contador global bajo bloqueo transaccional; conflictos quedan pendientes sin renumerar.
- Configuración administrativa GET/PUT del próximo IDTRA con control de concurrencia, solo incrementos, motivo y auditoría Outbox. Se conserva REST y realtime existente.
- CI y staging pendientes; producción no autorizada.

## [0.19.1] - 2026-11-24 · DH-20261124-OPS-QUOTE-ACCEPTANCE-440

- PATCH: corrige la integración de Pricing aceptada con Operations: configura la URL/clave interna CRM, usa DholeSystem develop en staging y reintenta Inbox pendiente. Si la QUO histórica no tenía accountId, CRM resuelve solo una cuenta activa exacta; nunca inventa cliente ni empresa.
- Versiones coordinadas: Operations 0.19.0 → 0.19.1, CRM 1.44.0 → 1.44.1, Web/System 1.122.2 → 1.122.3. Pricing 1.28.0 y otros 12 componentes permanecen sin modificación.
- CI, staging y aceptación end-to-end pendientes. No se fusiona a master ni se despliega producción.

## [0.19.0] - 2026-11-23 · DH-20261123-OPS-AUTOSAVE-434

- MINOR candidato: borradores manuales PostgreSQL recuperables sin equipo/IDTRA; API segura de versión optimista, reconciliación de Orig en workers.
- Pricing→Operations: aceptación definitiva A/B vía Outbox/Inbox, un IDTRA por QUO padre, snapshot comercial inmutable, servicios, costos/proveedores y múltiples equipos; falla cerrado si CRM/Auth o empresa no se verifican.
- Servicios adicionales generan semáforo amarillo, revisión Pricing, auditoría, avisos realtime y resolución idempotente sin editar la QUO original. Dos validaciones de Aperturas asignan Origen y permiten recuperación.
- Migraciones no destructivas 434/435/436 y pruebas de PostgreSQL agregadas. CI build/test y versionamiento Operations aprobados; Redis cruzado y staging sin verificar.
- Operations 0.18.0 → 0.19.0; Web/System 1.120.11 → 1.122.0; Pricing 1.27.1 → 1.28.0; CRM 1.43.1 → 1.44.0; otros 12 componentes sin cambios.
- Integración bloqueada por CI snapshot EF de Pricing; únicamente rama intermedia, master intacto.

## [0.18.0] - 2026-11-23 · DH-20261123-OPS-APERTURES-P1-416

- MINOR candidate para Aperturas P1: previsualización protegida de completitud por campo con CONFIRMADO, PENDIENTE_PERMITIDO, PENDIENTE_BLOQUEANTE y NO_APLICA; consulta del borrador existente en PostgreSQL.
- Validación de FCA/WHS para todas las modalidades, recolecta con contacto/ventana, cada línea de equipo positiva, IMO/UN y sobrepeso. Peso real permanece pendiente para Coordinación Origen en aperturas manuales.
- IDTRA sin padding obligatorio, con migración no destructiva de conciliación del contador global histórico antes de emitir nuevos números. El contador sigue transaccional y el snapshot comercial de Pricing no se altera.
- Nuevas pruebas unitarias; build, integración PostgreSQL, CI y staging pendientes. Sin cambios en master ni producción.
- DholeOperationsService 0.17.0 → 0.18.0; DholeSystem/ecosistema 1.119.1 → 1.120.0; restantes componentes sin cambio.

## [0.17.0] - 2026-11-22 · DH-20261122-OPS-CASE-OVERVIEW-414

- MINOR: GET /api/operations/cases incorpora departamento/estado, equipo, responsable y estado de Origen; detalle incluye usuario creador y workspace devuelve ambos validadores de Aperturas.
- GET /cases/{id}/tabs permite consulta READ_ONLY de departamentos no iniciados a SuperUsuario/ SuperUser sin inventar permisos de modificación o etapas operativas.
- Verificación de roles JWT normalizados para SuperUsuario/SuperUser/SuperAdmin; las comprobaciones de escritura, validación, scopes, concurrencia y equipo permanecen en backend.
- Nuevas pruebas de acceso; sin migraciones ni cambios de nombres de tablas. PostgreSQL, Outbox/Inbox, REST, Redis Streams y SignalR preservados.

## [0.16.0] - 2026-11-22 · DH-20261122-OPERATIONS-ASSIGNMENT-SUMMARY-408

- MINOR: endpoint de lectura company-scoped `GET /api/operations/apertures/assignment-teams` muestra únicamente equipos de Aperturas activos y capacidad agregada para dos validadores, sin exponer usuarios.
- Permite al creador autorizado de su apertura manual en DRAFT seleccionar explícitamente un equipo de Aperturas y asignar dos validadores elegibles. Otros cambios de asignación conservan los permisos estrictos de gestión de equipos.
- Rechazos de equipos inválidos y pools incompletos devuelven códigos y mensajes específicos; conservan el IDTRA sin duplicaciones y no simulan asignación exitosa.
- Preserva la validación doble, comprobaciones Auth en tiempo real, Outbox/SignalR, PostgreSQL y contratos REST previos.
- Coordinado con DholeWeb/DholeSystem 1.116.0 y 14 componentes no modificados.

## [0.15.1] - 2026-11-22 (DH-20261122-OPERATIONS-PARITY-401 · Validación de equipos en apertura)

- PATCH: el validador de Aperturas requiere equipos para FTL y para embarques FCL/FTL multimodales; conserva LCL/LTL sin requisitos erróneos de equipo.
- Se agrega regresión que comprueba la validación de múltiples equipos y cantidades, sin modificar el contrato REST ni el snapshot comercial de Pricing.
- DholeOperationsService 0.15.0 → 0.15.1, ecosistema DholeWeb/System 1.111.1 → 1.112.0. Requiere CI/staging antes de promoción.

## [0.15.0] - 2026-11-21 (DH-20261121-OPERATIONS-OPENING-IDTRA-392 · Apertura manual con IDTRA global)

- MINOR: IDTRA generado desde contador PostgreSQL único (serie interna 00000) con formato visible IDTRA00001, IDTRA12345, IDTRA100000; sin serie editable ni límite artificial 999999; los IDTRA históricos conservan su cadena.
- Modelo de apertura manual extendido con opening_data_json (jsonb) en migración no destructiva. Guarda información operativa de la captura: modalidad, trayecto, Incoterm, mercancía, equipo múltiple, recolecta, WHS, proveedores y servicios. No crea costos ni modifica cotizaciones en Pricing.
- Las aperturas manuales nacen DRAFT; la asignación de validadores comprueba completitud básica por modalidad sin bloquear el guardado del borrador.
- Edición con concurrencia optimista y eventos Outbox/SignalR existentes.
- Operations 0.14.0 → 0.15.0; ecosistema Web/System 1.109.3 → 1.110.0.
- Pendientes: resolver automáticamente snapshots de QUO aceptada y catálogos completos SRM/CRM para la validación definitiva; no declarar la integración Pricing → Operations completada.
- Validaciones de CI y staging pendientes. Sin autorización de producción.

## [0.14.0] - 2026-11-20 (DH-20261120-OPERATIONS-TRAMITES-UX-332 · Expediente IDTRA unificado)

- MINOR: Trámites unifica consulta, búsqueda por IDTRA, QUO y modalidad, además de filtro por cuenta CRM, con autorización, paginación y consultas desde PostgreSQL.
- GET /api/operations/cases/{id}/tabs calcula permisos por tab y equipo/etapa; GET .../workspace devuelve etapas, equipos, QUO, hitos y tareas persistidas.
- PATCH /api/operations/cases/{id} permite corregir únicamente datos de Aperturas mientras siga pendiente; exige operations.case.update, relación efectiva con el expediente, versión optimista, auditoría y Outbox de invalidación SignalR.
- GET /api/operations/cases/{id}/commercial/costs distingue costos de datos de venta mediante permisos explícitos; no hay costos ficticios ni cambios comerciales implícitos.
- Operations 0.13.0 → 0.14.0; release global 1.105.1 → 1.106.0. No cambia esquemas de PostgreSQL ni datos de CRM/Pricing.
- No incluye la creación automática desde QUO aceptada ni captura extensiva de todos los departamentos: permanecen en fases siguientes y no se simulan.

## [0.13.0] - 2026-11-20 (DH-20261120-OPERATIONS-APERTURES-330 · Bandeja de Aperturas y Trámites)

- MINOR: filtros paginados en backend para IDTRA, estado y origen manual/automático en Trámites y cola de Aperturas, respetando empresa, scopes y asignaciones.
- Dashboard: indicadores separados para aperturas manuales y expedientes recibidos desde Pricing, con conteos realizados en PostgreSQL sin recortar a la página actual.
- GET /api/operations/apertures/create-context resuelve empresa desde el JWT y membresías actuales; el ejecutivo de apertura manual sigue resolviéndose desde CRM y no se suplanta por un GUID ficticio.
- Conserva arquitectura REST y eventos Outbox/Inbox/SignalR existentes. El evento de aceptación comercial definitivo y su consumidor automático continúan pendientes: el aviso por correo de Pricing no es evento de creación de expediente.
- Operations 0.12.0 → 0.13.0; ecosistema candidato 1.105.0; CI, pruebas de migración, staging y despliegue de producción pendientes.

## [0.12.0] - 2026-11-19 (DH-20261119-OPS-ROLE-TEAM-DASHBOARD-254 · Resumen operativo con permisos por equipo)

- MINOR: GET /api/operations/dashboard devuelve totales, estados de doble validación, equipos permitidos y últimas 30 aperturas.
- Las agregaciones, expedientes y teamId se filtran en PostgreSQL por company, scope y membresía; los identificadores de equipos ajenos se rechazan con 403.
- El endpoint no concede permisos ni crea usuarios o integrantes; reutiliza REST/JWT y conserva arquitectura realtime y outbox/inbox existente.
- DholeOperationsService 0.11.0 → 0.12.0; ecosistema 1.96.0. CI, integración y pruebas de staging pendientes. Producción no autorizada.

## [0.11.0] - 2026-11-19 (DH-20261119-OPS-TEAM-BULK-251 · Selección múltiple de equipos)

- MINOR: nuevo endpoint POST /api/operations/teams/{teamId}/members/bulk, con validación de todos los usuarios mediante Auth y una única transacción de persistencia con auditoría.
- Asignación idempotente: no reinicia los integrantes existentes; rechaza lotes repetidos, vacíos o inválidos.
- La pertenencia a Aperturas exige el rol autorizado; las decisiones de validación conservan la verificación separada de scopes de revisión.
- DholeOperationsService 0.10.0 → 0.11.0; ecosistema 1.94.0. Release coordinado con Auth, Operations, Web y System. CI y staging pendientes.

## [0.10.0] - 2026-11-19 (DH-20261119-OPS-AUDIT-ROLE-247 · Roles permitidos de Operations)

- MINOR: verifica la elegibilidad por rol devuelta por Auth antes de permitir altas/modificaciones de integrantes y la doble validación de Aperturas. Solo Operador Logístico o Supervisor Operativo son asignables.
- Conserva REST, SignalR, outbox/inbox, ACL y auditoría; DholeOperationsService 0.9.0→0.10.0, ecosistema 1.90.0→1.91.0. Release coordinado con Auth, Web y System.

## [0.9.0] - 2026-11-19 (DH-20261119-OPERATIONS-SCOPES-CONTEXT-246 · Auth scopes y contexto empresarial Operations)

- MINOR: corrige el 403 de Teams/initialize cuando Auth emite JWT de usuario interno sin company_id; selecciona únicamente la empresa operativa existente si es única.
- En un entorno sin empresas, solo SuperUsuario puede inicializar un espacio operativo estable; se serializa con advisory lock y se conservan historial AuditLogs, Outbox y los permisos requeridos.
- En instalaciones multiempresa ambiguas devuelve 409 y no mezcla tenants. La resolución segura se aplica a equipos, integrantes, auditoría y Aperturas.
- DholeOperationsService 0.8.0 → 0.9.0; ecosistema 1.89.0 → 1.90.0. Release coordinado con DholeAuthService. CI/staging pendientes; producción no autorizada.

## [0.8.0] - 2026-11-18 (DH-20261118-OPERATIONS-TEAM-UX-241 · catálogo de equipos estándar)

- MINOR: inicializador idempotente por empresa de diez equipos operativos, sin altas de personas, membresías, roles ni permisos automáticos.
- Configura reglas iniciales de Aperturas y pool de Origen USA FCL/LCL/AIR, sin reglas internacionales ambiguas. Respeta reglas ya creadas y serializa concurrencia por empresa.
- Auth continúa validando elegibilidad para cada integrante. Cada equipo/regla nueva genera historial auditado, Outbox duradero y señal de inicialización para la arquitectura realtime.
- Operations 0.7.0 → 0.8.0; DholeWeb 1.84.0 → 1.85.0; ecosistema 1.89.0. CI/staging pendientes; no despliegue de producción autorizado.

## [0.7.0] - 2026-11-17 (DH-20261117-OPS-DUAL-VALIDATION-208 · Equipos y doble validación Aperturas)

- MINOR: pool por equipo, 2 revisores distintos, decisiones individuales, cola inicial y auditoría persistente PostgreSQL y AuditLogs por Outbox/Streams.
- Auth verifica usuarios internos activos antes de incorporarlos; los scopes y los usuarios se conceden manualmente.
- Operations 0.6.0 → 0.7.0; global 1.77.1 → 1.78.0. Despliegue producción NO autorizado.

## [0.6.0] - 2026-11-17 (DH-20261117-OPS-FOUNDATION-205 · Preparación Operations v1.2)

- MINOR: registro seguro de conexiones y capacidades marítimas, sin activar llamadas externas o credenciales no verificadas.
- Nueva persistencia de estado Origen, confirmación idempotente de salida y tránsito con Outbox, y notas internas restringidas a equipo/supervisión.
- No modifica Pricing/CRM/SRM ni crea usuarios; prepara contratos y documenta dependencias verificadas y bloqueos del MVP.
- Operations 0.5.0 → 0.6.0; ecosistema 1.75.0 → 1.76.0. CI/staging pendientes, sin producción autorizada.

## [0.5.0] - 2026-11-17 (Responsables operativos desde CRM)

- MINOR DH-20261117-CRM-OPS-CONTACTS-204: consulta GET /api/operations/cases/{id}/operations-contacts, que valida permisos sobre expediente y consulta al CRM los encargados activos de la cuenta (sin replicar datos personales).
- Utiliza Bearer de usuario y permisos de CRM. Requiere Crm__ApiBaseUrl configurado en API de Operations; fail-closed 503 cuando CRM no está disponible. Se conserva SignalR/outbox y los endpoints REST existentes.
- Operations 0.4.1 → 0.5.0; ecosistema 1.73.0 → 1.74.0. Pendientes CI/staging antes de master; sin despliegue de producción.

## [0.4.1] - 2026-11-17 (DH-186 · Alineación con DholeConfigService)

- PATCH: corrige el esquema de Operations de public a operations sin copiar ni perder expedientes, proveedores, QUO, documentos, índices o claves foráneas.
- Sustituye la mensajería casera por OutboxMessage/InboxMessage y sus configuraciones oficiales de CustomCodeFramework como DholeConfigService; tablas operations.outbox_messages y operations.inbox_messages, preservando event ID, estatus y payload de replay.
- Redis Streams, consumidores, endpoints REST, SignalR y scripts SQL utilizan la nueva estructura. Migración aditiva transaccional verificable; no se autoriza rollback destructivo.
- Operations 0.4.0 → 0.4.1; global 1.69.0 → 1.69.1.

## [0.4.0] - 2026-11-17 (DH-185 · Primeras tablas de operaciones)

- MINOR: seis tablas relacionales adicionales para QUO y costos/proveedores referenciados, hitos, tareas, notas y auditoría; se mantienen las doce tablas anteriores y sus registros.
- Migración EF Core aditiva transaccional, claves foráneas, índices, índices parciales de unicidad y columnas `jsonb` para auditoría. Sin migraciones destructivas.
- CI de PostgreSQL valida inserción, relaciones, importe decimal, QUO principal único y reejecución segura; staging/producción verifican 18 tablas e historial EF antes de aprobar el deploy.
- DholeOperationsService 0.3.1 → 0.4.0, ecosistema 1.68.0 → 1.69.0. Datos de Pricing aún no importados automáticamente.

## [0.3.1] - 2026-11-17 (DH-184 · Operations PostgreSQL bootstrap + gateway readiness)

- PATCH: provisionamiento idempotente y no destructivo de dhole_operations en staging y producción antes de arrancar API y workers; bloquea nombres SQL inválidos y valida PostgreSQL.
- /health y /ready entregan versión real del ensamblado para monitoreo sin confundir la versión registrada con la desplegada.
- CI y pruebas de bootstrap; ecosistema Dhole 1.67.0 → 1.68.0.

## [0.3.0] - 2026-11-16 (DH-183 · Operations backend foundation)

- MINOR: operaciones manuales con IDTRA transaccional y primer estado de Aperturas, arquitectura por capas análoga a Config.
- Pool de equipos multiempresa, capacidad y asignación automática ponderada; bloqueos PostgreSQL y auditoría de eventos duraderos.
- Documento/versión/Storage y cola de extracción preparada; la ejecución del parser DataExtraction/AI y validación humana queda para la fase contractual.
- SignalR por expediente autorizado y replay REST sanitizado; no se difunden datos comerciales a Clients.All.
- Migración aditiva preservando operations_outbox/inbox, pruebas iniciales de validación y versión global Dhole 1.67.0.
- Candidato en rama intermedia: dotnet build/test, migraciones y staging pendientes; sin promoción ni despliegue a producción.


## [0.2.0] - 2026-11-14 (API Manager discovery)

- MINOR: inventario de rutas Operations solo para integraciones autenticadas; conserva idempotencia de eventos y SignalR.
- Global Dhole 1.56.0.

# Changelog

## [0.25.1] - 2026-11-25 · DH-20261125-OPS-PICKUP-COMPLETENESS

- PATCH: contacto y ventana de recolecta no forman parte de completitud de apertura; se conservan los datos históricos y la validación de dirección y puntos. Prueba FTL EXW sin contacto ni ventana.


## [0.25.0] - 2026-11-25 · DH-20261125-OPS-PRICING-PARITY

- MINOR: contrato de apertura v3 compatible con Pricing: POD opcional marítimo, excluido aéreo/terrestre; WHS FCA y puntos de recolecta/entrega. Mantiene reglas v2 e históricas.


## [0.24.0] - 2026-11-25 · DH-20261125-OPS-OPENING-VALIDATION

- MINOR: validación obligatoria en creación manual de compatibilidad de embarque, terminales declaradas, equipos, muellaje, peso estimado, dimensiones aéreas, volumen e Incoterm.
- Preserva la política histórica de expedientes y el peso real de Coordinación Origen. Candidato pendiente de CI y staging.


## [0.1.2] - 2026-11-13

- PATCH DH-20261113-OPERATIONS-NO-FLAGS-128: elimina la condición por variable `DHOLE_OPERATIONS_PRODUCTION_ENABLED` que omitía el despliegue de master.
- Staging (`develop`) y producción (`master`) ejecutan build, deploy y comprobación de salud automáticamente, como DholeConfigService, sin habilitación manual.
- Añade CI de regresión que rechaza flags de despliegue en Operations. Mantiene REST, SignalR, Redis Streams y Outbox/Inbox; versión 0.1.1 → 0.1.2, ecosistema 1.46.2 → 1.46.3.
- El despliegue de producción procede solamente tras promoción autorizada del release a master.


## [0.1.1] - 2026-11-12

- PATCH DH-20261112-OPERATIONS-STAGING-127: habilita el workflow automático de staging al integrar en `develop`, igual que DholeConfigService; el despliegue de producción permanece sujeto a la compuerta de autorización.
- Sin cambios de contratos públicos, Outbox, Inbox, SignalR ni REST. Componente 0.1.0 → 0.1.1 y ecosistema 1.46.1 → 1.46.2.
- Requiere validación de infraestructura y prueba de readiness en staging antes de promover a `master`.


## [0.1.0] - 2026-11-12

- Inicializa DholeOperationsService a partir de la arquitectura de DholeConfigService (.NET 10), con proyectos por capas y pruebas.
- Configura Dockerfiles, CI y workflows de despliegue independientes para develop/staging y master/producción, con aprobación de entorno.
- Añade cimientos realtime: SignalR, Redis Streams, persistencia Outbox/Inbox, idempotencia y replay REST.
- Versión del ecosistema 1.46.1; componente 0.1.0. Versión inicial candidata: CI y staging pendientes; producción no autorizada.
