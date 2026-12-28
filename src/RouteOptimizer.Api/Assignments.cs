using DeliveryPlanning;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RouteOptimizer.Persistence;
using System.Text.Json;
using Trip = DeliveryPlanning.Route;

namespace RouteOptimizer.Api;

[DbContext(typeof(RoutingDb))]
[Migration("20261215000100_Assignments")]
public sealed class Assignments : Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        CREATE TABLE assignments(
            id uuid PRIMARY KEY, plan_id bigint REFERENCES plans ON DELETE CASCADE NOT NULL,
            route_id uuid NOT NULL, driver_id bigint NOT NULL REFERENCES employees ON DELETE CASCADE,
            vehicle_id bigint NOT NULL REFERENCES vehicles ON DELETE CASCADE,
            starts timestamp NOT NULL, ends timestamp NOT NULL,
            accepted timestamptz NOT NULL DEFAULT now(), delivered timestamptz, revoked timestamptz
        );
        CREATE UNIQUE INDEX current_assignment ON assignments(route_id) WHERE revoked IS NULL;
        CREATE INDEX inbox ON assignments(driver_id,accepted);
        CREATE TABLE plan_updates(plan_id bigint PRIMARY KEY REFERENCES plans ON DELETE CASCADE);
        """);
}

public record Selection(Guid RouteId,long DriverId,long VehicleId,bool Revoke=false);
public record Batch(long Version,Selection[] Items);
public record Notice(Guid Id,long PlanId,Guid RouteId,DateTime Delivered);

internal sealed class AssignmentChannel(bool accept):INotificationService
{
    public bool SendInvitation(string email,string activationLink)=>throw new NotSupportedException();
    public bool NotifyDriverAssignment(Driver driver,Trip route)=>accept ? true :
        throw new TransitionRejectedException("Сповіщення про призначення не прийнято.");
    public string GetDeliveryStatus(string notificationId)=>throw new NotSupportedException();
}

public static partial class AccountEndpoints
{
    private static Npgsql.NpgsqlParameter LocalTime(DateTime time) =>
        new() { NpgsqlDbType=NpgsqlTypes.NpgsqlDbType.Timestamp, Value=time };

    private static Trip Materialize(Calculation data,Itinerary r,VehicleChoice car,PersonChoice person,
        ShiftChoice[] shifts,bool accept)
    {
        var date=DateOnly.FromDateTime(r.Start);
        var state=new AssemblyPlan(data.Depot,date,r.Stops.Select(s=>s.Order).ToList(),new AssignmentChannel(accept));
        var plan=state.Plan;
        var company=plan.Depot.Company;
        var vehicle=company.AddVehicle(car.Plate,car.Payload,car.Volume);
        var driver=(Driver)company.AddEmployee(person.Name,$"{person.Id}@example.test",UserRole.Driver);
        foreach(var s in shifts)
            driver.AddShift(new ShiftSchedule(date.ToDateTime(s.Start),date.ToDateTime(s.End),true,s.Pause));
        plan.AddVehicleDriverPair(vehicle,driver);
        plan.UseMatrix(state.Optimizer,data.Matrix.Restore());
        var orders=state.Rows.ToDictionary(x=>x.Value.Id,x=>x.Key);
        return plan.RestoreDraft(r.Stops.Select(v=>new RouteStop(orders[v.Order.Id])).ToArray(),
            vehicle,driver,r.Start,r.Limit);
    }

    private static async Task SaveTrips(RoutingDb db,long id,Calculation data)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE routing_results SET result={JsonSerializer.Serialize(data)}::jsonb WHERE plan_id={id}
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE plans SET version=version+1 WHERE id={id}");
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO plan_updates VALUES ({id}) ON CONFLICT DO NOTHING");
    }

    /// <summary>T2, T3. Підтвердити або зняти пару до початку рейсу.</summary>
    private static async Task<IResult> AssignTrips(long id,Batch input,HttpContext ctx,RoutingDb db,IConfiguration config)
    {
        if(input.Items is not {Length:>0} || input.Items.Any(x=>x==null) ||
           input.Items.DistinctBy(x=>x.RouteId).Count()!=input.Items.Length)
            return Results.BadRequest("Виберіть рейси без повторів.");
        var actor=Actor(ctx);
        await using var tx=await db.Database.BeginTransactionAsync();
        var locked=await db.Database.SqlQuery<long>($"""
            SELECT id FROM plans WHERE id={id} AND company_id={actor.CompanyId} AND version={input.Version} FOR UPDATE
            """).ToListAsync();
        if(locked.Count==0 || await ResultFor(db,id) is not {} data) return Stale();
        var plan=(await Summaries(db,actor.CompanyId,id)).Single();
        // Серіалізуємо перевірку перетинів також між різними планами однієї компанії.
        await db.Database.SqlQuery<long>($"SELECT id FROM companies WHERE id={actor.CompanyId} FOR NO KEY UPDATE").ToListAsync();
        var outcomes=new List<object>();
        var changed=false;
        foreach(var item in input.Items)
        {
            var i=Array.FindIndex(data.Routes,r=>r.Id==item.RouteId);
            var before=i<0?null:data.Routes[i];
            var notifying=System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                if(i<0 || data.Routes[i].Status!=(item.Revoke?"Assigned":"Draft"))
                    throw new TransitionRejectedException("Стан рейсу не дозволяє виконати дію.");
                var r=data.Routes[i];
                if(item.Revoke)
                {
                    var assigned=Materialize(data,r,r.AssignedCar!,r.AssignedDriver!,[],false);
                    assigned.RestoreAssignment();
                    assigned.Unassign();
                    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE assignments SET revoked=now() WHERE id={r.AssignmentId} AND revoked IS NULL");
                    data.Routes[i]=r with {Status="Draft",AssignmentId=null,AssignedDriver=null,AssignedCar=null};
                }
                else
                {
                    var car=(await db.Database.SqlQuery<VehicleChoice>($"""
                        SELECT id "Id",plate "Plate",payload "Payload",volume "Volume" FROM vehicles
                        WHERE company_id={actor.CompanyId} AND depot_id={plan.DepotId} AND status='Active'
                            AND id={item.VehicleId} FOR SHARE
                        """).ToListAsync()).SingleOrDefault();
                    var shifts=await db.Database.SqlQuery<ShiftChoice>($"""
                        SELECT e.id "Id",e.full_name "Name",s.starts "Start",s.ends "End",s.pause "Pause"
                        FROM employees e JOIN shifts s ON s.driver_id=e.id WHERE e.company_id={actor.CompanyId}
                        AND e.active AND e.role='Driver' AND e.password_hash<>'' AND e.id={item.DriverId}
                        AND s.work AND s.actual_end IS NULL AND s.work_date={plan.Date} FOR SHARE OF e,s
                        """).ToArrayAsync();
                    if(car==null || shifts.Length==0)
                        throw new TransitionRejectedException("Перевірте компанію, депо, стан авто та зміну водія.");
                    var busy=await db.Database.SqlQuery<Guid>($"""
                        SELECT id FROM assignments WHERE revoked IS NULL AND (driver_id={item.DriverId} OR vehicle_id={item.VehicleId})
                        AND starts<{LocalTime(r.End)} AND ends>{LocalTime(r.Start)}
                        """).ToListAsync();
                    if(busy.Count>0) throw new TransitionRejectedException("На цей час водій або авто вже зайняті.");
                    var person=new PersonChoice(item.DriverId,shifts[0].Name);
                    var trip=Materialize(data,r,car,person,shifts,!config.GetValue<bool>("RejectAssignments"));
                    trip.Assign(trip.ProposedDriver!,trip.ProposedVehicle!);
                    var key=Guid.NewGuid();
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO assignments(id,plan_id,route_id,driver_id,vehicle_id,starts,ends)
                        VALUES({key},{id},{r.Id},{person.Id},{car.Id},{LocalTime(r.Start)},{LocalTime(r.End)})
                        """);
                    data.Routes[i]=r with {Status="Assigned",AssignmentId=key,AssignedCar=car,AssignedDriver=person};
                }
                ctx.Stage(item.Revoke?"revoke":"assign",notifying);
                changed=true;
                outcomes.Add(new {item.RouteId,ok=true,message=item.Revoke?"Призначення знято":"Призначено"});
            }
            catch(TransitionRejectedException ex)
            {
                ctx.Stage(item.Revoke?"revoke":"assign",notifying,0,
                    ex.Message.StartsWith("Сповіщення")?"NOTICE_REJECTED":"ASSIGNMENT_REJECTED");
                outcomes.Add(new {item.RouteId,ok=false,message=ex.Message});
                await RouteEvent(db,ctx,actor,id,item.Revoke?"revoke":"assign",null,null,ex.Message,item.RouteId);
                continue;
            }
            await RouteEvent(db,ctx,actor,id,item.Revoke?"revoke":"assign",before,data.Routes[i]);
        }
        if(changed) await SaveTrips(db,id,data);
        await tx.CommitAsync();
        return Results.Ok(new {outcomes,calculation=data,version=input.Version+(changed?1:0)});
    }

    private static async Task<IResult> Inbox(HttpContext ctx,RoutingDb db)
    {
        var actor=Actor(ctx);
        var notices=await db.Database.SqlQuery<Notice>($"""
            SELECT a.id "Id",a.plan_id "PlanId",a.route_id "RouteId",a.delivered "Delivered"
            FROM assignments a JOIN plans p ON p.id=a.plan_id WHERE p.company_id={actor.CompanyId}
            AND a.driver_id={actor.Id} AND a.revoked IS NULL AND a.delivered IS NOT NULL ORDER BY a.accepted DESC
            """).ToListAsync();
        var items=new List<object>();
        foreach(var group in notices.GroupBy(n=>n.PlanId))
        {
            if(await ResultFor(db,group.Key) is not {} data) continue;
            foreach(var n in group)
                if(data.Routes.SingleOrDefault(r=>r.AssignmentId==n.Id && r.AssignedDriver?.Id==actor.Id) is {} route)
                    items.Add(new {n.Id,n.PlanId,n.Delivered,data.Depot,route});
        }
        return Results.Ok(items);
    }
}

