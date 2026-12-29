using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

/// <summary>Common execution is separate from country profile metadata and commercial quotation.</summary>
public static class OperationsDestinationCommonPolicy
{
    public sealed record Field(string Code, string Label, string Kind, int Phase);
    public sealed record Unit(string Number, DateOnly? Start, string? Counting, int? AuthorizedDays,
        Guid? ConditionDocumentId, DateOnly? PlannedReturn, DateOnly? ActualReturn, Guid? ReturnLocationId, Guid? ProofId);
    public sealed record Progress(Dictionary<string,string> Fields, Unit[] Units, DateTimeOffset SavedAt, bool Validated, Dictionary<string,string>? Labels = null, TaxPayment? Tax = null, string? OperationalStatusCode = null);
    public sealed record TaxPayment(string Reference,decimal Amount,string CurrencyId,DateOnly RequestedAt,DateOnly PaidAt,string PaymentReference,Guid DocumentId,Guid ConfirmedBy,DateTimeOffset ConfirmedAtUtc);
    public sealed record Scope(string Key, Guid StageId, Guid? LegId, string Country, string Kind, string Transport,
        Guid? TerminalId, string? TerminalLabel, DateTimeOffset? Eta, DateTimeOffset? Arrival,
        Guid? NoticeStageId, bool NoticeUnambiguous, bool Warehouse, bool Deconsolidation, bool Discharge, bool Customs, bool Delivery,
        bool Equipment, bool ExplicitEquipmentAssociation, string[] EquipmentNumbers, int? QuotedDays, string[] Addresses, string[] ContactIds, int? ExpectedPackages = null, string[]? PanamaRequired = null, LocalService[]? LocalServices = null, string? RegionalFromCountry = null, bool RegionalPickup = false, string[]? RegionalPickupAddresses = null, bool RegionalMultimodal = false, bool RegionalTax = false, bool RegionalCrPartial = false, string? OutboundTransport = null);
    public sealed record LocalService(string Value, string Label);
    public sealed record DayStatus(int? Days, DateOnly? Expiry, int? Remaining, string Alert);
    public sealed record Check(string Code, string Title, bool Complete);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    // Regional execution is scoped to the six fully covered countries.
    // CR partial services and PA inventory require independent service authorization.
    public static bool RegionalCountry(string? country) => country is "GT" or "SV" or "HN" or "NI" or "CO" or "CW" or "BZ";
    public const string RegionalCrDepartment = "DESTINO_CR";
    public const string RegionalCrScope = "operations.destination.regional-cr";
    public static bool RegionalCrRoute(OperationsCase operation) =>
        operation.OriginCountryCode=="CR" && RegionalCountry(operation.DestinationCountryCode);
    public static bool RegionalCrPickup(OperationsCase operation,OperationsCaseServiceLine service) =>
        RegionalCrRoute(operation) && !service.RequiresPricingReview &&
        OperationsOpeningDraftPolicy.IsPickupService(service.ServiceCode,service.ServiceName);
    public static bool RegionalCrCustoms(OperationsCase operation,OperationsCaseServiceLine service) =>
        RegionalCrRoute(operation) && operation.DestinationCountryCode is ("GT" or "SV" or "HN" or "NI") && OperationsTransportOwnership.Transport(operation)=="ROAD" &&
        Code(service,"CUSTOMS_FOREIGN","EXPORT_CUSTOMS","CUSTOMS_EXPORT");
    public static bool RegionalCrApplicable(OperationsCase operation,IEnumerable<OperationsCaseServiceLine> services) =>
        services.Any(s=>RegionalCrPickup(operation,s)||RegionalCrCustoms(operation,s));
    public static bool IsRegional(Scope scope) => RegionalCountry(scope.Country) || scope.RegionalCrPartial;
    private static bool RegionalTransport(Scope scope) => scope.RegionalPickup || scope.Transport == "ROAD" || scope.Delivery || scope.Kind == "ENTRY_TRANSFER";
    public static bool RegionalExportService(OperationsCaseServiceLine service) => !service.RequiresPricingReview &&
        (OperationsOpeningDraftPolicy.IsPickupService(service.ServiceCode,service.ServiceName) || Code(service,"CUSTOMS_FOREIGN","EXPORT_CUSTOMS","CUSTOMS_EXPORT"));
    public static bool RegionalTaxService(OperationsCaseServiceLine service) => Code(service,"CUSTOMS_TAXES","TAX_PAYMENT","CUSTOMS_TAX_PAYMENT","DUTY_PAYMENT") ||
        !service.RequiresPricingReview && string.Equals(service.ServiceName.Trim(),"Pago de impuestos",StringComparison.OrdinalIgnoreCase);
    public static bool TaxRequest(Dictionary<string,string> fields,out decimal amount,out DateOnly requested)
    {
        amount=0;requested=default;
        if (!decimal.TryParse(fields.GetValueOrDefault("REG_TAX_AMOUNT"),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out amount) ||
            amount<=0 || amount>999999999999m || decimal.Round(amount,2)!=amount || Date(fields.GetValueOrDefault("REG_TAX_REQUEST_DATE")) is not { } date ||
            Id(fields.GetValueOrDefault("REG_TAX_CURRENCY")) is null || string.IsNullOrWhiteSpace(fields.GetValueOrDefault("REG_TAX_REFERENCE"))) return false;
        requested=date;return true;
    }
    public static bool TaxMatches(Progress progress) => progress.Tax is { } tax && TaxRequest(progress.Fields,out var amount,out var date) &&
        tax.Amount==amount && tax.RequestedAt==date && tax.Reference==progress.Fields["REG_TAX_REFERENCE"] && tax.CurrencyId==progress.Fields["REG_TAX_CURRENCY"];
    public static Progress Empty() => new(new(StringComparer.Ordinal), [], default, false);
    public static Dictionary<string,Progress> Read(string? json)
    {
        try { return string.IsNullOrWhiteSpace(json) ? new() : JsonSerializer.Deserialize<Dictionary<string,Progress>>(json, JsonOptions) ?? new(); }
        catch (JsonException) { return new(); }
    }
    public static string Serialize(Dictionary<string,Progress> data) => JsonSerializer.Serialize(data, JsonOptions);

    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s?.Trim() : node?.ToString();
    private static bool Code(OperationsCaseServiceLine row, params string[] codes) =>
        !row.RequiresPricingReview && codes.Contains(row.ServiceCode.Trim().ToUpperInvariant(), StringComparer.Ordinal);
    private static Guid? Id(string? raw) => Guid.TryParse(raw, out var id) && id != Guid.Empty ? id : null;
    private static DateTimeOffset? Instant(string? raw) => DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value) ? value : null;
    private static DateOnly? Date(string? value) => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    private static string[] Strings(JsonNode? node) => node is JsonArray a
        ? a.Select(Text).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : [];
    public static DateOnly LocalDate(DateTimeOffset now, string country) =>
        DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(country is "PA" or "CO" ? -5 : country == "CW" ? -4 : -6)).DateTime);

    public const string LocalExportKind = "LOCAL_EXPORT";
    public const string LocalExportKey = "local-export";

    // Export handling is a local responsibility, not a fictitious arrival or destination leg.
    public static bool CostaRicaExport(OperationsCase operation)
    {
        if (operation.OriginCountryCode != "CR" || string.IsNullOrWhiteSpace(operation.DestinationCountryCode) || operation.DestinationCountryCode == "CR") return false;
        var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        var shipment = (Text(opening["shipmentType"]) ?? operation.ModalityCode).Trim().ToUpperInvariant();
        var transport = OperationsTransportOwnership.Transport(operation);
        return transport == "MARITIME" && shipment is ("FCL" or "LCL") ||
            transport == "AIR" && shipment is ("AIR" or "AIRCONSOL" or "LCL");
    }

    public static bool PanamaExport(OperationsCase operation)
    {
        if (operation.OriginCountryCode != "PA" || string.IsNullOrWhiteSpace(operation.DestinationCountryCode) || operation.DestinationCountryCode == "PA") return false;
        return OperationsTransportOwnership.Transport(operation) is "MARITIME" or "ROAD" or "AIR";
    }
    public static bool LocalExport(OperationsCase operation,string country) =>
        country == "CR" ? CostaRicaExport(operation) : country == "PA" ? PanamaExport(operation) :
            RegionalCountry(country) && (country != "BZ" || OperationsOriginRouting.IsRegionalRoad(operation.ModalityCode, operation.OriginCountryCode, operation.DestinationCountryCode)) && operation.OriginCountryCode==country && !string.IsNullOrWhiteSpace(operation.DestinationCountryCode) &&
            operation.DestinationCountryCode!=country && OperationsTransportOwnership.Transport(operation) is ("MARITIME" or "ROAD" or "AIR");

    private static readonly string[] PanamaKinds = ["ZLC","TI","DMC","TRANSFER"];
    private static string[] PanamaRequired(IEnumerable<OperationsCaseServiceLine> services,string? route) =>
        PanamaKinds.Where(kind => kind switch {
            "ZLC" => services.Any(s=>Code(s,"ZONE_FREE","FREE_ZONE","ZONA_LIBRE","ZLC")) ||
                (route?.Contains("Zona Libre",StringComparison.OrdinalIgnoreCase) ?? false),
            "TI" => services.Any(s=>Code(s,"TI","INTERNAL_TRANSIT","CUSTOMS_TRANSIT")),
            "DMC" => services.Any(s=>Code(s,"DMC","DMC_ENTRY")),
            "TRANSFER" => services.Any(s=>Code(s,"TRANSFER","TRASPASO","LOCAL_TRANSFER")),
            _ => false
        }).ToArray();
    private static LocalService[] ServiceOptions(IEnumerable<OperationsCaseServiceLine> services) =>
        services.Select(s=>new LocalService(s.Id.ToString("D"),s.ServiceName)).ToArray();
    public static string[] ReferenceIds(string? value) => (value ?? "").Split(',',StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private static bool PanamaApplies(Scope scope,string kind,Dictionary<string,string> fields) =>
        (scope.PanamaRequired?.Contains(kind,StringComparer.Ordinal) ?? false) || fields.GetValueOrDefault("PA_"+kind+"_APPLIES")=="YES";

    public static Scope[] Scopes(OperationsCase operation, OperationsCaseStage stage, IReadOnlyCollection<OperationsItineraryLeg> legs,
        IReadOnlyCollection<OperationsCaseServiceLine> services, IReadOnlyCollection<OperationsCaseStage> stages)
    {
        if (OperationsItineraryPolicy.DestinationCountry(stage.DepartmentCode) is not { } country || (stage is not OperationsRoutingExecutionStage && !OperationsWorkflow2027Policy.SupportedDestination(country, operation)) ||
            stage.Status is ("SKIPPED" or "CANCELLED" or "SUPERSEDED")) return [];
        var opening = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        if(stage is not OperationsRoutingExecutionStage && stage.DepartmentCode==RegionalCrDepartment)
        {
            if(!RegionalCrApplicable(operation,services) || !Read(stage.DestinationCommonJson).ContainsKey(LocalExportKey) ||
                stage.Status=="WAITING_ARRIVAL" || legs.Any(l=>l.Status!="CANCELLED"&&l.DestinationStageId==stage.Id)) return [];
            var pickup=services.Any(s=>RegionalCrPickup(operation,s));
            var customs=services.Any(s=>RegionalCrCustoms(operation,s));
            var addressesForPickup=(opening["pickupLocations"] is JsonArray points ? points.OfType<JsonObject>().Select(x=>Text(x["address"])) : Array.Empty<string?>())
                .Append(Text(opening["pickupAddress"])).Where(x=>!string.IsNullOrWhiteSpace(x)).Select(x=>x!).Distinct(StringComparer.Ordinal).ToArray();
            return [new Scope(LocalExportKey,stage.Id,null,"CR",LocalExportKind,OperationsTransportOwnership.Transport(operation),
                null,null,null,null,null,false,false,false,false,customs,false,false,false,[],null,[],[],
                LocalServices:ServiceOptions(services.Where(s=>RegionalCrPickup(operation,s)||RegionalCrCustoms(operation,s))),
                RegionalPickup:pickup,RegionalPickupAddresses:addressesForPickup,RegionalCrPartial:true)];
        }
        var shipment = (Text(opening["shipmentType"]) ?? operation.ModalityCode).ToUpperInvariant();
        var units = opening["equipmentUnits"] is JsonArray equipment
            ? equipment.OfType<JsonObject>().Select(x => Text(x["containerNumber"])).Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : [];
        var addresses = (opening["deliveryLocations"] is JsonArray locations
            ? locations.OfType<JsonObject>().Select(x => Text(x["address"])) : Array.Empty<string?>())
            .Append(Text(opening["destinationAddress"])).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!).Distinct(StringComparer.Ordinal).ToArray();
        var contacts = Strings(opening["contactIds"]).Where(x => Id(x).HasValue).ToArray();
        var quotedDays = operation.SourceQuoteId.HasValue && int.TryParse(Text(opening["freeDays"]), NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days is >= 0 and <= 365 ? days : (int?)null;
        var active = legs.Where(l => l.Status != "CANCELLED").ToArray();
        Scope Build(OperationsItineraryLeg? leg, OperationsCaseStage? owner, string transport, DateTimeOffset? eta, DateTimeOffset? arrival,
            Guid? terminal, string? label, DynamicRoutingStage? routing = null)
        {
            var final = routing is null ? leg is null || leg.DestinationKind == "FINAL" : routing.Kind == "DESTINATION";
            var applicable = services.Where(s => !s.RequiresPricingReview &&
                (final || (routing?.HubServiceLineId ?? leg?.DestinationServiceLineId) == s.Id)).ToArray();
            var warehouse = applicable.Any(s => Code(s, "STORAGE", "RECEPTION", "WAREHOUSE", "BONDED_WAREHOUSE", "DECONSOLIDATION"));
            var deconsolidation = applicable.Any(s => Code(s,"DECONSOLIDATION")) ||
                final && shipment == "LCL" && transport == "MARITIME";
            var customs = applicable.Any(s => country == "CR" ? Code(s, "CUSTOMS_CR", "CUSTOMS", "EXONERATION") : Code(s, "CUSTOMS_FOREIGN", "CUSTOMS", "EXONERATION"));
            var delivery = applicable.Any(s => OperationsOpeningDraftPolicy.IsDeliveryService(s.ServiceCode, s.ServiceName) || Code(s,"DELIVERY"));
            var container = (transport == "MARITIME" || routing is not null && units.Length > 0) && shipment == "FCL" &&
                (final || applicable.Any(s => Code(s,"INT_TRANSPORT","EQUIPMENT_RETURN","CONTAINER_RETURN","PORT_HANDLING","DELIVERY")));
            var explicitAssociation = container && active.Count(l => l.TransportCode == "MARITIME") > 1;
            var knownEquipment = container ? units : [];
            var expectedPackages = country == "CR" && final && int.TryParse(Text(opening["packageCount"] ?? opening["packages"]), NumberStyles.None, CultureInfo.InvariantCulture, out var packageCount) && packageCount >= 0 ? packageCount : (int?)null;
            var pickup = RegionalCountry(country) && applicable.Any(s=>OperationsOpeningDraftPolicy.IsPickupService(s.ServiceCode,s.ServiceName)) &&
                (leg is not null ? leg.DestinationKind=="ENTRY_TRANSFER" : operation.OriginCountryCode==country);
            var pickupAddresses = (opening["pickupLocations"] is JsonArray points
                ? points.OfType<JsonObject>().Select(x=>Text(x["address"])) : Array.Empty<string?>())
                .Append(Text(opening["pickupAddress"])).Where(x=>!string.IsNullOrWhiteSpace(x)).Select(x=>x!).Distinct(StringComparer.Ordinal).ToArray();
            var onward=leg is null ? null : active.Where(next=>next.Sequence>leg.Sequence).OrderBy(next=>next.Sequence).FirstOrDefault();
            var outboundTransport=onward is not null && onward.FromCountryCode==country ? onward.TransportCode : null;
            return new(routing is null ? leg?.Id.ToString("D") ?? "legacy" : "routing", stage.Id, leg?.Id, country,
                routing?.Kind == "ORIGIN" ? LocalExportKind : final ? "FINAL" : "ENTRY_TRANSFER",
                transport, terminal, label, eta, arrival, owner?.Id ?? leg?.TransitStageId,
                leg is null || active.Count(l=>l.TransitStageId==leg.TransitStageId && l.DestinationKind!="NONE")==1,
                warehouse || deconsolidation, deconsolidation, country == "CR" ? transport == "MARITIME" && (shipment == "FCL" || applicable.Any(s => Code(s,"PORT_HANDLING","CONTAINER_UNLOADING","DISCHARGE"))) : transport == "MARITIME" || warehouse,
                customs, delivery, container, explicitAssociation, knownEquipment, container ? quotedDays : null,
                final ? addresses : [], contacts, expectedPackages, country == "PA" ? PanamaRequired(applicable,label) : null, country == "PA" ? ServiceOptions(applicable) : null,
                RegionalCountry(country) ? leg?.FromCountryCode ?? operation.OriginCountryCode : null, pickup, pickupAddresses,
                RegionalCountry(country) && active.Select(l=>l.TransportCode).Distinct().Count()>1,
                RegionalCountry(country) && applicable.Any(RegionalTaxService),OutboundTransport:outboundTransport);
        }
        if (stage is OperationsRoutingExecutionStage dynamicStage)
        {
            if (dynamicStage.Kind is not ("HUB" or "DESTINATION" or "ORIGIN")) return [];
            var plan = System.Text.Json.JsonSerializer.Deserialize<DynamicRoutingStage>(dynamicStage.PlanJson);
            if (plan is null || plan.Country != country) return [];
            var predecessor = stages.OfType<OperationsRoutingExecutionStage>()
                .FirstOrDefault(s => plan.LegId.HasValue && s.Status != "SUPERSEDED" && s.Sequence == dynamicStage.Sequence - 1 &&
                    (s.PlanStageId == plan.PreviousStageId || s.Kind == OperationsDynamicRoutingPlan.Transversal) &&
                    JsonSerializer.Deserialize<DynamicRoutingStage>(s.PlanJson)?.LegId == plan.LegId);
            var inboundTracking = TransitTracking.Read(predecessor?.TransitTrackingJson);
            var leg = active.FirstOrDefault(l => l.Id == plan.LegId);
            var arrival = predecessor is null ? null : System.Text.Json.JsonSerializer
                .Deserialize<RoutingExecutionCheck[]>(predecessor.ChecklistJson)?.FirstOrDefault(c => c.Code == "ROUTE_ARRIVAL")?.ActualAt;
            var inboundPlan = predecessor is null ? null : System.Text.Json.JsonSerializer.Deserialize<DynamicRoutingStage>(predecessor.PlanJson);
            var scope = Build(null, predecessor, plan.Transport, leg?.EstimatedArrivalAtUtc ?? inboundPlan?.EstimatedEnd ??
                plan.EstimatedEnd ?? inboundTracking.LegacyEta ?? plan.PlannedEnd,
                leg?.ActualArrivalAtUtc ?? arrival ?? inboundTracking.LegacyArrivalAt ?? plan.ActualEnd, plan.LocationId, plan.LocationLabel, plan);
            return [scope];
        }
        if (LocalExport(operation,country) && (!RegionalCountry(country) || services.Any(RegionalExportService)) && Read(stage.DestinationCommonJson).ContainsKey(LocalExportKey) && stage.Status != "WAITING_ARRIVAL" &&
            !active.Any(l => l.DestinationStageId == stage.Id))
            return [new Scope(LocalExportKey, stage.Id, null, country, LocalExportKind, OperationsTransportOwnership.Transport(operation),
                null, null, null, null, null, false, false, false, false, false, false,
                false, false, [], null, [], [], null,
                country=="PA" ? PanamaRequired(services.Where(s=>!s.RequiresPricingReview),Text(opening["pol"])) : null,
                country=="PA" ? ServiceOptions(services.Where(s=>!s.RequiresPricingReview)) : null,
                RegionalPickup:RegionalCountry(country) && services.Any(s=>!s.RequiresPricingReview && OperationsOpeningDraftPolicy.IsPickupService(s.ServiceCode,s.ServiceName)),
                RegionalPickupAddresses:(opening["pickupLocations"] is JsonArray points ? points.OfType<JsonObject>().Select(x=>Text(x["address"])) : Array.Empty<string?>())
                    .Append(Text(opening["pickupAddress"])).Where(x=>!string.IsNullOrWhiteSpace(x)).Select(x=>x!).Distinct(StringComparer.Ordinal).ToArray()) with
                {Customs=RegionalCountry(country)&&services.Any(s=>Code(s,"CUSTOMS_FOREIGN","EXPORT_CUSTOMS","CUSTOMS_EXPORT"))}];
        if (active.Length > 0)
        {
            var scoped = active.Where(l => l.DestinationStageId == stage.Id && l.ToCountryCode == country &&
                    (l.DestinationKind == "FINAL" && country == operation.DestinationCountryCode ||
                     l.DestinationKind == "ENTRY_TRANSFER" && l.DestinationServiceLineId.HasValue &&
                     services.Any(s => s.Id == l.DestinationServiceLineId && !s.RequiresPricingReview)))
                .OrderBy(l => l.Sequence).Select(l => Build(l, null, l.TransportCode, l.EstimatedArrivalAtUtc,
                    l.Status == "COMPLETED" && l.ActualDepartureAtUtc.HasValue && l.ActualArrivalAtUtc >= l.ActualDepartureAtUtc ? l.ActualArrivalAtUtc : null,
                    l.ToLocationId, l.ToLabel)).ToArray();
            if (scoped.Length > 0 || stage.Status != "WAITING_ARRIVAL") return scoped;
        }
        if (country != operation.DestinationCountryCode) return [];
        var mode = OperationsTransportOwnership.Transport(operation);
        if (mode is not ("MARITIME" or "ROAD" or "AIR")) return [];
        var distinctEntry = mode=="MARITIME" && Id(Text(opening["poeCatalogId"])) is Guid entry && Id(Text(opening["podCatalogId"])) is Guid finalId && entry!=finalId;
        var entryCountry = OperationsOriginRouting.Country(Text(opening["entryCountryCode"]), null);
        var domesticEntry = distinctEntry && entryCountry == country;
        if (distinctEntry && !domesticEntry && stage.Status != "WAITING_ARRIVAL")
            return []; // A legacy port call cannot attest final arrival in a multimodal route.
        var owner = stages.SingleOrDefault(s => s is not OperationsRoutingExecutionStage && s.DepartmentCode == (mode is "ROAD" or "AIR" ? "COORDINACION_ORIGEN" : "TRANSITO"));
        var tracking = TransitTracking.Read(owner?.TransitTrackingJson);
        var actual = (!distinctEntry || domesticEntry) && active.Length == 0 && stage.Status != "WAITING_ARRIVAL" && owner?.Status == "COMPLETED" && tracking.ArrivalEvidence?.Trim().Length >= 10 ? tracking.LegacyArrivalAt : null;
        var terminalId = mode == "MARITIME" && !domesticEntry ? Id(Text(opening["podCatalogId"])) ?? Id(Text(opening["poeCatalogId"])) : Id(Text(opening["poeCatalogId"]));
        var terminalLabel = mode == "MARITIME" && !domesticEntry ? Text(opening["pod"]) ?? Text(opening["poe"]) : Text(opening["poe"]);
        return [Build(null,owner,mode,tracking.LegacyEta ?? Instant(Text(opening["eta"])),actual,terminalId,terminalLabel)];
    }

    public static Field[] Fields(Scope scope)
    {
        var fields = new List<Field>();
        void Add(string code, string label, string kind, int phase) => fields.Add(new(code,label,kind,phase));
        if (scope.Kind == LocalExportKind)
        {
            if(scope.RegionalCrPartial) Add("REG_CR_SERVICES","Servicios parciales a cargo de Regional","service-list",15);
            Add("EXPORT_LOCAL_DATE","Fecha real de gestión local","date",8);
            Add("EXPORT_COORDINATION_NOTE","Gestión local realizada","text",8);
            if (scope.Key != "routing")
            {
                Add("EXPORT_HANDOFF_DATE","Fecha real de transferencia","date",8);
                Add("EXPORT_HANDOFF_REFERENCE","Referencia y resultado de transferencia al equipo del tramo","text",8);
            }
            if (scope.Country=="PA") AddPanamaFields(scope,fields);
            if (IsRegional(scope))
            {
                Add("REG_AGENT","Agente regional","agent",15);
                Add("REG_COORDINATION_REFERENCE","Comunicación registrada con agentes y proveedores","text",15);
                Add("INCIDENT_STATUS","Estado de incidencias","incident-status",5);
                Add("INCIDENT_DETAILS","Gestión, resolución o escalamiento","text",5);
                if(scope.RegionalPickup)
                {
                    Add("REG_CARRIER","Transportista regional","carrier",15);
                    Add("REG_BOOKING_REFERENCE","Referencia de reserva del tramo","text",15);
                    Add("REG_PICKUP_ADDRESS","Lugar de recolección","pickup-address",4);
                    Add("REG_PICKUP_DATE","Fecha real de recolección","date",4);
                    Add("REG_PICKUP_PROOF","Evidencia de recolección","document",4);
                }
                if(scope.Customs)
                {
                    Add("CUSTOMS_AGENCY","Agencia aduanal","customs",3);
                    Add("CUSTOMS_DECLARATION","Número de declaración de exportación","text",3);
                    Add("CUSTOMS_STATUS","Estado de trámite aduanal","customs-status",3);
                    Add("CUSTOMS_SUBMISSION_DATE","Fecha de presentación","date",3);
                    Add("CUSTOMS_RELEASE_DATE","Fecha de liberación","date",3);
                    Add("CUSTOMS_RELEASE_PROOF","Documento de liberación","document",3);
                }
            }
            return fields.ToArray();
        }
        Add("PREALERT_REFERENCE","Referencia de prealerta recibida","text",1);
        Add("DOCUMENT_REVIEW_REFERENCE","Revisión documental y resultado","text",1);
        if (scope.Key == "routing")
        {
            Add("ROUTING_ETA", "Fecha estimada de llegada", "date", 1);
            Add("ROUTING_ACTUAL_ARRIVAL", "Fecha y hora de llegada real", "instant", 1);
        }
        Add("ETA_CONFIRMATION_REFERENCE","Confirmación de ETA (referencia)","text",1);
        Add("CLIENT_ARRIVAL_NOTICE_REFERENCE","Notificación de llegada al cliente (referencia)","text",1);
        Add("ARRIVAL_COORDINATION_REFERENCE","Coordinación de llegada (referencia)","text",1);
        if (scope.Discharge || scope.Delivery || scope.Warehouse)
            Add("CARGO_RELEASE_REFERENCE","Liberación física de carga (referencia)","text",3);
        Add("FINAL_COST_REVIEW_REFERENCE","Validación de costos finales y diferencias (referencia)","text",5);
        if (scope.Transport == "MARITIME") Add("ARRIVAL_NOTICE","Aviso de arribo recibido","document",1);
        if (!scope.TerminalId.HasValue) Add("TERMINAL","Terminal de llegada","location",1);
        if (scope.Discharge) Add("DISCHARGE_DATE","Fecha real de descarga","date",1);
        if (scope.Warehouse)
        {
            Add("WAREHOUSE","Almacén fiscal o general","warehouse",1);
            if (scope.Country == "CR")
            {
                Add("WAREHOUSE_TYPE","Tipo de almacén","warehouse-type",1);
                Add("RECEIVED_PACKAGES","Bultos recibidos","integer",1);
                Add("RECEIPT_DIFFERENCES","Diferencias de recepción (sin diferencias o referencia de incidencia)","text",1);
            }
            Add("PLANNED_WAREHOUSE_ENTRY","Fecha programada de ingreso","date",1);
            Add("ACTUAL_WAREHOUSE_ENTRY","Fecha real de ingreso","date",1);
            Add("WAREHOUSE_ENTRY_REFERENCE","Referencia de ingreso","text",1);
        }
        if (scope.Deconsolidation)
        {
            Add("ESTIMATED_DECONSOLIDATION","Fecha estimada de desconsolidación","date",1);
            Add("ACTUAL_DECONSOLIDATION","Fecha real de desconsolidación","date",1);
            Add("DECONSOLIDATION_REFERENCE","Referencia de desconsolidación","text",1);
            if (scope.Country == "CR") Add("DECONSOLIDATION_PROOF","Evidencia de desconsolidación","document",1);
        }
        if (scope.Customs)
        {
            Add("CUSTOMS_AGENCY","Agencia aduanal","customs",3);
            Add("CUSTOMS_DECLARATION",scope.Country == "CR" ? "Número de DUA" : "Número de declaración aduanera","text",3);
            Add("CUSTOMS_STATUS","Estado de trámite aduanal","customs-status",3);
            Add("CUSTOMS_SUBMISSION_DATE","Fecha de presentación","date",3);
            Add("CUSTOMS_RELEASE_DATE","Fecha de liberación aduanal","date",3);
            Add("CUSTOMS_RELEASE_PROOF","Evidencia de liberación aduanal","document",3);
            if (scope.Country == "CR")
            {
                Add("CUSTOMS_INCIDENT_REFERENCE","Referencia de incidencia aduanal (si aplica)","text",3);
                Add("CR_DUA_ANTICIPATED_NUMBER","Número de DUA anticipado","text",3);
                Add("CR_DUA_ANTICIPATED_DATE","Fecha de DUA anticipado","date",3);
                Add("CR_DUA_ANTICIPATED_DOCUMENT","Documento de DUA anticipado","document",3);
                Add("CR_DUA_REDESTINATION_NUMBER","Número de DUA de redestino","text",3);
                Add("CR_DUA_REDESTINATION_DATE","Fecha de DUA de redestino","date",3);
                Add("CR_DUA_REDESTINATION_DOCUMENT","Documento de DUA de redestino","document",3);
                Add("CR_CUSTOMS_RECEIPT_NUMBER","Número de recibo","text",3);
                Add("CR_CUSTOMS_PERMIT_REFERENCE","Referencia de permisos","text",3);
                Add("CR_CUSTOMS_EXEMPTION_REFERENCE","Referencia de exoneración","text",3);
                Add("CR_INVENTORY_MOVEMENT_REFERENCE","Referencia de movimiento de inventario","text",3);
            }
        }
        if (scope.Delivery)
        {
            Add("LOCAL_CARRIER","Transportista local","carrier",4);
            Add("LOCAL_DRIVER","Conductor","text",4);
            Add("LOCAL_PLATE","Placa","text",4);
            Add("LOCAL_UNIT","Unidad","text",4);
            Add("PICKUP_LOCATION","Lugar de retiro","location",4);
            Add("DELIVERY_ADDRESS",scope.Kind=="FINAL"?"Dirección de entrega":"Ubicación de transferencia",scope.Kind=="FINAL"?"address":"location",4);
            Add("DELIVERY_CONTACT","Contacto de entrega","contact",4);
            Add("PLANNED_PICKUP","Fecha programada de retiro","date",4);
            Add("ACTUAL_PICKUP","Fecha real de retiro","date",4);
            Add("PLANNED_DELIVERY","Fecha programada de entrega","date",4);
            Add("ACTUAL_DELIVERY","Fecha real de entrega","date",4);
            Add("DELIVERY_RECIPIENT","Persona que recibe","text",4);
            Add("DELIVERY_PROOF","Comprobante de entrega","document",4);
            Add("DELIVERY_NOTES","Observaciones de entrega","text",4);
        }
        Add("INCIDENT_STATUS","Estado de incidencias y sobrecostos","incident-status",5);
        Add("INCIDENT_DETAILS","Gestión, resolución o escalamiento","text",5);
        Add("SURCHARGES","Referencia de costo de Pricing / Finanzas","cost",5);
        if (scope.Country == "PA")
        {
            if (scope.Discharge && scope.Transport == "MARITIME")
                Add("PA_OPERATION_PORT","Puerto de operación","location",1);
            if (scope.Delivery)
                Add("PA_LOCAL_TRANSFER_REFERENCE","Referencia de traslado","text",4);
            if (scope.Kind == "ENTRY_TRANSFER")
            {
                Add("PA_CONNECTION_LOCATION","Lugar de conexión con el siguiente tramo","location",13);
                Add("PA_CONNECTION_DATE","Fecha real de transferencia","date",13);
                Add("PA_CONNECTION_REFERENCE","Referencia y resultado de la conexión","text",13);
            }
        }
        if (scope.Country == "CR")
        {
            Add("LOCAL_COORDINATION_STATUS","Pendientes con Documentación y Tránsito","coordination-status",5);
            Add("LOCAL_COORDINATION_NOTE","Comunicación registrada y resultado","text",5);
        }
        if (scope.Country=="PA") AddPanamaFields(scope,fields);
        if (IsRegional(scope))
        {
            Add("REG_AGENT","Agente regional","agent",15);
            Add("REG_COORDINATION_REFERENCE","Comunicación registrada con agentes y proveedores","text",15);
            Add("REG_TRACKING_REFERENCE","Referencia de seguimiento regional","text",15);
            if (RegionalTransport(scope))
            {
                if (!scope.Delivery) Add("REG_CARRIER","Transportista regional","carrier",15);
                Add("REG_BOOKING_REFERENCE","Referencia de reserva del tramo","text",15);
            }
            if (scope.Transport=="ROAD" && scope.RegionalFromCountry is not null && scope.RegionalFromCountry!=scope.Country)
            {
                Add("REG_BORDER_LOCATION","Puesto fronterizo","location",16);
                Add("REG_BORDER_ESTIMATE","Fecha estimada de cruce","date",16);
                Add("REG_BORDER_ENTRY","Ingreso real a frontera (fecha, hora y zona)","instant",16);
                Add("REG_BORDER_EXIT","Salida real de frontera (fecha, hora y zona)","instant",16);
                Add("REG_BORDER_NUMBER","Número de documento de tránsito","text",16);
                Add("REG_BORDER_DOCUMENT","Documento de tránsito","document",16);
                Add("REG_BORDER_RESULT","Resultado del cruce","text",16);
                Add("REG_BORDER_INCIDENT","Referencia de incidencia (si aplica)","text",16);
            }
            if(scope.RegionalPickup)
            {
                Add("REG_PICKUP_ADDRESS","Lugar de recolección","pickup-address",4);
                Add("REG_PICKUP_DATE","Fecha real de recolección","date",4);
                Add("REG_PICKUP_PROOF","Evidencia de recolección","document",4);
            }
            if (scope.RegionalTax)
            {
                Add("REG_TAX_REFERENCE","Referencia de impuesto","text",19);
                Add("REG_TAX_AMOUNT","Monto solicitado","decimal",19);
                Add("REG_TAX_CURRENCY","Moneda","currency",19);
                Add("REG_TAX_REQUEST_DATE","Fecha de solicitud","date",19);
            }
            if (scope.Warehouse)
            {
                Add("REG_RECEIVED_QUANTITY","Cantidad recibida","integer",17);
                Add("REG_WAREHOUSE_EXIT","Fecha real de salida","date",17);
                Add("REG_WITHDRAWN_QUANTITY","Cantidad retirada","integer",17);
            }
            if (scope.Kind == "ENTRY_TRANSFER")
            {
                Add("REG_CONNECTION_REFERENCE","Referencia de coordinación con el siguiente tramo","text",18);
                Add("REG_CONNECTION_DATE","Fecha real de transferencia","date",18);
            }
        }
        return fields.ToArray();
    }

    private static bool PanamaRoadExit(Scope scope) => scope.Country=="PA" &&
        (scope.Kind==LocalExportKind && scope.Transport=="ROAD" || scope.Kind=="ENTRY_TRANSFER" && scope.OutboundTransport=="ROAD");

    private static void AddPanamaFields(Scope scope,List<Field> fields)
    {
        void Add(string code,string label,string kind,int phase) => fields.Add(new("PA_"+code,label,kind,phase));
        var required=scope.PanamaRequired ?? [];
        void Applies(string key,string label,int phase) { if(!required.Contains(key)) Add(key+"_APPLIES",label,"pa-applicability",phase); }
        Applies("ZLC","Aplica Zona Libre de Colón",9);
        Add("ZLC_WAREHOUSE","Empresa o bodega en Zona Libre","warehouse",9);
        Add("ZLC_ENTRY","Fecha real de ingreso","date",9);
        Add("ZLC_ENTRY_REF","Referencia de ingreso","text",9);
        Add("ZLC_EXIT","Fecha real de salida","date",9);
        Add("ZLC_PROOF","Documento de salida (cuando aplique)","document",9);
        Applies("TI","Aplica tránsito interno TI",10);
        Add("TI_NUMBER","Número de TI","text",10);
        Add("TI_REQUEST","Fecha de solicitud","date",10);
        Add("TI_STATUS","Estado del TI","pa-ti-status",10);
        Add("TI_APPROVAL","Fecha de autorización","date",10);
        Add("TI_EXECUTION","Fecha real de ejecución","date",10);
        Add("TI_ORIGIN","Lugar de origen","location",10);
        Add("TI_DESTINATION","Lugar de destino","location",10);
        Add("TI_DOCUMENT","Documento TI","document",10);
        Add("TI_RESULT","Resultado del tránsito","text",10);
        Applies("DMC","Aplica DMC de entrada",11);
        Add("DMC_NUMBER","Número de DMC","text",11);
        Add("DMC_REGISTER","Fecha de registro","date",11);
        Add("DMC_STATUS","Estado del DMC","pa-dmc-status",11);
        Add("DMC_APPROVAL","Fecha de aprobación (cuando corresponda)","date",11);
        Add("DMC_DOCUMENT","Documento DMC","document",11);
        Add("DMC_RESULT","Resultado de gestión","text",11);
        Applies("TRANSFER","Aplica traspaso",12);
        Add("TRANSFER_REFERENCE","Referencia de traspaso","text",12);
        Add("TRANSFER_ORIGIN","Lugar de origen","location",12);
        Add("TRANSFER_DESTINATION","Lugar de destino","location",12);
        Add("TRANSFER_PROVIDER","Proveedor responsable","carrier",12);
        Add("TRANSFER_PLANNED","Fecha programada","date",12);
        Add("TRANSFER_ACTUAL","Fecha real de traspaso","date",12);
        Add("TRANSFER_DOCUMENT","Comprobante de traspaso","document",12);
        Add("TRANSFER_RESULT","Resultado","text",12);
        Add("SETTLEMENT_SERVICES","Servicios locales ejecutados","service-list",14);
        Add("SETTLEMENT_COSTS","Costos de servicios (referencias)","cost-list",14);
        Add("SETTLEMENT_EXTRA","Costos extraordinarios (referencias)","cost-list",14);
        Add("SETTLEMENT_EXTRA_PROOF","Soporte aprobado de autorización de cargos extraordinarios","document-list",14);
        Add("SETTLEMENT_INVOICES","Facturas de proveedores","document-list",14);
        Add("SETTLEMENT_SUPPORTS","Soportes de liquidación","document-list",14);
        Add("SETTLEMENT_DATE","Fecha de liquidación operativa","date",14);
        Add("SETTLEMENT_RESULT","Resultado de validación operativa","pa-settlement-status",14);
        Add("SETTLEMENT_NOTE","Observaciones y referencias de liquidación","text",14);
        if(scope.Kind!=LocalExportKind && scope.Discharge && !scope.Delivery)
        {
            Add("PORT_MOVE_APPLIES","Aplica retiro / traslado desde puerto","pa-applicability",4);
            Add("PORT_MOVE_PROVIDER","Transportista","carrier",4);
            Add("PORT_MOVE_PLANNED","Fecha programada de retiro","date",4);
            Add("PORT_MOVE_ACTUAL","Fecha real de retiro","date",4);
            Add("PORT_MOVE_DESTINATION","Destino del traslado","location",4);
            Add("PORT_MOVE_REFERENCE","Referencia de traslado","text",4);
        }
        if(scope.Kind is "ENTRY_TRANSFER" or LocalExportKind)
        {
            var exitPhase=scope.Kind==LocalExportKind?8:13;
            Add("EXIT_DMC_NUMBER","Número de DMC de salida","text",exitPhase);
            Add("EXIT_DMC_DATE","Fecha de DMC de salida","date",exitPhase);
            Add("EXIT_DMC_DOCUMENT","Documento DMC de salida","document",exitPhase);
            if(PanamaRoadExit(scope))
            {
                Add("EXIT_DUCA_T_NUMBER","Número de DUCA-T","text",exitPhase);
                Add("EXIT_DUCA_T_DATE","Fecha de DUCA-T","date",exitPhase);
                Add("EXIT_DUCA_T_DOCUMENT","Documento DUCA-T","document",exitPhase);
                Add("EXIT_DUCA_F_NUMBER","Número de DUCA-F","text",exitPhase);
                Add("EXIT_DUCA_F_DATE","Fecha de DUCA-F","date",exitPhase);
                Add("EXIT_DUCA_F_DOCUMENT","Documento DUCA-F","document",exitPhase);
            }
            Add("EXIT_REEXPORT_APPLIES","Aplica certificado de reexportación","pa-applicability",exitPhase);
            Add("EXIT_REEXPORT_NUMBER","Número de certificado de reexportación","text",exitPhase);
            Add("EXIT_REEXPORT_DATE","Fecha del certificado de reexportación","date",exitPhase);
            Add("EXIT_REEXPORT_DOCUMENT","Certificado de reexportación","document",exitPhase);
            Add("EXIT_REEXPORT_DELIVERY_DATE","Fecha de entrega del certificado original","date",exitPhase);
        }
        if(scope.Kind==LocalExportKind)
        {
            if(scope.Transport=="MARITIME") Add("OPERATION_PORT","Puerto de operación","location",1);
            Add("EXPORT_PROVIDER","Transportista local","carrier",4);
            Add("EXPORT_PICKUP","Lugar de recolección","location",4);
            Add("EXPORT_PLANNED","Fecha programada de retiro","date",4);
            Add("EXPORT_ACTUAL","Fecha real de retiro","date",4);
            Add("EXPORT_CUSTOMS","Resultado de gestión aduanal de exportación (si aplica)","text",3);
            Add("EXPORT_CUSTOMS_PROOF","Evidencia aduanal de exportación (si aplica)","document",3);
            Add("INCIDENT_STATUS","Estado de incidencias y sobrecostos","incident-status",5);
            Add("INCIDENT_DETAILS","Gestión, resolución o escalamiento","text",5);
        }
    }

    public static bool IsReceivedDocument(OperationsDocument d) => d.AccessClass == OperationsDocumentPolicy.Operational && (d.Status is not ("REMOVED" or "ANNULLED"));
    public static bool DocumentMatches(Scope scope, string code, OperationsDocument d) => d.AccessClass == OperationsDocumentPolicy.Operational &&
        IsReceivedDocument(d) && (code switch
    {
        "ARRIVAL_NOTICE" => (d.OwnerStageId == scope.NoticeStageId || d.OwnerStageId == scope.StageId) && d.DocumentTypeCode is "ARRIVAL_NOTICE" or "GENERATED_ARRIVAL_NOTICE",
        "CUSTOMS_RELEASE_PROOF" => d.OwnerStageId == scope.StageId && d.DocumentTypeCode == "CUSTOMS_RELEASE",
        "CR_DUA_ANTICIPATED_DOCUMENT" => scope.Country=="CR" && scope.Customs && !scope.RegionalCrPartial && scope.Kind!=LocalExportKind && d.OwnerStageId==scope.StageId && d.DocumentTypeCode=="CR_DUA_ANTICIPATED",
        "CR_DUA_REDESTINATION_DOCUMENT" => scope.Country=="CR" && scope.Customs && !scope.RegionalCrPartial && scope.Kind!=LocalExportKind && d.OwnerStageId==scope.StageId && d.DocumentTypeCode=="CR_DUA_REDESTINATION",
        "PA_EXIT_DMC_DOCUMENT" => scope.Country=="PA" && scope.Kind is ("ENTRY_TRANSFER" or LocalExportKind) && d.OwnerStageId==scope.StageId && d.DocumentTypeCode=="PA_DMC_EXIT",
        "PA_EXIT_DUCA_T_DOCUMENT" => PanamaRoadExit(scope) && d.OwnerStageId==scope.StageId && d.DocumentTypeCode=="DUCA_T",
        "PA_EXIT_DUCA_F_DOCUMENT" => PanamaRoadExit(scope) && d.OwnerStageId==scope.StageId && d.DocumentTypeCode=="DUCA_F",
        "PA_EXIT_REEXPORT_DOCUMENT" => scope.Country=="PA" && scope.Kind is ("ENTRY_TRANSFER" or LocalExportKind) && d.OwnerStageId==scope.StageId && d.DocumentTypeCode=="REEXPORT_CERTIFICATE",
        "DECONSOLIDATION_PROOF" => scope.Country == "CR" && d.OwnerStageId == scope.StageId && d.DocumentTypeCode is ("WAREHOUSE_RECEIPT" or "CONSOLIDATION_DOCUMENT"),
        "DELIVERY_PROOF" => d.OwnerStageId == scope.StageId && d.DocumentTypeCode == "PROOF_OF_DELIVERY",
        "RETURN_PROOF" => d.OwnerStageId == scope.StageId && d.DocumentTypeCode == "EQUIPMENT_RETURN_PROOF",
        "FREE_DAYS_CONDITION" => d.OwnerStageId == scope.StageId && d.DocumentTypeCode == "FREE_DAYS_CONDITION",
        "REG_TAX_RECEIPT" => RegionalCountry(scope.Country) && scope.RegionalTax && d.OwnerStageId==scope.StageId && d.DocumentTypeCode=="REG_TAX_PAYMENT_RECEIPT",
        "REG_BORDER_DOCUMENT" => RegionalCountry(scope.Country) && d.OwnerStageId==scope.StageId && d.DocumentTypeCode is ("BORDER_TRANSIT_DOCUMENT" or "CUSTOMS_TRANSIT_DOCUMENT" or "BORDER_CROSSING_DOCUMENT"),
        "REG_PICKUP_PROOF" => IsRegional(scope) && d.OwnerStageId==scope.StageId && d.DocumentTypeCode is ("WAREHOUSE_RECEIPT" or "ROAD_WAYBILL" or "PROOF_OF_DELIVERY"),
        "PA_ZLC_PROOF" => scope.Country=="PA" && d.OwnerStageId==scope.StageId && d.DocumentTypeCode=="PA_ZONE_EXIT",
        "PA_TI_DOCUMENT" => scope.Country=="PA" && d.OwnerStageId==scope.StageId && d.DocumentTypeCode is "PA_INTERNAL_TRANSIT" or "CUSTOMS_TRANSIT_DOCUMENT",
        "PA_DMC_DOCUMENT" => scope.Country=="PA" && d.OwnerStageId==scope.StageId && d.DocumentTypeCode=="PA_DMC_ENTRY",
        "PA_TRANSFER_DOCUMENT" => scope.Country=="PA" && d.OwnerStageId==scope.StageId && d.DocumentTypeCode=="PA_TRANSFER_PROOF",
        "PA_SETTLEMENT_INVOICES" => scope.Country=="PA" && d.OwnerStageId==scope.StageId && d.DocumentTypeCode=="PA_SUPPLIER_INVOICE",
        "PA_SETTLEMENT_SUPPORTS" => scope.Country=="PA" && d.OwnerStageId==scope.StageId && d.DocumentTypeCode=="PA_SETTLEMENT_SUPPORT",
        "PA_SETTLEMENT_EXTRA_PROOF" => scope.Country=="PA" && d.OwnerStageId==scope.StageId && d.DocumentTypeCode=="PA_EXTRA_COST_AUTHORIZATION",
        "PA_EXPORT_CUSTOMS_PROOF" => scope.Country=="PA" && d.OwnerStageId==scope.StageId && d.DocumentTypeCode is "CUSTOMS_DECLARATION" or "CUSTOMS_RELEASE",
        _ => false
    });
    public static bool ValidInput(Scope scope, Dictionary<string,string>? fields, Unit[]? units, DateTimeOffset now, Progress? baseline = null)
    {
        if (fields is null || units is null || fields.Count > (scope.Country is "PA" or "CR" || RegionalCountry(scope.Country) ? 120 : 40) || units.Length > 100) return false;
        var definitions = Fields(scope).ToDictionary(f=>f.Code,StringComparer.Ordinal);
        var today = LocalDate(now,scope.Country);
        bool Changed(string code) => baseline is null ||
            !string.Equals(fields.GetValueOrDefault(code),baseline.Fields.GetValueOrDefault(code),StringComparison.Ordinal);
        foreach (var (key,value) in fields)
        {
            if (!Changed(key)) continue;
            if (!definitions.TryGetValue(key,out var field) || value is null || value.Length > 2000) return false;
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (field.Kind == "date" && (Date(value) is not { } date || (key.StartsWith("ACTUAL_",StringComparison.Ordinal) || key is "DISCHARGE_DATE" or "CUSTOMS_RELEASE_DATE" or "CUSTOMS_SUBMISSION_DATE" or "EXPORT_LOCAL_DATE" or "EXPORT_HANDOFF_DATE" or "PA_CONNECTION_DATE") && date > today)) return false;
            if (field.Kind=="date" && scope.Arrival.HasValue && (key.StartsWith("ACTUAL_",StringComparison.Ordinal)||key is "DISCHARGE_DATE" or "PA_CONNECTION_DATE") &&
                Date(value) is { } eventDate && eventDate<LocalDate(scope.Arrival.Value,scope.Country)) return false;
            if ((field.Kind is "document" or "warehouse" or "customs" or "carrier" or "location" or "contact" or "cost" or "agent" or "currency") && Id(value) is null) return false;
            if(field.Kind is "service-list" or "cost-list" or "document-list")
            {
                var ids=ReferenceIds(value);
                if(ids.Length==0 || ids.Length>50 || ids.Any(x=>Id(x) is null) || ids.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=ids.Length) return false;
                if(field.Kind=="service-list" && ids.Any(x=>!(scope.LocalServices??[]).Any(service=>string.Equals(service.Value,x,StringComparison.OrdinalIgnoreCase)))) return false;
            }
            if(field.Kind=="pa-applicability" && value is not ("YES" or "NO")) return false;
            if(field.Kind=="pa-ti-status" && value is not ("PENDING" or "REQUESTED" or "AUTHORIZED" or "EXECUTED" or "REJECTED")) return false;
            if(field.Kind=="pa-dmc-status" && value is not ("PENDING" or "REGISTERED" or "APPROVED" or "REJECTED")) return false;
            if(field.Kind=="pa-settlement-status" && value is not ("PENDING" or "VALIDATED" or "ESCALATED")) return false;
            if(field.Kind=="date" && key.StartsWith("CR_DUA_",StringComparison.Ordinal) && Date(value)>today) return false;
            if(field.Kind=="date" && key.StartsWith("PA_",StringComparison.Ordinal) && !key.EndsWith("_PLANNED",StringComparison.Ordinal) && Date(value)>today) return false;
            if (field.Kind=="date" && key is ("REG_WAREHOUSE_EXIT" or "REG_CONNECTION_DATE") && Date(value)>today) return false;
            if (field.Kind=="date" && key is ("REG_WAREHOUSE_EXIT" or "REG_CONNECTION_DATE") && scope.Arrival.HasValue && Date(value)<LocalDate(scope.Arrival.Value,scope.Country)) return false;
            if (field.Kind=="instant" && (!System.Text.RegularExpressions.Regex.IsMatch(value,@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2})?(Z|[+-]\d{2}:\d{2})$") || Instant(value) is not { } actual || actual>now)) return false;
            if (field.Kind=="pickup-address" && !(scope.RegionalPickupAddresses??[]).Contains(value,StringComparer.Ordinal)) return false;
            if (field.Kind=="date" && key=="REG_PICKUP_DATE" && Date(value)>today) return false;
            if (field.Kind=="decimal" && (!decimal.TryParse(value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount) || amount<=0 || amount>999999999999m || decimal.Round(amount,2)!=amount)) return false;
            if (field.Kind=="date" && key=="REG_TAX_REQUEST_DATE" && Date(value)>today) return false;
            if (field.Kind == "address" && !scope.Addresses.Contains(value,StringComparer.Ordinal)) return false;
            if (field.Kind == "contact" && !scope.ContactIds.Contains(value,StringComparer.OrdinalIgnoreCase)) return false;
            if (field.Kind == "integer" && (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 0)) return false;
            if (field.Kind == "warehouse-type" && value is not ("FISCAL" or "GENERAL")) return false;
            if (field.Kind == "coordination-status" && value is not ("NONE" or "RECORDED")) return false;
            if (field.Kind == "customs-status" && value is not ("PENDING" or "SUBMITTED" or "HOLD" or "RELEASED")) return false;
            if (field.Kind == "incident-status" && value is not ("NONE" or "OPEN" or "RESOLVED" or "ESCALATED")) return false;
        }
        string? Get(string code) => fields.TryGetValue(code,out var val) ? val : null;
        foreach (var (first,last) in new[] {("ACTUAL_PICKUP","ACTUAL_DELIVERY"),("CUSTOMS_SUBMISSION_DATE","CUSTOMS_RELEASE_DATE"),
            ("ACTUAL_WAREHOUSE_ENTRY","ACTUAL_DECONSOLIDATION"),("DISCHARGE_DATE","ACTUAL_WAREHOUSE_ENTRY"),
            ("ACTUAL_WAREHOUSE_ENTRY","REG_WAREHOUSE_EXIT"),("PLANNED_PICKUP","PLANNED_DELIVERY"),("EXPORT_LOCAL_DATE","EXPORT_HANDOFF_DATE"),("PA_ZLC_ENTRY","PA_ZLC_EXIT"),("PA_TI_REQUEST","PA_TI_APPROVAL"),("PA_TI_APPROVAL","PA_TI_EXECUTION"),("PA_DMC_REGISTER","PA_DMC_APPROVAL"),("PA_EXPORT_ACTUAL","EXPORT_HANDOFF_DATE"),("PA_EXIT_REEXPORT_DATE","PA_EXIT_REEXPORT_DELIVERY_DATE")})
            if ((Changed(first) || Changed(last)) && Date(Get(first)) is { } start && Date(Get(last)) is { } end && end < start) return false;
        if ((Changed("REG_BORDER_ENTRY") || Changed("REG_BORDER_EXIT")) && Instant(Get("REG_BORDER_ENTRY")) is { } entry && Instant(Get("REG_BORDER_EXIT")) is { } exit && exit<entry) return false;
        if (RegionalCountry(scope.Country) && (Changed("REG_RECEIVED_QUANTITY") || Changed("REG_WITHDRAWN_QUANTITY")) && int.TryParse(Get("REG_RECEIVED_QUANTITY"), NumberStyles.None, CultureInfo.InvariantCulture, out var received) &&
            int.TryParse(Get("REG_WITHDRAWN_QUANTITY"), NumberStyles.None, CultureInfo.InvariantCulture, out var withdrawn) && withdrawn>received) return false;
        if ((!scope.Equipment && units.Length != 0 && (baseline is null || !units.SequenceEqual(baseline.Units))) ||
            units.Where(u=>baseline is null || !baseline.Units.Contains(u)).Any(u => u is null || string.IsNullOrWhiteSpace(u.Number) || u.Number.Length > 50 ||
            !scope.EquipmentNumbers.Contains(u.Number,StringComparer.OrdinalIgnoreCase) ||
            (u.Counting is not null && u.Counting is not ("CALENDAR_INCLUSIVE" or "CALENDAR_EXCLUSIVE")) ||
            u.Start > today || u.ActualReturn > today || u.ActualReturn < u.Start ||
            (u.AuthorizedDays.HasValue && (u.AuthorizedDays is < 0 or > 365 || !u.ConditionDocumentId.HasValue)))) return false;
        return units.Select(u=>u.Number).Distinct(StringComparer.OrdinalIgnoreCase).Count() == units.Length;
    }

    public static DayStatus FreeDays(Scope scope, Unit unit, IReadOnlyCollection<OperationsDocument> docs, DateOnly today)
    {
        var days = unit.AuthorizedDays.HasValue
            ? docs.Any(d=>d.Id == unit.ConditionDocumentId && DocumentMatches(scope,"FREE_DAYS_CONDITION",d)) ? unit.AuthorizedDays : null
            : scope.QuotedDays;
        if (days is null || unit.Start is null || unit.Counting is not ("CALENDAR_INCLUSIVE" or "CALENDAR_EXCLUSIVE"))
            return new(days,null,null,"PENDING");
        // The counting convention is explicit and must be chosen from the negotiated condition.
        var expiry = unit.Start.Value.AddDays(unit.Counting == "CALENDAR_INCLUSIVE" ? Math.Max(0,days.Value-1) : days.Value);
        var remaining = expiry.DayNumber - (unit.ActualReturn ?? today).DayNumber;
        return new(days,expiry,remaining,unit.ActualReturn.HasValue ? remaining < 0 ? "RETURNED_LATE" : "RETURNED" :
            remaining < 0 ? "EXPIRED" : remaining == 0 ? "DUE_TODAY" : remaining <= 3 ? "DUE_SOON" : "OK");
    }

    public static Scope ApplyRecordedDates(Scope scope, Progress progress) => scope.Key == "routing"
        ? scope with
        {
            Eta = scope.Eta ?? OperationsItineraryCalendarPolicy.Encode(Date(progress.Fields.GetValueOrDefault("ROUTING_ETA"))),
            Arrival = scope.Arrival ?? Instant(progress.Fields.GetValueOrDefault("ROUTING_ACTUAL_ARRIVAL"))
        }
        : scope;

    public static Check[] Evaluate(Scope scope, Progress data, IReadOnlyCollection<OperationsDocument> docs,
        IReadOnlyCollection<OperationsCaseStage> stages, IReadOnlyCollection<OperationsCaseTask> tasks, DateTimeOffset now)
    {
        scope = ApplyRecordedDates(scope, data);
        var result = new List<Check>(); var today = LocalDate(now,scope.Country);
        string Get(string code) => data.Fields.TryGetValue(code,out var value) ? value : "";
        bool Has(params string[] codes) => codes.All(c=>!string.IsNullOrWhiteSpace(Get(c)));
        bool Doc(string code) => Guid.TryParse(Get(code),out var id) && docs.Any(d=>d.Id == id && DocumentMatches(scope,code,d));
        void Add(string code,string title,bool done) => result.Add(new(code,title,done));
        if (scope.Kind == LocalExportKind)
        {
            var localDate = Date(Get("EXPORT_LOCAL_DATE"));
            var handoffDate = Date(Get("EXPORT_HANDOFF_DATE"));
            Add(IsRegional(scope)?"REG-10":scope.Country=="PA"?"PAN-07":"CRC-08",IsRegional(scope)?"Confirmar transferencia de exportación regional":scope.Country=="PA"?"Confirmar transferencia de exportación":"Coordinar exportaciones marítimas y aéreas",
                localDate.HasValue && localDate.Value <= today && Has("EXPORT_COORDINATION_NOTE") &&
                (scope.Key == "routing" || handoffDate.HasValue && localDate.Value <= handoffDate.Value &&
                    handoffDate.Value <= today && Has("EXPORT_HANDOFF_REFERENCE")));
            if(IsRegional(scope))
            {
                Add("REG-01","Confirmar cobertura regional",(scope.Transport is "MARITIME" or "ROAD" or "AIR") &&
                    (!scope.RegionalCrPartial || (scope.LocalServices??[]).Select(s=>s.Value).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(ReferenceIds(Get("REG_CR_SERVICES")))));
                Add("REG-02","Coordinar agentes y proveedores",Has("REG_AGENT","REG_COORDINATION_REFERENCE"));
                if(scope.RegionalPickup)
                {
                    Add("REG-03","Confirmar transporte regional",Has("REG_CARRIER","REG_BOOKING_REFERENCE"));
                    Add("REG-04","Confirmar recolección",Has("REG_PICKUP_ADDRESS","REG_PICKUP_DATE") && Doc("REG_PICKUP_PROOF"));
                }
                if(scope.Customs) Add("REG-05","Validar aduanas de exportación",Has("CUSTOMS_AGENCY","CUSTOMS_DECLARATION","CUSTOMS_SUBMISSION_DATE","CUSTOMS_RELEASE_DATE") && Get("CUSTOMS_STATUS")=="RELEASED" && Doc("CUSTOMS_RELEASE_PROOF"));
                Add("REG-11","Gestionar incidencias",Get("INCIDENT_STATUS")=="NONE" || Get("INCIDENT_STATUS") is "RESOLVED" or "ESCALATED" && Has("INCIDENT_DETAILS"));
            }
            if(scope.Country=="PA")
            {
                Add("PAN-01","Coordinar recolección y transporte local de exportación",Has("PA_EXPORT_PROVIDER","PA_EXPORT_PICKUP","PA_EXPORT_PLANNED","PA_EXPORT_ACTUAL"));
                if(scope.Transport=="MARITIME") Add("PAN-02","Coordinar puerto de exportación",Has("PA_OPERATION_PORT"));
                if(Has("PA_EXPORT_CUSTOMS") || Has("PA_EXPORT_CUSTOMS_PROOF"))
                    Add("PAN-06","Validar gestión aduanal de exportación",Has("PA_EXPORT_CUSTOMS") && Doc("PA_EXPORT_CUSTOMS_PROOF"));
                Add("PAN-11","Gestionar incidencias y sobrecostos",Get("PA_INCIDENT_STATUS")=="NONE" ||
                    Get("PA_INCIDENT_STATUS") is "RESOLVED" or "ESCALATED" && Has("PA_INCIDENT_DETAILS"));
                EvaluatePanamaSpecific(scope,data,docs,now,result);
            }
            Add("DES-12","Validar gestiones locales y transferir resultados",data.Validated && result.All(r=>r.Complete));
            return result.ToArray();
        }
        Add("DES-13","Recibir prealerta",Has("PREALERT_REFERENCE"));
        Add("DES-14","Revisar documentación",Has("DOCUMENT_REVIEW_REFERENCE"));
        Add("DES-15","Confirmar ETA",(scope.Eta.HasValue || scope.Arrival.HasValue) && Has("ETA_CONFIRMATION_REFERENCE"));
        Add("DES-16","Notificar llegada al cliente",Has("CLIENT_ARRIVAL_NOTICE_REFERENCE"));
        Add("DES-17","Coordinar llegada",Has("ARRIVAL_COORDINATION_REFERENCE"));
        if (scope.Transport == "MARITIME") Add("DES-01","Recibir aviso de arribo",(scope.Eta.HasValue || (scope.Arrival.HasValue && scope.Arrival.Value <= now)) &&
            (Doc("ARRIVAL_NOTICE") || !Has("ARRIVAL_NOTICE") && scope.NoticeUnambiguous && docs.Count(d=>DocumentMatches(scope,"ARRIVAL_NOTICE",d))==1));
        var arrived = scope.Arrival.HasValue && scope.Arrival.Value <= now;
        Add("DES-02","Confirmar arribo efectivo",arrived);
        if (scope.Discharge || scope.Warehouse || scope.Deconsolidation)
            Add("DES-03","Coordinar terminal, almacén y desconsolidación",arrived && (scope.TerminalId.HasValue || Has("TERMINAL")) &&
                (!scope.Discharge || Has("DISCHARGE_DATE")) &&
                (!scope.Warehouse || Has("WAREHOUSE","ACTUAL_WAREHOUSE_ENTRY","WAREHOUSE_ENTRY_REFERENCE")) &&
                (!scope.Deconsolidation || Has("ACTUAL_DECONSOLIDATION","DECONSOLIDATION_REFERENCE")));
        var allUnits = data.Units.Length > 0 && (scope.ExplicitEquipmentAssociation || scope.EquipmentNumbers.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(data.Units.Select(u=>u.Number)));
        if (scope.Equipment)
            Add("DES-04","Controlar días libres",allUnits && data.Units.All(u=>FreeDays(scope,u,docs,today).Expiry.HasValue));
        var documentation = stages.SingleOrDefault(s=>s.DepartmentCode=="DOCUMENTACION");
        var release = documentation is not null && tasks.Any(t=>t.CaseStageId==documentation.Id && t.RuleCode=="DOC_2027_RELEASE" && t.Status=="COMPLETED") &&
            docs.Any(d=>d.OwnerStageId==documentation.Id && IsReceivedDocument(d) && d.DocumentTypeCode is "DOCUMENTARY_RELEASE" or "DELIVERY_ORDER" or "TELEX_RELEASE" or "SEA_WAYBILL" or "ORIGINAL_BL");
        Add("DES-05","Confirmar liberación documental",release);
        if (scope.Discharge || scope.Delivery || scope.Warehouse)
            Add("DES-18","Confirmar liberación física de carga",arrived && Has("CARGO_RELEASE_REFERENCE"));
        if (scope.Customs) Add("DES-06","Validar gestión aduanal",Has("CUSTOMS_AGENCY","CUSTOMS_DECLARATION","CUSTOMS_SUBMISSION_DATE","CUSTOMS_RELEASE_DATE") &&
            Get("CUSTOMS_STATUS")=="RELEASED" && Doc("CUSTOMS_RELEASE_PROOF"));
        if (scope.Delivery)
        {
            Add("DES-07","Coordinar transporte local",Has("LOCAL_CARRIER","PICKUP_LOCATION","DELIVERY_ADDRESS","DELIVERY_CONTACT","PLANNED_PICKUP","PLANNED_DELIVERY"));
            Add("DES-08","Confirmar entrega",Has("ACTUAL_PICKUP","ACTUAL_DELIVERY") && Doc("DELIVERY_PROOF"));
        }
        if (scope.Equipment) Add("DES-09","Confirmar devolución de equipo",allUnits && data.Units.All(u=>u.ActualReturn.HasValue && u.ReturnLocationId.HasValue &&
            docs.Any(d=>d.Id==u.ProofId && DocumentMatches(scope,"RETURN_PROOF",d))));
        var incident = Get("INCIDENT_STATUS");
        var overdue = scope.Equipment && data.Units.Any(u=>FreeDays(scope,u,docs,today).Alert is "EXPIRED" or "RETURNED_LATE");
        Add("DES-10","Gestionar incidencias y sobrecostos",incident == "NONE" && !Has("SURCHARGES") && !overdue ||
            incident is "RESOLVED" or "ESCALATED" && Has("INCIDENT_DETAILS"));
        Add("DES-11","Mantener información actualizada",arrived && data.SavedAt != default && data.SavedAt >= scope.Arrival!.Value && data.SavedAt <= now);
        if (scope.Country == "CR")
        {
            bool Done(string code) => result.Any(c => c.Code == code && c.Complete);
            if (scope.Warehouse) Add("CRC-01","Coordinar almacén fiscal o general",arrived &&
                Has("WAREHOUSE","WAREHOUSE_TYPE","ACTUAL_WAREHOUSE_ENTRY","WAREHOUSE_ENTRY_REFERENCE","RECEIVED_PACKAGES") &&
                int.TryParse(Get("RECEIVED_PACKAGES"), NumberStyles.None, CultureInfo.InvariantCulture, out var packages) && packages >= 0 &&
                (scope.ExpectedPackages == packages || Has("RECEIPT_DIFFERENCES")));
            if (scope.Deconsolidation) Add("CRC-02","Confirmar desconsolidación",arrived &&
                Has("ACTUAL_DECONSOLIDATION","DECONSOLIDATION_REFERENCE") && Doc("DECONSOLIDATION_PROOF"));
            if (scope.Customs) Add("CRC-03","Validar gestión aduanal y liberaciones",Done("DES-06"));
            if (scope.Delivery) Add("CRC-04","Coordinar transporte y entrega",Done("DES-07") && Done("DES-08"));
            if (scope.Equipment) Add("CRC-05","Controlar días libres y devolución",Done("DES-04") && Done("DES-09"));
            Add("CRC-06","Gestionar incidencias locales",Done("DES-10"));
            Add("CRC-07","Coordinar pendientes con Documentación y Tránsito",
                Get("LOCAL_COORDINATION_STATUS") == "NONE" && release ||
                Get("LOCAL_COORDINATION_STATUS") == "RECORDED" && Has("LOCAL_COORDINATION_NOTE"));
        }
        if (scope.Country == "PA")
        {
            bool Done(string code) => result.Any(c => c.Code == code && c.Complete);
            if (scope.Delivery)
                Add("PAN-01","Coordinar recolección y transporte local",Done("DES-07") && Has("PA_LOCAL_TRANSFER_REFERENCE"));
            if (scope.Discharge || scope.Warehouse || scope.Deconsolidation)
                Add("PAN-02","Coordinar puerto y almacenes",Done("DES-03") &&
                    (scope.Transport != "MARITIME" || !scope.Discharge || Has("PA_OPERATION_PORT")));
            if (scope.Customs)
                Add("PAN-06","Validar gestión aduanal",Done("DES-06"));
            var connection = arrived && Has("PA_CONNECTION_LOCATION","PA_CONNECTION_DATE","PA_CONNECTION_REFERENCE") &&
                Date(Get("PA_CONNECTION_DATE")) is { } connectionDate && connectionDate >= LocalDate(scope.Arrival!.Value,scope.Country) &&
                connectionDate <= today;
            if (scope.Kind == "ENTRY_TRANSFER")
                Add("PAN-07","Confirmar transferencia local",connection && (!scope.Delivery || Done("DES-08")));
            else if (scope.Delivery)
                Add("PAN-07","Confirmar entrega efectiva",Done("DES-08"));
            if (scope.Equipment)
                Add("PAN-09","Controlar días libres y devolución",Done("DES-04") && Done("DES-09"));
            if (scope.Kind == "ENTRY_TRANSFER")
                Add("PAN-10","Coordinar conexión multimodal",connection);
            Add("PAN-11","Gestionar incidencias y sobrecostos",Done("DES-10"));
            EvaluatePanamaSpecific(scope,data,docs,now,result);
        }
        if (IsRegional(scope))
        {
            bool Done(string code) => result.Any(c=>c.Code==code && c.Complete);
            Add("REG-01","Confirmar cobertura regional",scope.Transport is "MARITIME" or "ROAD" or "AIR");
            Add("REG-02","Coordinar agentes y proveedores",Has("REG_AGENT","REG_COORDINATION_REFERENCE"));
            if (RegionalTransport(scope))
                Add("REG-03","Confirmar transporte regional",Has("REG_BOOKING_REFERENCE") &&
                    (scope.Delivery ? Done("DES-07") : Has("REG_CARRIER")));
            if(scope.RegionalPickup) Add("REG-04","Confirmar recolección",Has("REG_PICKUP_ADDRESS","REG_PICKUP_DATE") && Doc("REG_PICKUP_PROOF"));
            if (scope.Transport=="ROAD" && scope.RegionalFromCountry is not null && scope.RegionalFromCountry!=scope.Country)
                Add("REG-BORDER","Validar cruce fronterizo",Has("REG_BORDER_LOCATION","REG_BORDER_ESTIMATE","REG_BORDER_NUMBER","REG_BORDER_RESULT") &&
                    Instant(Get("REG_BORDER_ENTRY")) is { } entered && Instant(Get("REG_BORDER_EXIT")) is { } exited && exited>=entered && exited<=now && Doc("REG_BORDER_DOCUMENT"));
            if (scope.Customs) Add("REG-05","Validar aduanas y nacionalización",Done("DES-06"));
            if (scope.RegionalTax) Add("REG-06","Confirmar pago de impuestos",TaxMatches(data) && data.Tax is { } tax &&
                tax.PaidAt>=tax.RequestedAt && tax.PaidAt<=today && docs.Any(d=>d.Id==tax.DocumentId && DocumentMatches(scope,"REG_TAX_RECEIPT",d)));
            if (scope.Warehouse) Add("REG-07","Confirmar almacenaje",Done("DES-03") && Has("REG_RECEIVED_QUANTITY") &&
                (Has("REG_WAREHOUSE_EXIT") == Has("REG_WITHDRAWN_QUANTITY")));
            if (scope.Delivery && scope.Kind=="FINAL") Add("REG-08","Confirmar entrega",Done("DES-08"));
            if (scope.RegionalMultimodal) Add("REG-09","Actualizar seguimiento multimodal",Has("REG_TRACKING_REFERENCE") && (!scope.Customs || Done("DES-06")));
            if (scope.Kind=="ENTRY_TRANSFER") Add("REG-10","Coordinar conexiones con Tránsito",arrived &&
                Has("REG_CONNECTION_REFERENCE","REG_CONNECTION_DATE") && Date(Get("REG_CONNECTION_DATE")) is { } connection &&
                connection>=LocalDate(scope.Arrival!.Value,scope.Country) && connection<=today);
            Add("REG-11","Gestionar incidencias y rutas alternativas",Done("DES-10"));
        }
        Add("DES-19","Validar costos finales",Has("FINAL_COST_REVIEW_REFERENCE"));
        Add("DES-12","Validar gestiones locales y transferir resultados",data.Validated && result.All(r=>r.Complete));
        return result.ToArray();
    }

    private static void EvaluatePanamaSpecific(Scope scope,Progress data,IReadOnlyCollection<OperationsDocument> docs,DateTimeOffset now,List<Check> result)
    {
        string Get(string code)=>data.Fields.GetValueOrDefault("PA_"+code)??"";
        bool Has(params string[] codes)=>codes.All(c=>!string.IsNullOrWhiteSpace(Get(c)));
        bool Docs(string code)=>ReferenceIds(Get(code)) is {Length:>0} ids && ids.All(id=>Guid.TryParse(id,out var parsed) &&
            docs.Any(d=>d.Id==parsed && DocumentMatches(scope,"PA_"+code,d)));
        void Add(string code,string title,bool done)=>result.Add(new(code,title,done));
        bool Applies(string kind)=>PanamaApplies(scope,kind,data.Fields);
        bool Decided(string kind)=>(scope.PanamaRequired??[]).Contains(kind) || Get(kind+"_APPLIES") is "YES" or "NO";
        var zone= !Applies("ZLC") || Has("ZLC_WAREHOUSE","ZLC_ENTRY","ZLC_ENTRY_REF","ZLC_EXIT") && (!Has("ZLC_PROOF") || Docs("ZLC_PROOF"));
        var idx=result.FindIndex(c=>c.Code=="PAN-02");
        var portMove=scope.Kind!=LocalExportKind && scope.Discharge && !scope.Delivery;
        var applicableReviewed=PanamaKinds.All(Decided) && (!portMove || Get("PORT_MOVE_APPLIES") is "YES" or "NO");
        if(portMove && Get("PORT_MOVE_APPLIES")=="YES")
            Add("PAN-01","Coordinar retiro y transporte local desde puerto",Has("PORT_MOVE_PROVIDER","PORT_MOVE_PLANNED","PORT_MOVE_ACTUAL","PORT_MOVE_DESTINATION","PORT_MOVE_REFERENCE"));
        if(idx>=0) result[idx]=result[idx] with { Title="Coordinar puerto, Zona Libre y almacenes",Complete=result[idx].Complete && zone && applicableReviewed };
        else Add("PAN-02","Revisar aplicabilidad de puerto, Zona Libre y almacenes",zone && applicableReviewed);
        if(Applies("TI")) Add("PAN-03","Gestionar tránsito interno",Has("TI_NUMBER","TI_REQUEST","TI_APPROVAL","TI_EXECUTION","TI_ORIGIN","TI_DESTINATION","TI_RESULT") && Get("TI_STATUS")=="EXECUTED" && Docs("TI_DOCUMENT"));
        if(Applies("DMC")) Add("PAN-04","Gestionar DMC de entrada",Has("DMC_NUMBER","DMC_REGISTER","DMC_RESULT") &&
            (Get("DMC_STATUS")=="APPROVED" && Has("DMC_APPROVAL") || Get("DMC_STATUS")=="REGISTERED") && Docs("DMC_DOCUMENT"));
        if(Applies("TRANSFER")) Add("PAN-05","Confirmar traspasos",Has("TRANSFER_REFERENCE","TRANSFER_ORIGIN","TRANSFER_DESTINATION","TRANSFER_PROVIDER","TRANSFER_PLANNED","TRANSFER_ACTUAL","TRANSFER_RESULT") && Docs("TRANSFER_DOCUMENT"));
        var selected=ReferenceIds(Get("SETTLEMENT_SERVICES"));
        var serviceScope=scope.LocalServices??[];
        var validServices=serviceScope.Length==0 ? selected.Length==0 : selected.Length>0 && selected.All(id=>serviceScope.Any(s=>string.Equals(s.Value,id,StringComparison.OrdinalIgnoreCase)));
        Add("PAN-08","Registrar liquidación operativa",validServices && Has("SETTLEMENT_DATE","SETTLEMENT_NOTE") &&
            Get("SETTLEMENT_RESULT") is "VALIDATED" or "ESCALATED" && Docs("SETTLEMENT_SUPPORTS") &&
            (!Has("SETTLEMENT_INVOICES") || Docs("SETTLEMENT_INVOICES")) &&
            (!Has("SETTLEMENT_EXTRA") || Docs("SETTLEMENT_EXTRA_PROOF")));
    }

    public static Check[] StageChecks(OperationsCase operation, OperationsCaseStage stage,
        IReadOnlyCollection<OperationsItineraryLeg> legs, IReadOnlyCollection<OperationsCaseServiceLine> services,
        IReadOnlyCollection<OperationsCaseStage> stages, IReadOnlyCollection<OperationsDocument> docs,
        IReadOnlyCollection<OperationsCaseTask> tasks, DateTimeOffset now)
    {
        var saved=Read(stage.DestinationCommonJson);
        return Scopes(operation,stage,legs,services,stages)
            .SelectMany(scope=>Evaluate(scope,saved.GetValueOrDefault(scope.Key)??Empty(),docs,stages,tasks,now))
            .GroupBy(check=>check.Code,StringComparer.Ordinal)
            .Select(group=>new Check(group.Key,group.First().Title,group.All(check=>check.Complete)))
            .OrderBy(check=>check.Code,StringComparer.Ordinal).ToArray();
    }

    public static bool IsRule(string? code) => code is "DES-13" or "DES-14" or "DES-15" or "DES-16" or "DES-17" or "DES-18" or "DES-19" or "DES-01" or "DES-02" or "DES-03" or "DES-04" or "DES-05" or "DES-06" or "DES-07" or "DES-08" or "DES-09" or "DES-10" or "DES-11" or "DES-12" or "CRC-01" or "CRC-02" or "CRC-03" or "CRC-04" or "CRC-05" or "CRC-06" or "CRC-07" or "CRC-08" or "PAN-01" or "PAN-02" or "PAN-06" or "PAN-07" or "PAN-09" or "PAN-10" or "PAN-11" or "PAN-03" or "PAN-04" or "PAN-05" or "PAN-08" or "REG-01" or "REG-02" or "REG-03" or "REG-04" or "REG-BORDER" or "REG-09" or "REG-05" or "REG-06" or "REG-07" or "REG-08" or "REG-10" or "REG-11";
}
