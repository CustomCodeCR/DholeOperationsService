# Incremento de lectura relacional EF Core

El GET autorizado de mercancías puede reconstruir su respuesta desde la vista relacional únicamente bajo OperationsRelational:CargoReadEnabled (false por defecto). Se conserva el resultado de la consulta autorizada original. La lectura relacional parametrizada exige identidad, versión del expediente, conciliación matched y equivalencia JSONB tanto con la fuente actual como con la fuente ya leída. Si no coincide, el resultado original permanece intacto. Los errores de base de datos permiten retorno a la fuente original y no exponen datos. No se habilita automáticamente ni se cambia el contrato HTTP.

OpeningAsync es un adaptador preparatorio no conectado a una ruta; las proyecciones parciales no son elegibles. No se ha realizado el cambio de fuente de verdad ni el mapeo EF tipado definitivo de todas las entidades.

La regresión usa PostgreSQL con migraciones EF Core e incluye selección deshabilitada, coincidencia, versión antigua, fuente diferente y representación parcial. Antes de habilitar en cualquier ambiente, validar permisos SQL del rol de aplicación y realizar pruebas de acceso, carga, conciliación sobre base restaurada y rollback. Rollback inmediato de lectura: false. No eliminar los JSONB.
