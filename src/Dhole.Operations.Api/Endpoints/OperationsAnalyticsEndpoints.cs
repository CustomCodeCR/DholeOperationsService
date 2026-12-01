using System.Data;
using System.Globalization;
using System.Linq.Expressions;
using System.Security.Claims;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

/// <summary>Owner-authorized stage facts. One record per persisted stage, not per
/// case or assignment; never aggregate private notes, documents or commercial values.</summary>
public static class OperationsAnalyticsEndpoints
{
    public sealed record Audience(string Kind,string Key,string Label);
    public sealed class StageFact
    {
        public Guid Id {get;init;}
        public Guid CaseId {get;init;}
        public string Idtra {get;init;}="";
        public string DepartmentCode {get;init;}="";
        public string Status {get;init;}="";
        public string CaseStatus {get;init;}="";
        public string ModalityCode {get;init;}="";
        public string ApertureType {get;init;}="";
        public string? TeamName {get;init;}
        public string? OriginCountryCode {get;init;}
        public string? DestinationCountryCode {get;init;}
        public DateTimeOffset? StartedAtUtc {get;init;}
        public DateTimeOffset? CompletedAtUtc {get;init;}
        public decimal? DurationHours {get;init;}
    }
    public sealed record Measure(string Label,string Expression,string? Window=null,int? WindowSize=null);
    public sealed record Filter(string Field,string Value,string? Op=null);
    public sealed record StageQuery(string Dataset,string[] Dimensions,Measure[] Measures,Filter[]? Filters=null,
        int Limit=100,string? Sort=null,string? From=null,string? To=null,string[]? Relations=null);
    public sealed record StageResultRow(string Label,decimal?[] Values,string[] Dimensions);
    public sealed record StageResult(string[] Labels,string?[] Units,StageResultRow[] Rows,int SourceRows,int MatchedRows,bool GroupsLimited);
    private sealed class AggregateRow
    {
        public string D1 {get;init;}="";
        public string D2 {get;init;}="";
        public string D3 {get;init;}="";
        public string D4 {get;init;}="";
        public string D5 {get;init;}="";
        public string D6 {get;init;}="";
        public int Count {get;init;}
        public int DistinctCases {get;init;}
        public int DurationCount {get;init;}
        public decimal? DurationSum {get;init;}
        public decimal? DurationAverage {get;init;}
        public decimal? DurationMin {get;init;}
        public decimal? DurationMax {get;init;}
    }
    private static readonly string[] Dimensions=["id","caseId","idtra","departmentCode","status","caseStatus","modalityCode","apertureType","teamName","originCountryCode","destinationCountryCode","year","month","day"];
    private static readonly string[] Measures=["COUNT()","COUNT(id)","COUNT(caseId)","COUNT_DISTINCT(id)","COUNT_DISTINCT(caseId)",
        "COUNT(duration_hours)","SUM(duration_hours)","AVG(duration_hours)","MIN(duration_hours)","MAX(duration_hours)"];

