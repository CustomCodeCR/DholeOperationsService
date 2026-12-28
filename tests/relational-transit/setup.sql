CREATE SCHEMA operations;
CREATE TABLE operations.operations_case_stages(id uuid PRIMARY KEY, transit_tracking_json jsonb, version bigint NOT NULL);
INSERT INTO operations.operations_case_stages VALUES
('00000000-0000-0000-0000-000000000001','{"Observations":[{"RequestId":"00000000-0000-0000-0000-000000000011","Status":"IN_TRANSIT","Location":"Panama","OccurredAt":"2026-12-22T09:00:00-06:00","NextUpdateAt":null,"Kind":"TRACKING","Detail":"En tránsito","Reference":null,"ActorId":"00000000-0000-0000-0000-000000000021","LegacyEta":null},{"RequestId":"00000000-0000-0000-0000-000000000012","Status":"DELAYED","Location":"CR","OccurredAt":"2026-12-22T16:00:00+00:00","Kind":"DELAY","Detail":"Cambio","ActorId":"00000000-0000-0000-0000-000000000021"}],"LegacyArrivalAt":null,"ArrivalEvidence":null,"LegacyEta":"2026-12-25T10:00:00+00:00","OriginReview":{"Fingerprint":"abc","ReviewedAt":"2026-12-22T08:00:00-06:00","ReviewerId":"00000000-0000-0000-0000-000000000031","Reason":null}}',1),
('00000000-0000-0000-0000-000000000002',NULL,1),
('00000000-0000-0000-0000-000000000003','{"Observations":[],"Future":{"x":true}}',1);