// Події одного плану можна об’єднати. Читаємо останній стан під тим самим блокуванням, що й автори змін.
internal sealed class PlanUpdates(IServiceScopeFactory scopes,ILogger<PlanUpdates> log):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            try
            {
                await using var scope=scopes.CreateAsyncScope();
                var db=scope.ServiceProvider.GetRequiredService<RoutingDb>();
                await using var tx=await db.Database.BeginTransactionAsync(token);
                var ids=await db.Database.SqlQuery<long>($"""
                    SELECT p.id FROM plans p JOIN plan_updates u ON u.plan_id=p.id ORDER BY p.id LIMIT 1 FOR UPDATE OF p SKIP LOCKED
                    """).ToListAsync(token);
                if(ids.Count>0)
                {
                    var id=ids[0];
                    var data=(await AccountEndpoints.ResultFor(db,id))!;
                    var status=RoutingPlan.AggregateStatus(data.Routes.Select(r=>Enum.Parse<RouteStatus>(r.Status)).ToArray(),
                        data.Remaining.Length).ToString();
                    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE plans SET status={status} WHERE id={id}",token);
                    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE assignments SET delivered=now() WHERE plan_id={id} AND revoked IS NULL AND delivered IS NULL",token);
                    await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM plan_updates WHERE plan_id={id}",token);
                    await tx.CommitAsync(token);
                    continue;
                }
            }
            catch(Exception ex) when(!token.IsCancellationRequested) { log.LogError(ex,"Не вдалося оновити план"); }
            await Task.Delay(750,token);
        }
    }
}
