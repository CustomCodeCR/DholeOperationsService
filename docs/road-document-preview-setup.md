# Road document preview — controlled deployment

The generator uses the exact previously supplied originals, not a substitute layout. Both preview formats are non-official; the existing issuance guard remains disabled. No sample customer or driver data belongs in Git.

## Provisioning (staging first)

1. Obtain the original binary files from the authorized document owner:
   - CARTA PORTE 13018.docx — SHA-256 `efaa58d4489df2c82af8d45be5be9febc74757ea2d90ea83e15a0030cd23cf51`
   - MANIFIESTO DE CARGA 13018.docx — SHA-256 `be0af6d14bbb9053817f7a8db79ad7985b829bf5799b2f36c7e934bd5fab39d9`
2. Store the exact original bytes in a dedicated, access-controlled, environment-specific directory on the staging Docker host. Name them `carta-porte.docx` and `manifiesto.docx`. Configure `OPERATIONS_ROAD_TEMPLATE_DIR` to that directory via the existing environment provisioning mechanism. The Operations API mounts it read-only at `/run/dhole-road-templates`. Do not mount the main configuration or credentials directory.
3. Review both originals and their generated samples for residual customer/driver data in ALL document parts, including headers, footers, comments, hidden text, properties, images and embedded parts. The binder does not scrub all untouched parts. If residual data remains, stop and arrange a verified sanitized template and a new approved fingerprint. Do not edit the hashes merely to bypass this check.
4. Confirm `OPERATIONS_DOCUMENTS_ENABLED=true` for staging. Only after review, set `OPERATIONS_ROAD_REVIEWED_ORIGINALS=true` in staging. The default is false.
5. Confirm the exact layout in Word and PDF (fonts, wrapping, fixed heights, totals, pagination, all parties and vehicles, multi-country and multi-cargo manifests). Set `OPERATIONS_ROAD_REVIEWED_PDF_LAYOUT=true` only after the renderer/layout is approved. The default is false.
6. Recreate the API using the normal staging deployment pipeline; no production activation is authorized.

## Acceptance tests

- Authorized owner saves a draft containing incomplete approvals, downloads Word and PDF, sees BORRADOR; missing monetary amounts remain blank.
- CP Panama/external is not generated as an own CP.
- Unauthenticated or unauthorized user cannot obtain any document, including aggregated manifests.
- Outdated case, draft or consolidation snapshot returns conflict rather than silently printing changed data.
- Master / country / child use the real active GCF hierarchy and complete authorized cargo set; counts/weights reconcile without duplicated cargo.
- Different carrier/vehicle values are not arbitrarily printed as shared values.
- A missing template, mismatched fingerprint or disabled review gate returns a controlled error. No substitute format or download of JSON under a DOCX/PDF name.
- PDF is generated from the same DOCX bytes, with separate profile, bounded concurrency/time and file size; no arbitrary upload conversion.
- Realtime changes invalidate the existing views, without replacing local dirty drafts.

## Still required before official issuance

Protected immutable issuance/version history, current full issuance checks, authorizations, visual proof, deployment validation and audit/outbox integration. Never change official issuance readiness merely because preview CI passes.

## Runtime prerequisite gate

After deployment, `bash scripts/verify_road_preview_runtime.sh <operations-api-container-id>` validates the effective flags, exact template hashes and converter availability without disclosing contents. The staging workflow fails if any prerequisite is missing. This check does not substitute for authenticated Word/PDF downloads or layout approval.