    public static IEndpointRouteBuilder MapOperationsAnalyticsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/operations/analytics/audiences",async (HttpContext http,OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct)=>
        {
            if(!Allowed(http.User))return Results.Forbid();
            var company=await access.ResolveCompanyIdAsync(http.User,ct);
            if(company is null)return Results.Forbid();
            return Results.Ok(await OwnAudiencesAsync(db,http.User,company.Value,ct));
        }).RequireAuthorization();
        var route=app.MapGroup("/api/operations/analytics/stages").RequireAuthorization();
        route.MapGet("",async (int? page,int? pageSize,DateTimeOffset? fromUtc,DateTimeOffset? toUtc,HttpContext http,
            OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct)=>
        {
            if(!Allowed(http.User))return Results.Forbid();
            var company=await access.ResolveCompanyIdAsync(http.User,ct);
            if(!OperationsCaseAccess.IsSystemAdministrator(http.User)&&company is null)return Results.Forbid();
            if(fromUtc>toUtc||page is <1 or >100000||pageSize is <1 or >100)return Results.BadRequest();
            var rows=ApplyDates(VisibleRows(db,access,http.User,company),fromUtc,toUtc);
            var size=pageSize??100;var current=page??1;
            await using var transaction=await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
            var total=await rows.CountAsync(ct);
            var items=await rows.OrderBy(x=>x.Id).Skip((current-1)*size).Take(size).ToArrayAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.Ok(new {page=current,pageSize=size,total,items});
        });
        route.MapPost("/aggregate",async (StageQuery query,HttpContext http,OperationsCaseAccess access,OperationsDbContext db,CancellationToken ct)=>
        {
            if(!Allowed(http.User))return Results.Forbid();
            var company=await access.ResolveCompanyIdAsync(http.User,ct);
            if(!OperationsCaseAccess.IsSystemAdministrator(http.User)&&company is null)return Results.Forbid();
            if(!Supports(query))return Results.UnprocessableEntity(new {code="operations.analytics.query.unsupported"});
            if(!TryRange(query,out var from,out var to))return Results.BadRequest();
            await using var transaction=await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
            var result=await AggregateAsync(ApplyDates(VisibleRows(db,access,http.User,company),from,to),query,ct);
            await transaction.CommitAsync(ct);
            return Results.Ok(result);
        });
        return app;
    }
    private static bool Allowed(ClaimsPrincipal user)=>OperationsCaseAccess.UserId(user) is not null&&
        OperationsCaseAccess.HasScope(user,"operations.case.read")&&OperationsCaseAccess.HasScope(user,"analytics.datasource.query")&&
        OperationsCaseAccess.HasScope(user,"analytics.dashboard.view");
    // Team/department grants are company-qualified and based on active membership,
    // never on broad case visibility or a caller-provided team.
    public static async Task<Audience[]> OwnAudiencesAsync(OperationsDbContext db,ClaimsPrincipal user,Guid company,CancellationToken ct)
    {
        var actor=OperationsCaseAccess.UserId(user);
        if(!Allowed(user)||actor is null||company==Guid.Empty)return [];
        var teams=await db.TeamMembers.AsNoTracking().Where(m=>m.UserId==actor.Value&&m.Team.IsActive&&m.Team.CompanyId==company)
            .Select(m=>new {m.TeamId,m.Team.Name,m.Team.DepartmentCode}).OrderBy(m=>m.Name).ToArrayAsync(ct);
        return teams.Select(t=>new Audience("team",company.ToString()+"/"+t.TeamId.ToString(),t.Name))
            .Concat(teams.Select(t=>t.DepartmentCode.Trim().ToUpperInvariant()).Where(d=>d.Length>0&&d.Length<=80)
                .Distinct(StringComparer.Ordinal).Select(d=>new Audience("department",company.ToString()+"/"+d,d))).ToArray();
    }
    public static IQueryable<StageFact> VisibleRows(OperationsDbContext db,OperationsCaseAccess access,ClaimsPrincipal user,Guid? company)
    {
        var cases=access.FilterVisibleCases(db.Cases.AsNoTracking(),user,company);
        return from stage in db.CaseStages.AsNoTracking()
               join c in cases on stage.CaseId equals c.Id
               select new StageFact
               {
                   Id=stage.Id,CaseId=c.Id,Idtra=c.Idtra,DepartmentCode=stage.DepartmentCode,Status=stage.Status,
                   CaseStatus=c.Status,ModalityCode=c.ModalityCode,ApertureType=c.ApertureType,
                   TeamName=db.Teams.Where(t=>t.Id==stage.TeamId&&t.CompanyId==c.CompanyId).Select(t=>t.Name).FirstOrDefault(),
                   OriginCountryCode=c.OriginCountryCode,DestinationCountryCode=c.DestinationCountryCode,
                   StartedAtUtc=stage.StartedAtUtc,CompletedAtUtc=stage.CompletedAtUtc,
                   DurationHours=stage.StartedAtUtc.HasValue&&stage.CompletedAtUtc.HasValue&&stage.CompletedAtUtc>=stage.StartedAtUtc
                       ?(decimal?)(stage.CompletedAtUtc.Value-stage.StartedAtUtc.Value).TotalHours:null
               };
    }
    private static IQueryable<StageFact> ApplyDates(IQueryable<StageFact> rows,DateTimeOffset? from,DateTimeOffset? to)
    {
        if(from.HasValue)rows=rows.Where(x=>x.StartedAtUtc>=from.Value);
        if(to.HasValue)rows=rows.Where(x=>x.StartedAtUtc<=to.Value);
        return rows;
    }
    public static bool Supports(StageQuery? q)=>q is not null&&q.Dataset=="operations.stages"&&
        q.Dimensions is {Length:<=6}&&q.Dimensions.Distinct(StringComparer.Ordinal).Count()==q.Dimensions.Length&&q.Dimensions.All(Dimensions.Contains)&&
        q.Measures is {Length:>=1 and <=12}&&q.Measures.All(m=>m is not null&&!string.IsNullOrWhiteSpace(m.Label)&&m.Label.Length<=120&&
            Measures.Contains(m.Expression)&&m.Window is null&&m.WindowSize is null)&&
        (q.Filters is null||q.Filters.Length<=10&&q.Filters.All(f=>f is not null&&ValidFilter(f)))&&
        (q.Relations is null||q.Relations.Length==0)&&q.Limit is >=1 and <=500&&q.Sort is null or "asc" or "desc" or "label";
    private static bool TryDuration(string value,out decimal duration)=>decimal.TryParse(value,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out duration);
    private static bool ValidFilter(Filter filter)
    {
        if(filter.Value is not {Length:<=512})return false;
        if(filter.Field=="duration_hours")
            return filter.Op is "isNull" or "notNull"?filter.Value.Length==0:
                (filter.Op is "gt" or "gte" or "lt" or "lte")&&TryDuration(filter.Value,out _);
        return Dimensions.Contains(filter.Field)&&(filter.Op is null or "eq");
    }
    private static bool TryRange(StageQuery query,out DateTimeOffset? from,out DateTimeOffset? to)
    {
        from=null;to=null;
        var offset=TimeSpan.FromHours(-6);
        if(query.From is not null)
        {
            if(!DateOnly.TryParseExact(query.From,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day))return false;
            from=new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue),offset).ToUniversalTime();
        }
        if(query.To is not null)
        {
            if(!DateOnly.TryParseExact(query.To,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day))return false;
            if(day==DateOnly.MaxValue)to=DateTimeOffset.MaxValue;
            else to=new DateTimeOffset(day.ToDateTime(TimeOnly.MaxValue),offset).ToUniversalTime();
        }
        return !(from>to);
    }
    private static IQueryable<StageFact> FilterRows(IQueryable<StageFact> rows,Filter filter)
    {
        var value=filter.Value;
        if(filter.Field=="duration_hours")
        {
            if(filter.Op=="isNull")return rows.Where(x=>!x.DurationHours.HasValue);
            if(filter.Op=="notNull")return rows.Where(x=>x.DurationHours.HasValue);
            if(!TryDuration(value,out var expected))throw new ArgumentException("Unsupported duration filter");
            return filter.Op switch
            {
                "gt"=>rows.Where(x=>x.DurationHours.HasValue&&x.DurationHours.Value>expected),
                "gte"=>rows.Where(x=>x.DurationHours.HasValue&&x.DurationHours.Value>=expected),
                "lt"=>rows.Where(x=>x.DurationHours.HasValue&&x.DurationHours.Value<expected),
                "lte"=>rows.Where(x=>x.DurationHours.HasValue&&x.DurationHours.Value<=expected),
                _=>throw new ArgumentException("Unsupported duration filter")
            };
        }
        return filter.Field switch
        {
            "id"=>rows.Where(x=>((x.Id.ToString())??"—")==value),
            "caseId"=>rows.Where(x=>((x.CaseId.ToString())??"—")==value),
            "idtra"=>rows.Where(x=>((x.Idtra)??"—")==value),
            "departmentCode"=>rows.Where(x=>((x.DepartmentCode)??"—")==value),
            "status"=>rows.Where(x=>((x.Status)??"—")==value),
            "caseStatus"=>rows.Where(x=>((x.CaseStatus)??"—")==value),
            "modalityCode"=>rows.Where(x=>((x.ModalityCode)??"—")==value),
            "apertureType"=>rows.Where(x=>((x.ApertureType)??"—")==value),
            "teamName"=>rows.Where(x=>((x.TeamName)??"—")==value),
            "originCountryCode"=>rows.Where(x=>((x.OriginCountryCode)??"—")==value),
            "destinationCountryCode"=>rows.Where(x=>((x.DestinationCountryCode)??"—")==value),
            "year"=>rows.Where(x=>((x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString():null)??"—")==value),
            "month"=>rows.Where(x=>((x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString()+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Month.ToString().PadLeft(2,'0'):null)??"—")==value),
            "day"=>rows.Where(x=>((x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString()+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Month.ToString().PadLeft(2,'0')+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Day.ToString().PadLeft(2,'0'):null)??"—")==value),
            _=>throw new ArgumentException("Unsupported filter")
        };
    }
    private static decimal? Value(AggregateRow r,string expression)=>expression switch
    {
        "COUNT()" or "COUNT(id)" or "COUNT(caseId)" or "COUNT_DISTINCT(id)"=>r.Count,
        "COUNT_DISTINCT(caseId)"=>r.DistinctCases,
        "COUNT(duration_hours)"=>r.DurationCount,
        "SUM(duration_hours)"=>r.DurationSum,"AVG(duration_hours)"=>r.DurationAverage,
        "MIN(duration_hours)"=>r.DurationMin,"MAX(duration_hours)"=>r.DurationMax,
        _=>throw new ArgumentException("Unsupported measure")
    };
    private static Expression<Func<AggregateRow,decimal?>> SortExpression(string expression)=>expression switch
    {
        "COUNT()" or "COUNT(id)" or "COUNT(caseId)" or "COUNT_DISTINCT(id)"=>x=>x.Count,
        "COUNT_DISTINCT(caseId)"=>x=>x.DistinctCases,
        "COUNT(duration_hours)"=>x=>x.DurationCount,
        "SUM(duration_hours)"=>x=>x.DurationSum,"AVG(duration_hours)"=>x=>x.DurationAverage,
        "MIN(duration_hours)"=>x=>x.DurationMin,"MAX(duration_hours)"=>x=>x.DurationMax,
        _=>throw new ArgumentException("Unsupported measure")
    };
    public static async Task<StageResult> AggregateAsync(IQueryable<StageFact> rows,StageQuery query,CancellationToken ct)
    {
        if(!Supports(query))throw new ArgumentException("Unsupported query");
        var source=await rows.CountAsync(ct);
        foreach(var filter in query.Filters??[])rows=FilterRows(rows,filter);
        var matched=await rows.CountAsync(ct);
        var d1=query.Dimensions.ElementAtOrDefault(0);var d2=query.Dimensions.ElementAtOrDefault(1);var d3=query.Dimensions.ElementAtOrDefault(2);
        var d4=query.Dimensions.ElementAtOrDefault(3);var d5=query.Dimensions.ElementAtOrDefault(4);var d6=query.Dimensions.ElementAtOrDefault(5);
        var grouped=rows.GroupBy(x=>new {
                D1=(d1=="id"?(x.Id.ToString()):d1=="caseId"?(x.CaseId.ToString()):d1=="idtra"?(x.Idtra):d1=="departmentCode"?(x.DepartmentCode):d1=="status"?(x.Status):d1=="caseStatus"?(x.CaseStatus):d1=="modalityCode"?(x.ModalityCode):d1=="apertureType"?(x.ApertureType):d1=="teamName"?(x.TeamName):d1=="originCountryCode"?(x.OriginCountryCode):d1=="destinationCountryCode"?(x.DestinationCountryCode):d1=="year"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString():null):d1=="month"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString()+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Month.ToString().PadLeft(2,'0'):null):d1=="day"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString()+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Month.ToString().PadLeft(2,'0')+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Day.ToString().PadLeft(2,'0'):null):null)??"—",
                D2=(d2=="id"?(x.Id.ToString()):d2=="caseId"?(x.CaseId.ToString()):d2=="idtra"?(x.Idtra):d2=="departmentCode"?(x.DepartmentCode):d2=="status"?(x.Status):d2=="caseStatus"?(x.CaseStatus):d2=="modalityCode"?(x.ModalityCode):d2=="apertureType"?(x.ApertureType):d2=="teamName"?(x.TeamName):d2=="originCountryCode"?(x.OriginCountryCode):d2=="destinationCountryCode"?(x.DestinationCountryCode):d2=="year"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString():null):d2=="month"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString()+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Month.ToString().PadLeft(2,'0'):null):d2=="day"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString()+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Month.ToString().PadLeft(2,'0')+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Day.ToString().PadLeft(2,'0'):null):null)??"—",
                D3=(d3=="id"?(x.Id.ToString()):d3=="caseId"?(x.CaseId.ToString()):d3=="idtra"?(x.Idtra):d3=="departmentCode"?(x.DepartmentCode):d3=="status"?(x.Status):d3=="caseStatus"?(x.CaseStatus):d3=="modalityCode"?(x.ModalityCode):d3=="apertureType"?(x.ApertureType):d3=="teamName"?(x.TeamName):d3=="originCountryCode"?(x.OriginCountryCode):d3=="destinationCountryCode"?(x.DestinationCountryCode):d3=="year"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString():null):d3=="month"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString()+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Month.ToString().PadLeft(2,'0'):null):d3=="day"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString()+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Month.ToString().PadLeft(2,'0')+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Day.ToString().PadLeft(2,'0'):null):null)??"—",
                D4=(d4=="id"?(x.Id.ToString()):d4=="caseId"?(x.CaseId.ToString()):d4=="idtra"?(x.Idtra):d4=="departmentCode"?(x.DepartmentCode):d4=="status"?(x.Status):d4=="caseStatus"?(x.CaseStatus):d4=="modalityCode"?(x.ModalityCode):d4=="apertureType"?(x.ApertureType):d4=="teamName"?(x.TeamName):d4=="originCountryCode"?(x.OriginCountryCode):d4=="destinationCountryCode"?(x.DestinationCountryCode):d4=="year"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString():null):d4=="month"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString()+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Month.ToString().PadLeft(2,'0'):null):d4=="day"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString()+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Month.ToString().PadLeft(2,'0')+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Day.ToString().PadLeft(2,'0'):null):null)??"—",
                D5=(d5=="id"?(x.Id.ToString()):d5=="caseId"?(x.CaseId.ToString()):d5=="idtra"?(x.Idtra):d5=="departmentCode"?(x.DepartmentCode):d5=="status"?(x.Status):d5=="caseStatus"?(x.CaseStatus):d5=="modalityCode"?(x.ModalityCode):d5=="apertureType"?(x.ApertureType):d5=="teamName"?(x.TeamName):d5=="originCountryCode"?(x.OriginCountryCode):d5=="destinationCountryCode"?(x.DestinationCountryCode):d5=="year"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString():null):d5=="month"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString()+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Month.ToString().PadLeft(2,'0'):null):d5=="day"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString()+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Month.ToString().PadLeft(2,'0')+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Day.ToString().PadLeft(2,'0'):null):null)??"—",
                D6=(d6=="id"?(x.Id.ToString()):d6=="caseId"?(x.CaseId.ToString()):d6=="idtra"?(x.Idtra):d6=="departmentCode"?(x.DepartmentCode):d6=="status"?(x.Status):d6=="caseStatus"?(x.CaseStatus):d6=="modalityCode"?(x.ModalityCode):d6=="apertureType"?(x.ApertureType):d6=="teamName"?(x.TeamName):d6=="originCountryCode"?(x.OriginCountryCode):d6=="destinationCountryCode"?(x.DestinationCountryCode):d6=="year"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString():null):d6=="month"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString()+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Month.ToString().PadLeft(2,'0'):null):d6=="day"?(x.StartedAtUtc.HasValue?x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Year.ToString()+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Month.ToString().PadLeft(2,'0')+"-"+x.StartedAtUtc.Value.UtcDateTime.AddHours(-6).Day.ToString().PadLeft(2,'0'):null):null)??"—"
            }).Select(g=>new AggregateRow {
                D1=g.Key.D1,D2=g.Key.D2,D3=g.Key.D3,D4=g.Key.D4,D5=g.Key.D5,D6=g.Key.D6,
                Count=g.Count(),DistinctCases=g.Select(x=>x.CaseId).Distinct().Count(),DurationCount=g.Count(x=>x.DurationHours.HasValue),
                DurationSum=g.Count(x=>x.DurationHours.HasValue)==0?null:g.Sum(x=>x.DurationHours),DurationAverage=g.Average(x=>x.DurationHours),
                DurationMin=g.Min(x=>x.DurationHours),DurationMax=g.Max(x=>x.DurationHours)
            });
        // Order and TOP N execute in PostgreSQL; never fetch the underlying stages
        // or silently calculate over a 5,000-row sample.
        IOrderedQueryable<AggregateRow> sorted;
        if(query.Sort is "asc" or "desc")
        {
            var sort=SortExpression(query.Measures[0].Expression);
            var isNull=Expression.Lambda<Func<AggregateRow,bool>>(Expression.Equal(sort.Body,Expression.Constant(null,typeof(decimal?))),sort.Parameters);
            var first=grouped.OrderBy(isNull);
            sorted=query.Sort=="asc"?first.ThenBy(sort):first.ThenByDescending(sort);
            sorted=sorted.ThenBy(x=>x.D1);
        }
        else sorted=grouped.OrderBy(x=>x.D1);
        var results=await sorted.ThenBy(x=>x.D2).ThenBy(x=>x.D3).ThenBy(x=>x.D4).ThenBy(x=>x.D5).ThenBy(x=>x.D6)
            .Take(query.Limit+1).ToArrayAsync(ct);
        var output=results.Take(query.Limit).Select(r=>{
            var keys=new[]{r.D1,r.D2,r.D3,r.D4,r.D5,r.D6}.Take(query.Dimensions.Length).ToArray();
            return new StageResultRow(string.Join(" / ",keys),query.Measures.Select(m=>Value(r,m.Expression)).ToArray(),keys);
        }).ToArray();
        if(output.Length==0&&query.Dimensions.Length==0)
            output=[new("",query.Measures.Select(m=>m.Expression.StartsWith("COUNT",StringComparison.Ordinal)?(decimal?)0:null).ToArray(),[])];
        return new(query.Measures.Select(m=>m.Label).ToArray(),query.Measures.Select(m=>m.Expression.StartsWith("COUNT",StringComparison.Ordinal)?null:"h").ToArray(),
            output,source,matched,results.Length>query.Limit);
    }
}
