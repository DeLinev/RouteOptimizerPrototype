using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using RouteOptimizer.Persistence;

namespace RouteOptimizer.Api;

internal static class Diagnostics
{
    internal static void Stage(this HttpContext ctx,string phase,long start,int volume=1,string? error=null)
    {
        ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Operations").LogInformation(
            "Request {RequestId} operation {OperationId} endpoint {Endpoint} stage {Stage} ms {DurationMs} count {Volume} result {Result} code {Code}",
            ctx.TraceIdentifier,ctx.Items["operation"]??ctx.TraceIdentifier,
            (ctx.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText??"unknown",phase,
            Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds,2),volume,error==null?"ok":"error",error??"none");
    }
}

public static partial class AccountEndpoints
{
    private static async Task RecordFailure(EndpointFilterInvocationContext invocation,Account actor,object? result)
    {
        var ctx=invocation.HttpContext;
        if(ctx.Request.Method=="GET" || result is not IStatusCodeHttpResult {StatusCode:>=400} failure)return;
        var db=ctx.RequestServices.GetRequiredService<RoutingDb>();
        var parts=ctx.Request.Path.Value!.Split('/',StringSplitOptions.RemoveEmptyEntries);
        var entity=parts[1] switch
        {
            "trips"=>"route","plans"=>"plan","company"=>"company","staff"=>"employee","vehicles"=>"vehicle",
            "depots"=>"depot","shifts"=>"shift","orders"=>"order",_=>"request"
        };
        long.TryParse(ctx.Request.RouteValues["id"]?.ToString(),out var id);
        string action=ctx.Request.Method=="DELETE"?"delete":ctx.Request.Method=="PUT"?"update":"create";
        if(entity=="company")id=actor.CompanyId;
        if(id!=0 && action=="create")action="update";
        foreach(var value in invocation.Arguments)
        {
            switch(value)
            {
                case VehicleRow v: id=v.Id;break;
                case DepotRow d: id=d.Id;break;
                case ShiftBatch s when s.Shift!=null:id=s.Shift.Id;break;
                case OrderBatch o:id=o.Id;break;
                case DraftInput p:id=p.Id;break;
                case CalculationRequest:action="calculate";break;
            }
        }
        if(id!=0 && action=="create")action="update";
        if(parts.Last() is "deactivate" or "resend" or "start" or "end")action=parts.Last();
        if(entity=="employee"&&action=="create")action="invite";
        if(invocation.Arguments.OfType<RouteChange>().FirstOrDefault() is {} edit &&
            edit.Action is "add" or "remove" or "reorder" or "cancel" or "postpone" or "reserve")
            action=edit.Action;
        var reason=(result as IValueHttpResult)?.Value as string;
        if(string.IsNullOrEmpty(reason)||reason.Length>250)reason="Запит відхилено ("+failure.StatusCode+").";
        if(invocation.Arguments.OfType<Batch>().FirstOrDefault()?.Items is {Length:>0 and <=500} items)
        {
            foreach(var item in items.Where(x=>x!=null))
                await RouteEvent(db,ctx,actor,id,item.Revoke?"revoke":"assign",null,null,reason,item.RouteId);
            return;
        }
        if(ctx.Items["trip"] is ValueTuple<long,Guid> trip && invocation.Arguments.OfType<TripCommand>().FirstOrDefault() is {} command)
        {
            var verb=command.Action is "start" or "depart" or "arrive" or "pause" or "resume" or "complete" or "deliver" or "fail"
                ? command.Action:"update";
            await RouteEvent(db,ctx,actor,trip.Item1,verb,null,null,reason,trip.Item2);
            return;
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audit_events(company_id,actor_id,action,entity,entity_id,outcome,request_id,reason)
            VALUES({actor.CompanyId},{actor.Id},{action},{entity},{id},'rejected',{ctx.TraceIdentifier},{reason})
            """);
    }
}
