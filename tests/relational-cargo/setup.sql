-- Synthetic schema; never run this fixture against a real database.
CREATE SCHEMA operations;
CREATE TABLE operations.operations_cases(id uuid PRIMARY KEY, cargo_detail_json jsonb, version bigint NOT NULL);
INSERT INTO operations.operations_cases VALUES ('00000000-0000-0000-0000-000000000001',
'{"Modality":"LCL","AirFactor":6000,"ConfirmedAtUtc":null,"ConfirmedBy":null,"Lines":[{"Id":"00000000-0000-0000-0000-000000000011","EquipmentId":null,"CabysCode":null,"CabysDescription":null,"CommercialDescription":"Carga","PackageTypeId":null,"PackageCode":"BOX","PackageName":"Caja","Quantity":3,"Gross":{"Value":1.23456789,"Unit":"KG","IsTotal":false},"Net":null,"Volume":null,"Size":{"Length":1,"Width":2,"Height":3,"Unit":"M"},"Stackable":true}]}',1);
