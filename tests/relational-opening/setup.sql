CREATE SCHEMA operations;
CREATE TABLE operations.operations_cases(id uuid PRIMARY KEY, opening_data_json jsonb NOT NULL, version bigint NOT NULL);
INSERT INTO operations.operations_cases VALUES
('00000000-0000-0000-0000-000000000001',
'{"shipmentType":"FCL","transportType":"MARITIME","pol":"Shanghai","polCatalogId":"00000000-0000-0000-0000-000000000012","polTerminalType":"CY","poe":"Panamá","pod":null,"packageCount":"001.250","actualWeightValue":1.23456789,"isImo":false,"invoiceReferences":["A","A","B"],"invoiceReference":"C","shippers":["00000000-0000-0000-0000-000000000021"],"consignee":null,"contactIds":[],"equipment":[{"equipmentType":"40HC","quantity":2,"equipmentCatalogId":"00000000-0000-0000-0000-000000000031"}],"equipmentUnits":[{"equipmentId":"00000000-0000-0000-0000-000000000041","containerNumber":"ABC","weightValue":"5.25","weightUnit":"KG","dangerousGoods":true}],"pickupLocations":[{"address":"Origen","latitude":9.1,"longitude":-84.1,"cargoCondition":"FiscalCargo"}],"deliveryLocations":null}',1),
('00000000-0000-0000-0000-000000000002',
'{"pol":"original","originDetails":{"pol":"conflict","invoiceReference":"old"},"equipment":[{"quantity":1,"unitConditions":[{"future":true}]}],"unknownVendor":{"x":1},"packageCount":"","notify":"legacy"}',1),
('00000000-0000-0000-0000-000000000003','{"equipment":[3],"contactIds":["x",{"unexpected":true}],"invoiceReferences":null}',1),
('00000000-0000-0000-0000-000000000004','[]',1);
