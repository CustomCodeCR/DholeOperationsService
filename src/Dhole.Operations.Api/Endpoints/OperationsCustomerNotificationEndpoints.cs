using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Audit;
using Dhole.Operations.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

public static class OperationsCustomerNotificationEndpoints
{
    private const string Type = "operations.customer.status";
    private const int MaxBytes = 5 * 1024 * 1024;
    public sealed record AttachmentInput(string FileName, string ContentBase64);
    public sealed record SendInput(Guid RequestId, long ExpectedVersion, string StatusCode, Guid[] ContactIds, AttachmentInput[]? Attachments);
    private sealed record Recipient(Guid Id,string Address,string? DisplayName);
    private sealed record FileSnapshot(string FileName,int Size,string Sha256);
    private sealed record PublicState(string Code,string Label);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Dictionary<string,string> OriginStates = new()
    {
        ["ORIGIN_COORDINATION"]="Coordinación en origen",["CARGO_PICKUP"]="Recolecta de carga",
        ["ORIGIN_WAREHOUSE"]="Carga en almacén de origen",["BOOKING_READY"]="Booking listo",
        ["PORT_OF_LOADING"]="Carga en puerto de salida",["PREPARING_DISPATCH"]="Preparando envío",
        ["DEPARTURE_AIRPORT"]="Carga en aeropuerto de salida"
    };
    // Match Notifications' stable business identifier contract, not Redis stream IDs.
    private static Guid MessageId(string key)
    {
        var bytes=SHA256.HashData(Encoding.UTF8.GetBytes("notifications:business:notifications.notification.requested:"+key));
        bytes[6]=(byte)((bytes[6]&0x0f)|0x50); bytes[8]=(byte)((bytes[8]&0x3f)|0x80);
        return new Guid(bytes.AsSpan(0,16));
    }
    private static async Task<PublicState?> CurrentState(OperationsDbContext db,Guid caseId,CancellationToken ct)
    {
        var stages=await db.CaseStages.AsNoTracking().Where(s=>s.CaseId==caseId && (s.Status=="READY" || s.Status=="IN_PROGRESS")).ToArrayAsync(ct);
        // Only explicit operational milestones are exposed. Internal review/finance/hold
        // statuses and ambiguous concurrent stages are not customer-facing by default.
        if(stages.Length!=1) return null;
        var stage=stages[0];
        if(stage.DepartmentCode=="COORDINACION_ORIGEN")
        {
            var status=await db.OriginProgress.AsNoTracking().Where(p=>p.CaseStageId==stage.Id).Select(p=>p.StatusCode).SingleOrDefaultAsync(ct)??"ORIGIN_COORDINATION";
            return OriginStates.TryGetValue(status,out var label)?new(status,label):null;
        }
        if(stage.DepartmentCode=="TRANSITO" && await db.OriginProgress.AnyAsync(p=>p.CaseStage.CaseId==caseId && p.ActualDepartureAtUtc!=null && p.EvidenceStorageFileId!=null,ct))
            return new("IN_TRANSIT","En tránsito");
        return null;
    }
    private static async Task<Recipient[]?> Contacts(OperationsCase operation,Guid actor,Guid[] ids,IHttpClientFactory factory,IConfiguration configuration,CancellationToken ct)
    {
        if(!Uri.TryCreate(configuration["Crm:ApiBaseUrl"],UriKind.Absolute,out var url) || url.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(url.UserInfo) || !string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment)) return null;
        var key=configuration["Crm:OperationsAcceptance:InternalServiceKey"];
        if(string.IsNullOrWhiteSpace(key)) return null;
        var data=OperationsCargoMeasurements.Parse(operation.OpeningDataJson);
        var query="";
        if(data["crmDivisionId"] is JsonValue division && division.TryGetValue<string>(out var raw) && !string.IsNullOrWhiteSpace(raw))
        {
            if(!Guid.TryParse(raw,out var divisionId)) return null;
            query="?divisionId="+divisionId.ToString("D");
        }
        using var request=new HttpRequestMessage(HttpMethod.Get,new Uri(new Uri(url.AbsoluteUri.TrimEnd('/')+"/"),$"api/internal/crm/operations/accounts/{operation.AccountId:D}/contacts{query}"));
        request.Headers.TryAddWithoutValidation("X-Dhole-Service-Key",key);
        request.Headers.TryAddWithoutValidation("X-Dhole-Operations-Actor",actor.ToString("D"));
        try
        {
            using var response=await factory.CreateClient("crm-operations-contacts").SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            if(!response.IsSuccessStatusCode) return null;
            using var json=await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct),cancellationToken:ct);
            if(json.RootElement.ValueKind!=JsonValueKind.Array) return null;
            var result=new List<Recipient>();
            foreach(var item in json.RootElement.EnumerateArray())
            {
                if(!item.TryGetProperty("id",out var contact) || !contact.TryGetGuid(out var id) || !ids.Contains(id) ||
                    !item.TryGetProperty("email",out var email) || email.ValueKind!=JsonValueKind.String ||
                    !MailAddress.TryCreate(email.GetString(),out var address)) continue;
                if(item.TryGetProperty("accountId",out var account) && (!account.TryGetGuid(out var accountId) || accountId!=operation.AccountId)) continue;
                var name=item.TryGetProperty("name",out var n)&&n.ValueKind==JsonValueKind.String?n.GetString():null;
                result.Add(new(id,address.Address,name));
            }
            return result.Select(r=>r.Id).Distinct().Count()==ids.Length?result.DistinctBy(r=>r.Address.ToLowerInvariant()).ToArray():null;
        }
        catch(Exception ex) when(ex is HttpRequestException or JsonException or InvalidOperationException || ex is OperationCanceledException && !ct.IsCancellationRequested) { return null; }
    }
    private static bool ReadAttachments(AttachmentInput[]? input,out FileSnapshot[] snapshots,out object[] payload)
    {
        var files=new List<FileSnapshot>(); var content=new List<object>(); var total=0;
        snapshots=[];payload=[];
        if(input is null) return true;
        if(input.Length>10) return false;
        foreach(var file in input)
        {
            if(file is null || string.IsNullOrWhiteSpace(file.FileName) || file.FileName.Length>255 ||
                file.FileName.Any(c=>char.IsControl(c)||c=='/'||c=='\\') ||
                !file.FileName.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(file.ContentBase64) || file.ContentBase64.Length>MaxBytes*2) return false;
            byte[] bytes;
            try {bytes=Convert.FromBase64String(file.ContentBase64);} catch(FormatException){return false;}
            if(bytes.Length<5 || !bytes.AsSpan(0,5).SequenceEqual("%PDF-"u8) || bytes.Length>MaxBytes-total) return false;
            total+=bytes.Length;
            files.Add(new(file.FileName,bytes.Length,Convert.ToHexString(SHA256.HashData(bytes))));
            content.Add(new {fileName=file.FileName,contentType="application/pdf",contentBase64=Convert.ToBase64String(bytes)});
        }
        snapshots=files.ToArray();payload=content.ToArray();return true;
    }
    public static IEndpointRouteBuilder MapOperationsCustomerNotificationEndpoints(this IEndpointRouteBuilder app)
    {
        var api=app.MapGroup("/api/operations/cases/{id:guid}/customer-notifications").RequireAuthorization();
        api.MapGet("",async (Guid id,HttpContext http,OperationsCaseAccess access,OperationsDbContext db,IConfiguration config,CancellationToken ct)=>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.customer-notifications.view")) return Results.Forbid();
            if(!await access.CanReadAsync(id,http.User,ct)) return Results.Forbid();
            var rows=await db.CustomerNotifications.AsNoTracking().Where(n=>n.CaseId==id).OrderByDescending(n=>n.CreatedAtUtc).ToArrayAsync(ct);
            var state=await CurrentState(db,id,ct);
            var canSend=OperationsCaseAccess.HasScope(http.User, "dhole.operations.customer-notifications.send") && config.GetValue<bool>("OperationsCustomerNotifications:Enabled") && state is not null &&
                await OperationsCollaborationEndpoints.CanManageCustomerNotificationAsync(id,http,access,db,ct);
            return Results.Ok(new {caseId=id,canSend,state,items=rows.Select(n=>new {n.Id,n.NotificationId,n.StatusCode,n.StatusLabel,n.CreatedAtUtc,n.CreatedBy,
                recipients=JsonSerializer.Deserialize<Recipient[]>(n.RecipientsJson,JsonOptions),attachments=JsonSerializer.Deserialize<FileSnapshot[]>(n.AttachmentsJson,JsonOptions)})});
        });
        api.MapPost("",async (Guid id,SendInput input,HttpContext http,OperationsCaseAccess access,OperationsDbContext db,IConfiguration config,IHttpClientFactory factory,CancellationToken ct)=>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.customer-notifications.send")) return Results.Forbid();
            var actor=OperationsCaseAccess.UserId(http.User);
            if(actor is null || !config.GetValue<bool>("OperationsCustomerNotifications:Enabled") ||
                !await OperationsCollaborationEndpoints.CanManageCustomerNotificationAsync(id,http,access,db,ct)) return Results.Forbid();
            if(input.RequestId==Guid.Empty || input.ContactIds is null || input.ContactIds.Length is <1 or >25 ||
                input.ContactIds.Any(i=>i==Guid.Empty) || !ReadAttachments(input.Attachments,out var files,out var payload)) return Results.BadRequest();
            var contactIds=input.ContactIds.Distinct().Order().ToArray();
            var fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new {input.StatusCode,contactIds,files}))));
            await using var tx=await db.Database.BeginTransactionAsync(ct);
            var lockKey="operations-collaboration:"+id.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey},0));",ct);
            if(!await OperationsCollaborationEndpoints.CanManageCustomerNotificationAsync(id,http,access,db,ct)) return Results.Forbid();
            var existing=await db.CustomerNotifications.AsNoTracking().SingleOrDefaultAsync(n=>n.Id==input.RequestId,ct);
            if(existing is not null) return existing.CaseId==id && existing.CreatedBy==actor && existing.Fingerprint==fingerprint ?
                Results.Ok(new {existing.Id,existing.NotificationId,duplicate=true}):Results.Conflict();
            var operation=await db.Cases.AsNoTracking().SingleOrDefaultAsync(c=>c.Id==id,ct);
            var state=await CurrentState(db,id,ct);
            if(operation is null || operation.Version!=input.ExpectedVersion || state is null || state.Code!=input.StatusCode)
                return Results.Conflict(new {code="OPERATIONS_NOTIFICATION_STATE_CHANGED"});
            var recipients=await Contacts(operation,actor.Value,contactIds,factory,config,ct);
            if(recipients is null || recipients.Length==0) return Results.Conflict(new {code="OPERATIONS_NOTIFICATION_CONTACTS_UNVERIFIED"});
            if(!await db.Cases.AsNoTracking().AnyAsync(c=>c.Id==id && c.Version==input.ExpectedVersion,ct)) return Results.Conflict();
            var key=$"operations:customer-status:{input.RequestId:D}";
            var notification=new OperationsCustomerNotification {Id=input.RequestId,CaseId=id,NotificationId=MessageId(key),StatusCode=state.Code,StatusLabel=state.Label,
                RecipientsJson=JsonSerializer.Serialize(recipients,JsonOptions),AttachmentsJson=JsonSerializer.Serialize(files,JsonOptions),Fingerprint=fingerprint,CreatedBy=actor.Value};
            db.CustomerNotifications.Add(notification);
            var subject=$"Actualización de trámite {operation.Idtra}: {state.Label}";
            var body=$"<p>Estimado cliente:</p><p>Le informamos que el trámite <strong>{WebUtility.HtmlEncode(operation.Idtra)}</strong> se encuentra en el estado <strong>{WebUtility.HtmlEncode(state.Label)}</strong>.</p>";
            db.OutboxMessages.Add(OperationsOutboxFactory.Create(OperationsOutboxFactory.NotificationRequested,JsonSerializer.Serialize(new {
                notificationType=Type,channel="Email",entityType="OperationsCase",entityId=id.ToString("D"),subject,body,idempotencyKey=key,
                recipients=recipients.Select(r=>new {address=r.Address,displayName=r.DisplayName}),payload=new {caseId=id,statusCode=state.Code,statusLabel=state.Label,attachments=payload}
            })));
            OperationsAuditWriter.Case(db,id,null,actor.Value,"operations.customer.notification.requested",null,new {notification.Id,notification.NotificationId,notification.StatusCode,recipientCount=recipients.Length,attachmentCount=files.Length});
            db.OutboxMessages.Add(OperationsOutboxFactory.Create("operations.case.collaboration.changed.v1",JsonSerializer.Serialize(new {caseId=id})));
            await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
            return Results.Ok(new {notification.Id,notification.NotificationId,duplicate=false});
        });
        return app;
    }
}
