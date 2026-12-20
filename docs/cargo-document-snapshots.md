# Documentary cargo contract (7.22.0 candidate)

Operations owns the physical cargo and the documentary payload. Storage owns immutable file
artifacts only. Existing official layouts and draft renderers are untouched. No official issuance
is enabled by this contract.

`GET /api/operations/cases/{id}/documents/v2/cargo-snapshots?kind=...` returns the current
projection, fingerprint, latest revision and authorized immutable history. Use
`?snapshotId=...` to retrieve an authorized historical envelope. A master uses the persisted
consolidation membership for the anchor company, not browser-provided child IDs; a country master
uses the anchor's destination country. Access to every included and historical IDTRA is checked.
The aggregate rejects duplicates and oversize data; cancelled cases are excluded from master
membership. Unknown historical detail remains unknown. No dimensions are added together; physical,
volumetric and chargeable weights are separate; chargeable master totals are sums of individual IDTRA
chargeable weights only when all are known. CABYS is not a tariff classification.

`POST` on the same path takes `kind, expectedFingerprint, expectedVersion, requestId`.
Preparation snapshots are append-only, idempotent and concurrency checked. A new revision is needed
when the canonical cargo fingerprint changes. Each snapshot stores capture actor, UTC time, version,
payload and SHA-256. Null template identity means preparation only, not a document issued from a
template. Compare historical fingerprints with current projection to identify potential staleness.
The data entity has no update/delete API; the database rejects updates/deletion. Legacy document
versions carry no fabricated snapshot.

The future server-side official renderer must load the authorized projection under a consistent
transaction, validate modality and mandatory template-specific fields, use an approved template
identity/version and content SHA-256, capture through `CaptureForIssuance`, render from that exact
envelope, upload to protected Storage, verify the artifact checksum and immutable artifact ID, and
insert the snapshot and OperationsDocumentVersion with `CargoSnapshotId` and
`StorageArtifactVersionId` in the registration transaction. Never attach a preparation to an
unverified user-uploaded file. Storage/Operations retries must reuse the upload and generation
request identity. New issuance is deliberately unavailable until approved template validation and
renderer integration exist. Existing draft preview paths are not issuance paths.
