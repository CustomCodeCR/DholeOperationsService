CREATE SCHEMA operations;
CREATE TABLE operations.operations_case_stages(id uuid PRIMARY KEY,destination_common_json jsonb,version bigint NOT NULL);
CREATE TABLE operations.operations_itinerary_legs(id uuid PRIMARY KEY,destination_draft_json jsonb,destination_execution_json jsonb,version bigint NOT NULL);
CREATE TABLE operations.operations_case_equipment_lines(id uuid PRIMARY KEY,unit_weights_kg_json jsonb NOT NULL);
INSERT INTO operations.operations_case_stages VALUES
('00000000-0000-0000-0000-000000000001','{"panama:hub":{"fields":{"PA_TI_NUMBER":"TI001","PA_ZLC_APPLIES":"true","REG_TAX_AMOUNT":"12.340","CUSTOMS_RELEASE_DATE":"2026-12-22"},"units":[{"number":"ABCD","start":"2026-12-22","counting":"calendar","authorizedDays":10,"conditionDocumentId":"00000000-0000-0000-0000-000000000031","plannedReturn":null,"actualReturn":null,"returnLocationId":null,"proofId":null}],"savedAt":"2026-12-22T09:00:00-06:00","validated":false,"labels":{"PA_TI_NUMBER":"TI local"},"tax":{"reference":"T1","amount":12.340,"currencyId":"USD","requestedAt":"2026-12-21","paidAt":"2026-12-22","paymentReference":"P1","documentId":"00000000-0000-0000-0000-000000000031","confirmedBy":"00000000-0000-0000-0000-000000000032","confirmedAtUtc":"2026-12-22T09:00:00-06:00"}},"final:cr":{"fields":{"CR_DUA_ANTICIPATED_NUMBER":"DUA1","CUSTOMS_STATUS":"DONE"},"units":[],"savedAt":"2026-12-22T15:00:00Z","validated":true,"labels":null,"tax":null}}',1),
('00000000-0000-0000-0000-000000000002','{"regional":{"fields":{"REG_BORDER_NUMBER":"B1","FUTURE_FIELD":"keep"},"units":[],"savedAt":"2026-12-22T15:00:00Z","validated":false}}',1),
('00000000-0000-0000-0000-000000000003',NULL,1),
('00000000-0000-0000-0000-000000000004','{"x":{"fields":{},"units":[],"savedAt":"2026-12-22T15:00:00Z","validated":true,"future":1}}',1);
INSERT INTO operations.operations_itinerary_legs VALUES
('00000000-0000-0000-0000-000000000011','{"ProfileId":"00000000-0000-0000-0000-000000000041","ProfileVersion":7,"fields":{"CUSTOM_DEFINED_1":"draft"}}','{"ProfileId":"00000000-0000-0000-0000-000000000041","ProfileVersion":7,"fields":{"CUSTOM_DEFINED_1":"completed"},"evidence":"receipt","completedBy":"00000000-0000-0000-0000-000000000032","completedAtUtc":"2026-12-22T09:00:00-06:00"}',1),
('00000000-0000-0000-0000-000000000012',NULL,'{"future":true}',1);
INSERT INTO operations.operations_case_equipment_lines VALUES
('00000000-0000-0000-0000-000000000021','[123.456789,0,123.456789,null]'),
('00000000-0000-0000-0000-000000000022','[]'),
('00000000-0000-0000-0000-000000000023','["legacy",3]');
