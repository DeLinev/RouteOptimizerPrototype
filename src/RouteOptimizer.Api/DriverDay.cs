using DeliveryPlanning;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RouteOptimizer.Persistence;

namespace RouteOptimizer.Api;

[DbContext(typeof(RoutingDb))]
[Migration("20261215000200_DriverDay")]
public sealed class DriverDay : Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        ALTER TABLE shifts ADD actual_start timestamptz, ADD actual_end timestamptz;
        CREATE UNIQUE INDEX current_shift ON shifts(driver_id) WHERE actual_start IS NOT NULL AND actual_end IS NULL;
        ALTER TABLE assignments ADD shift_id bigint REFERENCES shifts ON DELETE CASCADE, ADD finished timestamptz;
        CREATE UNIQUE INDEX active_trip ON assignments(driver_id) WHERE shift_id IS NOT NULL AND finished IS NULL;
        CREATE UNIQUE INDEX active_car ON assignments(vehicle_id) WHERE shift_id IS NOT NULL AND finished IS NULL;
        CREATE TABLE proofs(assignment_id uuid REFERENCES assignments ON DELETE CASCADE, order_id bigint REFERENCES orders ON DELETE CASCADE,
            photo bytea NOT NULL, PRIMARY KEY(assignment_id,order_id));
        """);
}

public record WorkPeriod(long Id,DateOnly Date,TimeOnly Start,TimeOnly End,int Pause,DateTime? ActualStart,DateTime? ActualEnd);
public record TripCommand(int Version,string Action,long OrderId=0,string? Reason=null,string? Comment=null,string? Photo=null,Guid? Operation=null,DateTimeOffset? Attempt=null);
public record Receipt(long OrderId,DateTime Arrival,DateTime Time,bool Success,string? Reason,string? Comment,bool Photo,Guid? Operation=null,string? Fingerprint=null);
public record TripState(int Version,string Phase,int Index,DateTime Started,DateTime? Departed,DateTime? Arrival,
    DateTime? Paused,DateTime? Finished,Receipt[] Receipts);

public static partial class AccountEndpoints
{
    private static void MapDriver(RouteGroupBuilder driver)
    {
        driver.MapGet("/inbox",Inbox);
        driver.MapGet("/shifts",(RoutingDb db,HttpContext ctx)=>Periods(db,Actor(ctx).Id));
        driver.MapPost("/shifts/{id:long}/{action}",ClockShift);
        driver.MapPost("/trips/{id:guid}",Advance);
        driver.MapGet("/trips/{id:guid}/photo/{order:long}",async(Guid id,long order,HttpContext ctx,RoutingDb db)=>{
            var actor=Actor(ctx);
            var photos=await db.Database.SqlQuery<byte[]>($"""
                SELECT photo FROM proofs f JOIN assignments a ON f.assignment_id=a.id
                JOIN plans p ON p.id=a.plan_id WHERE a.id={id} AND f.order_id={order} AND a.driver_id={actor.Id}
                AND p.company_id={actor.CompanyId} AND revoked IS NULL
                """).ToListAsync();
            ctx.Response.Headers.CacheControl="private, no-store";
            ctx.Response.Headers.XContentTypeOptions="nosniff";
            return photos.Count==0?Results.NotFound():Results.File(photos[0],"image/jpeg");
        });
    }

    private static Task<List<WorkPeriod>> Periods(RoutingDb db,long driver)=>db.Database.SqlQuery<WorkPeriod>($"""
        SELECT id "Id",work_date "Date",starts "Start",ends "End",pause "Pause",actual_start "ActualStart",actual_end "ActualEnd"
        FROM shifts WHERE driver_id={driver} AND work ORDER BY work_date DESC,starts
        """).ToListAsync();

    private static async Task LockDriver(RoutingDb db,long driver)=>
        await db.Database.SqlQuery<long>($"SELECT id FROM employees WHERE id={driver} FOR UPDATE").ToListAsync();

    private static async Task<IResult> ClockShift(long id,string action,HttpContext ctx,RoutingDb db)
    {
        var actor=Actor(ctx);
        await using var tx=await db.Database.BeginTransactionAsync();
        await LockDriver(db,actor.Id);
        var changed=action switch
        {
            "start"=>await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE shifts SET actual_start=clock_timestamp(),version=version+1 WHERE id={id} AND driver_id={actor.Id}
                    AND work AND actual_start IS NULL AND NOT EXISTS(SELECT FROM shifts WHERE driver_id={actor.Id}
                    AND actual_start IS NOT NULL AND actual_end IS NULL)
                """),
            "end"=>await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE shifts SET actual_end=clock_timestamp(),version=version+1 WHERE id={id} AND driver_id={actor.Id}
                    AND actual_start IS NOT NULL AND actual_end IS NULL
                    AND NOT EXISTS(SELECT FROM assignments WHERE shift_id={id} AND finished IS NULL)
                """),
            _=>0
        };
        if(changed==0) return Results.Conflict("Перевірте зміну та завершіть розпочатий рейс перед її закриттям.");
        await LogChange(db,ctx,actor,action,"shift",id);
        await tx.CommitAsync();
        return Results.Ok();
    }

    /// <summary>T4–T13. Версія належить одному призначенню, а не всьому плану.</summary>
    private static async Task<IResult> Advance(Guid id,TripCommand input,HttpContext ctx,RoutingDb db)
    {
        var actor=Actor(ctx);
        await using var tx=await db.Database.BeginTransactionAsync();
        var matches=await db.Database.SqlQuery<long>($"""
            SELECT p.id FROM plans p JOIN assignments a ON p.id=a.plan_id WHERE a.id={id}
            AND p.company_id={actor.CompanyId} AND a.driver_id={actor.Id} AND a.revoked IS NULL
            AND a.delivered IS NOT NULL FOR UPDATE OF p
            """).ToListAsync();
        if(matches.Count==0) return Results.NotFound("Рейс недоступний.");
        var planId=matches[0];
        var data=(await ResultFor(db,planId))!;
        var index=Array.FindIndex(data.Routes,x=>x.AssignmentId==id && x.AssignedDriver?.Id==actor.Id);
        if(index<0) return Stale();
        var r=data.Routes[index];
        ctx.Items["trip"]=(planId,r.Id);
        if(input.Operation.HasValue)ctx.Items["operation"]=input.Operation;
        var sync=System.Diagnostics.Stopwatch.GetTimestamp();
        var delivery=input.Action is "deliver" or "fail";
        string? fingerprint=null;
        if(input.Operation.HasValue || input.Attempt.HasValue)
        {
            if(!delivery || input.Operation==null || input.Operation==Guid.Empty || input.Attempt==null)
                return Results.BadRequest("Потрібні ідентифікатор і час спроби.");
            fingerprint=Digest(System.Text.Json.JsonSerializer.Serialize(input));
            var previous=r.Execution?.Receipts.FirstOrDefault(x=>x.Operation==input.Operation);
            if(previous!=null)
            {
                ctx.Stage("sync.replay",sync,0,previous.Fingerprint==fingerprint?null:"KEY_CONFLICT");
                return previous.Fingerprint==fingerprint?Results.Ok(r.Execution):Stale();
            }
        }
        if((r.Execution?.Version??0)!=input.Version || r.Status=="Completed") return Stale();
        await LockDriver(db,actor.Id);
        var shift=(await Periods(db,actor.Id)).SingleOrDefault(x=>x.ActualStart!=null && x.ActualEnd==null);
        if(shift==null || shift.Date!=DateOnly.FromDateTime(r.Start) || shift.Date.ToDateTime(shift.Start)>r.Start ||
            shift.Date.ToDateTime(shift.End).AddMinutes(-shift.Pause)<r.End)
            return Results.Conflict("Розпочніть відповідну зміну за графіком.");
        var trip=Materialize(data,r,r.AssignedCar!,r.AssignedDriver!,[],false);
        trip.RestoreAssignment();
        var now=DateTime.UtcNow;
        var state=r.Execution??new TripState(0,"Loading",0,now,null,null,null,null,[]);
        if(r.Execution!=null) trip.RestoreProgress(Enum.Parse<ExecutionPhase>(state.Phase),state.Index,
            r.Status=="Suspended"?state.Paused:null,state.Arrival);
        try
        {
            switch(input.Action)
            {
                case "start":
                    trip.Start();
                    var cars=await db.Database.SqlQuery<long>($"""
                        SELECT id FROM vehicles WHERE id={r.AssignedCar!.Id} AND status='Active' FOR UPDATE
                        """).ToListAsync();
                    if(cars.Count==0) return Results.Conflict("Автомобіль недоступний.");
                    var count=await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE assignments SET shift_id={shift.Id} WHERE id={id} AND shift_id IS NULL AND NOT EXISTS(
                            SELECT FROM assignments WHERE (driver_id={actor.Id} OR vehicle_id={r.AssignedCar.Id})
                            AND shift_id IS NOT NULL AND finished IS NULL)
                        """);
                    if(count==0) return Results.Conflict("Водій або автомобіль уже виконує рейс.");
                    var ids=r.Stops.Select(v=>v.Order.Id).ToArray();
                    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE orders SET status='InProgress',version=version+1 WHERE id=ANY({ids})");
                    break;
                case "depart": trip.DepartDepot(); state=state with {Departed=now}; break;
                case "arrive": trip.ArriveAtStop(now); state=state with {Arrival=now}; break;
                case "pause": trip.Suspend(); state=state with {Paused=trip.SuspendedAt}; break;
                case "resume": trip.Resume(); state=state with {Paused=null}; break;
                case "complete":
                    trip.Complete();
                    state=state with {Finished=now};
                    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE assignments SET finished={now} WHERE id={id}");
                    break;
                case "deliver":
                case "fail":
                    if(state.Index>=r.Stops.Length || r.Stops[state.Index].Order.Id!=input.OrderId || state.Arrival==null)
                        return Results.Conflict("Спочатку прибудьте на поточну зупинку. Повторний результат заборонено.");
                    var attempted=input.Attempt?.UtcDateTime??now;
                    if(attempted<state.Arrival.Value.AddSeconds(-1) || attempted>now.AddMinutes(1))
                        return Results.BadRequest("Час спроби поза межами перебування на зупинці. Перевірте годинник пристрою.");
                    var success=input.Action=="deliver";
                    var reason=success?null:input.Reason?.Trim();
                    if(!success && string.IsNullOrWhiteSpace(reason)) return Results.BadRequest("Укажіть причину невдалої доставки.");
                    if(reason?.Length>300 || input.Comment?.Length>1000) return Results.BadRequest("Скоротіть опис доставки.");
                    byte[]? photo=null;
                    if(input.Photo!=null)
                    {
                        if(input.Photo.Length>800000) return Results.BadRequest("Завелике фото.");
                        try { photo=Convert.FromBase64String(input.Photo); }
                        catch(FormatException) { return Results.BadRequest("Помилка читання фото."); }
                        if(photo.Length<4 || photo[0]!=255 || photo[1]!=216 || photo[^2]!=255 || photo[^1]!=217)
                            return Results.BadRequest("Потрібне фото JPEG.");
                        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO proofs VALUES({id},{input.OrderId},{photo})");
                    }
                    var result=new DeliveryResult {Comment=input.Comment?.Trim()??""};
                    var url=photo==null?null:$"/api/driver/trips/{id}/photo/{input.OrderId}";
                    if(success) result.RecordSuccess(attempted,url);
                    else result.RecordFailure(reason!,url,attempted);
                    trip.RecordStopResult(result);
                    var receipt=new Receipt(input.OrderId,state.Arrival.Value,attempted,success,reason,result.Comment,photo!=null,input.Operation,fingerprint);
                    state=state with {Arrival=null,Receipts=[..state.Receipts,receipt]};
                    var status=success?"Delivered":"Failed";
                    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE orders SET status={status},version=version+1 WHERE id={input.OrderId}");
                    break;
                default: return Results.BadRequest("Невідома дія.");
            }
        }
        catch(TransitionRejectedException ex) { return Results.Conflict(ex.Message); }
        state=state with {Phase=trip.ExecutionPhase!.Value.ToString(),Index=trip.CurrentStopIndex,Version=state.Version+1};
        var results=state.Receipts.ToDictionary(x=>x.OrderId);
        var stops=r.Stops.Select(v=>{
            var status=results.TryGetValue(v.Order.Id,out var receipt)
                ? (receipt.Success?"Delivered":"Failed") : "InProgress";
            return v with {Order=v.Order with {Status=status}};
        }).ToArray();
        data.Routes[index]=r with {Status=trip.Status.ToString(),Execution=state,Stops=stops};
        var saving=System.Diagnostics.Stopwatch.GetTimestamp();
        await SaveTrips(db,planId,data);
        await RouteEvent(db,ctx,actor,planId,input.Action,r,data.Routes[index]);
        await tx.CommitAsync();
        ctx.Stage("db.trip",saving);
        if(delivery)ctx.Stage("sync",sync);
        return Results.Ok(state);
    }
}
