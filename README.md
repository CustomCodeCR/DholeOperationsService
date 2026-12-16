# DholeOperationsService

Servicio de operaciones del ecosistema Dhole, basado en la arquitectura de DholeConfigService, sin replicar su lógica de negocio.

## Proyectos
`Dhole.Operations.Api` (REST/gRPC/SignalR), `Application` (CQRS), `Contracts` (DTO/protobuf), `Domain` (Outbox/Inbox), `Infrastructure` (Redis), `Persistence` (PostgreSQL EF Core) y `Workers` (Outbox/Inbox). Incluye pruebas unitarias y de integración.

## Desarrollo
```bash
dotnet restore DholeOperationsService.slnx --configfile NuGet.Config
dotnet build DholeOperationsService.slnx -c Release --no-restore
dotnet test DholeOperationsService.slnx -c Release --no-build
```

## Entornos y seguridad
- `develop` despliega automáticamente en staging como DholeConfigService, con los recursos del entorno disponibles.
- `master` despliega automáticamente en producción tras integrar un release validado, al igual que DholeConfigService, sin flags de habilitación.
- Se usan los runners self-hosted y la infraestructura de DholeSystem. Los servicios se definen en el overlay `deploy/docker-compose.operations.yml`.
- Previo al despliegue se requiere PostgreSQL DB `dhole_operations`, Redis, JWT y las variables compartidas del servidor.
- El Gateway externo `/api/operations` se integra separadamente en DholeApiGateway cuando se autorice.
- No modificar ni usar `main`.

API: `/health`, `/ready`, `/hubs/operations`, `/api/operations/realtime/events`, gRPC en 8081. Autenticación JWT para realtime y datos. Redis Streams + Outbox/Inbox idempotente permiten sincronización desde REST.


## Operations 2027 candidate
- `OperationsWorkflow2027:Enabled` and `OperationsItinerary:Enabled` jointly gate stage preparation and actual itinerary/destination execution. Defaults are false unless explicitly configured in the environment.
- `OperationsClosure:Enabled` gates mutation of independent closure approvals. The read-only readiness endpoint reports blockers. Keep execution disabled until coordinated staging validation, Config destination profiles and actual Auth memberships are verified.
- The migration preserves existing IDTRAs and adds immutable approval receipts and per-leg destination evidence. Do not enable the worker without matching API/Auth versions and authorized team membership. Existing approved origin transfer rules remain independently gated.
