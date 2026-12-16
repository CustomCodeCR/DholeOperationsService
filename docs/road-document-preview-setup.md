# Road document previews — bundled sanitized templates

The original Word layouts are preserved in `src/Dhole.Operations.Api/Templates/Road/`. All example shipment values and personal metadata were removed before the templates were added to Git. The empty trailing section of the Carta Porte was removed so it prints as one page. Logos, table geometry and the first page's dimensions remain unchanged.

SHA-256:
- `carta-porte.docx`: `5af929c976ad3c236d819dcfbbb07cc1e4aa6c28d52950a5509e3d670c4a5a90`
- `manifiesto.docx`: `6ce6d5cc7aae002fdbdcef3164f4b062241eeb12265fd8e55b47502cc9b1104f`

The API publishes these files with its .NET output and Docker image. The binder validates the exact template hash before rendering. No host template directory, private example file, or manual template enablement variables are required. The existing OperationsDocuments feature flag and case/document ACL remain enforced. The staging runtime gate checks both pinned files and performs actual PDF conversion of the clean forms.

Draft rendering is not official issuance. Version-bound snapshots, GCF hierarchy, case ownership and source data remain enforced. Official issuance, protected immutable registration and authenticated staging downloads require separate acceptance. Do not label a draft as official.

Run the existing build/test pipeline, then `bash scripts/verify_road_preview_runtime.sh <operations-api-container-id>`. Test authenticated Word/PDF downloads for individual and grouped manifests using synthetic data before promotion. Never commit populated documents or operational customer/driver data.

## Layout fidelity

The binder fills original value runs or copies the existing paragraph-mark run properties when no run survives sanitation. It does not override font family, size, bold, paragraph alignment, table geometry, spacing or tab stops. Static title and legal wording are retained. Draft copy labels change only their text. The original Word assets remain fingerprint-pinned. The Linux renderer installs Carlito/Caladea metric-compatible substitutes for Calibri/Cambria alongside Liberation fonts; these are not the original Microsoft fonts and exact visual equivalence to Microsoft Word still requires comparison against the original source and licensed matching fonts. The structural unit test checks geometry, run styles and static text for both forms. Authenticated visual acceptance remains required.
