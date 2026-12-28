# Aperturas and Origen — typed shadow increment

Scope: candidate-only extension of PR #397, no integration or migration on staging/production. No change to UI, APIs, Dynamics, domain validators, ACL, realtime, IDTRA, QUO, EF legacy entities or existing equipment/service/document tables.

## Verified source contracts

- ManualCreateView.buildOpeningData spreads the form, which includes string-valued packageCount, dimensions and weights; CaseStore automatic acceptance serializes decimal amounts and string catalogue references. Both wire types are legitimate. Empty strings and JSON null must not become zeros. Original numeric string spelling is retained in *_wire columns while typed numeric values are queryable.
- OperationsOriginDetails.ReadShared overlays selected legacy originDetails fields, canonicalizes carrier/warehouse aliases and normalizes volume. This projection is *not* a license to merge historic conflicting keys; originDetails remains unmapped evidence until the real variants are profiled.
- Manual opening drafts are separate workspaces; they do not allocate IDTRA. Their payload_json is not touched by this increment.
- ManualCreateView uses shippers array, consignee/notify scalar, contactIds array and legacy contactReferences. Preserve order, duplicates, null, missing and empty arrays independently.
- OperationsCargoDetail.EquipmentFor resolves physical units by persistent equipmentId or deterministic legacy slot; case equipment group rows have different semantics. Preserve both equipment and equipmentUnits order/IDs, and do not create extra IDs or duplicate source groups in existing tables.
- CaseStore automatic payload includes immutable quote identity, cost reconciliation and service/equipment references; existing quote links, accepted snapshots and service lines remain unmodified.

## Shadow model
- operations_case_opening_details: typed named scalar columns, presence keys, per-array presence/null metadata. Dates/instant wire text retained pending historical format/time-zone audit; external catalog/CRM/QUO references stored as original string (including legacy empty strings), not fabricated cross-service FKs. Existing case CompanyId/account/IDTRA/UUID unchanged.
- operations_case_opening_routes: one row per POL/POE/POD role, name/catalog reference/code/terminal type and original key presence.
- operations_case_opening_parties: ordered shipper/contact rows and single consignee/notify rows. Independent legacy contactReferences retained in header.
- operations_case_opening_invoice_references: ordered invoice references, duplicates preserved. Independent singular invoiceReference retained.
- operations_case_opening_equipment: distinguish planned groups and physical unit rows through source_key; original ID/reference, quantities, flags and measurements. Historical unitConditions or unknown keys remain explicitly unmapped within row.
- operations_case_opening_points: ordered pickup/delivery points with coordinates and cargo condition/billing party.
- unmapped_payload is the exact remaining JSON fragment only, not a second authoritative operational document. Unknown or mismatched shapes are not erased or falsely counted as fully normalized. No EAV storage of known fields. Incompatible arrays remain intact in residual.
- opening_relational_payload reconstructs every source key, JSON type, array position, duplicate and value. opening_relational_reconciliation distinguishes matched (fully covered), partial (exact but residual remains), blocked (non-object root), pending (no projection), stale (mismatch). Never accept partial as complete for cutover. Original opening_data_json is never updated by this migration. A reconstruction error aborts the projection transaction.
- Numeric text that cannot be parsed remains available as wire text, with NULL typed numeric, not zero. No extra semantic validation or rule changes. Before cutover profile numeric wire errors and date formats; require resolution or explicit approved semantics.

## Operational safety
Trigger exists but dual_write=false. No backfill at migration start. Backfill by UUID ordered row lock, bounded 1..1000, idempotent, client retains committed cursor; repeat full sweeps after writers drain. Enable only on restored clone after privilege/role checks. Write/backfill functions are not PUBLIC executable; grant only actual service/migration DB roles after approval (verify owner and permissions of trigger path before enabling). Reconciliation is same-transaction; unexpected mismatch raises, preventing an incorrect committed projection. Rollback disable flag and retain all tables; EF Down blocked. No automatic deletion of source column. Keep legacy reads authoritative.

CI fixtures include manual number strings, precise decimal, null/absent/empty fields, route refs, duplicates, physical equipment IDs, address points, historical nested conflicts, unknown extensions, malformed arrays/nonobject root, batch replay and transactional rollback. CI uses synthetic isolated PostgreSQL 16. Production-like clone, cross-session concurrency, role grants, lock/WAL budget and exact invariant checks remain mandatory. Remaining work: nested origin variants, typed dates, remaining dynamic keys, draft payload, per-unit weights, transit and destination scopes, read adapters, central release coordination.
