# Recotización operativa integrada — contrato de implementación

## Objetivo

El IDTRA conserva la QUO aceptada como línea base inmutable. Origen/Destino registran las condiciones operativas reales y una propuesta comercial independiente. Pricing recibe una sola solicitud vigente por IDTRA, opción QUO y revisión base, con versiones incrementales de los cambios. No se cambia la QUO aceptada ni se considera cotizado un rubro propuesto.

## Permisos

- Gerencia logística, Jefatura de Operaciones y SuperAdmin: todos los rubros y campos propuestos del expediente autorizado.
- Origen: Incoterm, modalidad y tipo de embarque propuestos, POL y ruta de origen, recolecta, agente, flete y sus costos, sujeto al equipo/etapa autorizados.
- Destino: POE/POD, entrega, cargos de destino; validación de país, equipo y etapa. Cambios transversales requieren revisión de coordinación/jefatura.
- Autorización de lectura y escritura por empresa, expediente y acción en API. No ampliar acceso a ventas, márgenes, CRM ni modificación directa de Pricing. Mantener scopes y realtime existentes.

## Propuesta independiente del estado operativo

Capturar en el tab QUO (controles DH existentes) el antes y después de modalidad, tipo de embarque, Incoterm, POL/POE/POD (catálogo y país), proveedores, flete y servicios. Permitir añadir/eliminar propuestas de rubros no cotizados con categoría/área, proveedor, moneda de catálogo, base de cobro, cantidad, costo unitario, costo total, motivo y adjuntos opcionales. Usar importes decimales y comparar importes totales con igual moneda/unidad/cantidad. No sumar monedas distintas.

EXW requiere punto/dirección de recolecta, contacto y detalle de costo (o pendiente explícito si aún no confirmado). No inventar un costo cero. Al pasar de marítimo a aéreo, pedir información de carga y peso cobrable; no reutilizar contenedores/flete marítimo como si fueran costos aéreos. Identificar costos previos como sujetos a recotización; no borrarlos.

## Semáforo y envío

Verde: sin diferencias comerciales confirmadas y datos requeridos conciliados. Amarillo: diferencias aisladas de costos, datos permitidos pendientes, revisión parcial. Rojo: cambio de Incoterm, modalidad/embarque, POL/POE/POD, servicio crítico de recolecta/entrega, o umbral configurable de costos distintos (propuesta inicial: seis, es decir más de cinco). Otros motivos bloqueantes conservan su regla vigente. Rojo se mantiene durante recotización y espera de cliente; enviar no lo convierte en verde. HOLD comercial debe bloquear en API las transiciones incompatibles (no confundir color de UI con estado efectivo), sin detener actividades operativas permitidas ni eliminar trazabilidad.

Guardar cada cambio en una propuesta persistida. Al confirmar un cambio estructural o alcanzar el umbral, generar/actualizar automáticamente una única solicitud consolidada. Permitir envío anticipado explícito de un ajuste menor. Los cambios incompletos disparan alerta y validación de datos, sin enviar una propuesta fingidamente completa. Cambios posteriores a una solicitud abierta actualizan su revisión, notifican a Pricing y exigen refrescar el borrador comercial; no crear solicitudes duplicadas. Mantener historial de versiones y de quién confirmó cada dato.

## Contrato entre servicios

El consumidor actual operations.pricing-review.requested.v1 guarda solicitudes inmutables por UUID y una razón de máximo 2000 caracteres; no soporta actualizar el mismo UUID con diferencias nuevas. Para el flujo completo, diseñar versión de contrato aditiva con requestId estable, requestRevision monotónica, caseId, companyId, quoteId, acceptedOptionId, commercialRevision, severidad, tipo (ajuste/recotización integral), cambios estructurados con valores originales/propuestos, líneas de costo identificadas, rubros nuevos, motivo y actor. Persistencia y Outbox atómicos; Inbox idempotente por ID/revisión; rechazar revisiones obsoletas, validar la opción aceptada y empresa. Proyección estructurada en Pricing con link a QUO/IDTRA, sin depender de texto truncado. Notificación a equipo Pricing autorizado mediante Notifications; evitar correo/notificación duplicados por revisión.

Pricing usa el wizard de modificación existente. Si el cambio es integral, recalcular ruta, modalidad, Incoterm, servicios, flete, costos y venta, margen e impuestos; aplicar aprobación comercial vigente. No aprobar automáticamente ni aceptar por cliente. Cuando se aprueba y el cliente acepta, publicar resultado versionado; Operations conserva IDTRA y QUO original en historial, vincula nueva revisión, concilia los datos y reconfigura etapas/equipo de manera controlada, evitando nuevas aperturas duplicadas. Si se rechaza, mantener alerta y estado de revisión. Si llega una revisión antigua, no limpiar cambios nuevos.

## Estado del candidato

Implementado en rama: comparación de costos persistidos junto a datos del trámite; reconocimiento de recolecta nueva confirmada; clasificación de cambio estructural y seis costos; alerta roja durante revisión; envío consolidado manual usando contrato v1 existente (límite de razón, no duplicar solicitudes abiertas). Los casos ambiguos siguen protegidos.

Pendiente obligatorio antes de habilitar el flujo integral (fuera del release autónomo de comparación y revisión manual): editor de propuesta independiente (tras apertura validada), alta de rubros adicionales y recolecta, contrato estructurado versionado Pricing/Operations, actualización automática de solicitud pendiente, notificaciones de Pricing, HOLD server-side y resolución tras aprobación/aceptación; pruebas de integración, migración si aplica, CI, staging, ACL, dos sesiones SignalR, regresiones y auditoría. No presentar el release autónomo como recotización integral automática terminada. El semáforo es informativo hasta implementar HOLD server-side. El envío manual v1 tiene límite de 2000 caracteres y no admite enmiendas a solicitudes abiertas.

## Aceptación

1. QUO FOB marítima Shanghai–Caldera: proponer EXW aérea Shanghai–San José. Recolecta nueva, datos y costo capturados. Alerta roja inmediata y solicitud integral única con todas las diferencias. QUO anterior intacta.
2. Guardar uno a cinco cambios aislados: alerta amarilla y envío anticipado permitido; al sexto, alerta roja y creación/actualización automática de una única solicitud.
3. Cambiar flete, puerto o agente; verificar moneda, valores, motivo, área y usuario. Añadir costo no cotizado sin asignarlo al importe cotizado.
4. Guardar cambios mientras Pricing revisa: nueva versión de la misma solicitud, sin pérdida ni duplicados; resultado de una revisión antigua no libera el HOLD.
5. Origen no puede cambiar cargos de Destino y viceversa; perfiles de liderazgo sí pueden en expediente abierto autorizado. Probar revocación y aislamiento entre empresas.
6. Reintentos, concurrencia, recuperación tras desconexión, historial y actualización SignalR de ambos módulos. Aceptación de nueva QUO no crea otro IDTRA.
