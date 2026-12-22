CREATE SCHEMA operations;
CREATE TABLE operations.operations_quote_discrepancy_reviews(id uuid PRIMARY KEY,differences_json jsonb NOT NULL);
INSERT INTO operations.operations_quote_discrepancy_reviews VALUES
('00000000-0000-0000-0000-000000000001','[{"Field":"equipment","Label":"Equipos","Quoted":"1","Current":"2","Status":"CHANGED","CatalogChange":{"OriginalId":"00000000-0000-0000-0000-000000000010","RequestedId":"00000000-0000-0000-0000-000000000011"},"EquipmentWeightDraft":[{"EquipmentTypeId":"00000000-0000-0000-0000-000000000012","UnitWeightsKg":[10.123456789,0,10.123456789]}],"ConfirmedCostIds":["a","a"]},{"Field":"cargo","Label":"Carga","Quoted":null,"Current":"new","Status":"CHANGED","AdditionalCost":{"Description":"cargo","SupplierName":"s","Area":"origin","CurrencyCode":"USD","CostDetailType":"fee","ChargeBasis":"unit","Quantity":1.5,"UnitCost":2.123456789},"CargoDraft":[{"Quantity":2,"GrossKg":4.5,"LengthCm":1,"WidthCm":2,"HeightCm":3,"IsStackable":false,"UnitType":"Box","AirFactor":null}]}]'),
('00000000-0000-0000-0000-000000000002','[{"Field":"unknown","Future":true}]'),
('00000000-0000-0000-0000-000000000003','[]'),
('00000000-0000-0000-0000-000000000004','[{"Field":"nullable","ConfirmedCostIds":null,"CatalogChange":null,"CargoDraft":[],"EquipmentWeightDraft":[]}]'),
('00000000-0000-0000-0000-000000000005','{"not":"an array"}');
