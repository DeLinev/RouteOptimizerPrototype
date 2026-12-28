using System.Text.Json;
using DeliveryPlanning;
using Microsoft.EntityFrameworkCore;
using RouteOptimizer.Persistence;

namespace RouteOptimizer.Api;

public static partial class AccountEndpoints
{
    private record ReportPlan(long Id,DateOnly Day,long DepotId,string Depot,string Status,string Routes);
    private record ListedItem(long Id,string Label);

    private static async Task<IResult> Reports(HttpContext ctx, RoutingDb db, DateOnly from, DateOnly to, bool daily=false)
    {
        var actor=Actor(ctx);
        var days=to.DayNumber-from.DayNumber+1;
        if(days<1 || days>ReportGenerator.DefaultMaxDays || from.DayNumber<days || daily && days!=1)
            return Results.BadRequest("Оберіть період від 1 до 365 днів.");
        var company=actor.CompanyId;
        var start=daily?from:from.AddDays(-days);
        await using var snapshot=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ctx.RequestAborted);
        var plans=await db.Database.SqlQuery<ReportPlan>($"""
            SELECT p.id "Id",p.delivery "Day",p.depot_id "DepotId",d.name "Depot",p.status "Status",
                coalesce(r.result->'Routes','[]'::jsonb)::text "Routes"
            FROM plans p JOIN depots d ON d.id=p.depot_id LEFT JOIN routing_results r ON r.plan_id=p.id
            WHERE p.company_id={company} AND p.delivery BETWEEN {start} AND {to}
            ORDER BY p.delivery DESC,p.id
            """).ToListAsync(ctx.RequestAborted);
        var latest=await db.Database.SqlQuery<DateOnly?>($"""
            SELECT coalesce(max(p.delivery) FILTER (WHERE r.plan_id IS NOT NULL),max(p.delivery))
            FROM plans p LEFT JOIN routing_results r ON r.plan_id=p.id WHERE p.company_id={company}
            """).ToListAsync();
        List<ListedItem> orders=[],cars=[];
        if(daily)
        {
            orders=await db.Database.SqlQuery<ListedItem>($"""
                SELECT id "Id",address "Label" FROM orders
                WHERE company_id={company} AND delivery={from} AND status<>'Cancelled' ORDER BY id
                """).ToListAsync();
            cars=await db.Database.SqlQuery<ListedItem>($"""
                SELECT v.id "Id",v.plate "Label" FROM vehicles v WHERE v.company_id={company} AND v.status='Active'
                AND NOT EXISTS (SELECT FROM assignments a JOIN plans p ON p.id=a.plan_id
                    WHERE a.vehicle_id=v.id AND a.revoked IS NULL AND p.delivery={from}) ORDER BY v.plate
                """).ToListAsync();
        }
        await snapshot.CommitAsync();
        return Results.Ok(new { latest=latest.Single(),orders,cars,plans=plans.Select(p=>new {
            p.Id,p.Day,p.DepotId,p.Depot,p.Status,
            routes=JsonSerializer.Deserialize<Itinerary[]>(p.Routes)!.Select(r=>new {
                r.Id,r.Start,r.Status,r.Distance,r.Weight,r.Volume,r.Car,r.AssignedCar,r.AssignedDriver,
                stops=r.Stops.Select(s=>new { s.Travel,order=new {
                    s.Order.Id,s.Order.Address,s.Order.Start,s.Order.End,s.Order.Minutes } }),
                execution=r.Execution is {} e ? new {
                    e.Index,e.Started,e.Departed,e.Arrival,e.Phase,e.Paused,
                    receipts=e.Receipts.Select(x=>new { x.OrderId,x.Arrival,x.Time,x.Success,x.Reason })
                }:null
            })
        }) });
    }
}
