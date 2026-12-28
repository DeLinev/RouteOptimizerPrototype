using DeliveryPlanning;
using Microsoft.EntityFrameworkCore;
using RouteOptimizer.Persistence;

namespace RouteOptimizer.Api;

public record DriverRow(long Id,string Name,string Email);
public record ShiftRow(long Id,long DriverId,DateOnly Date,TimeOnly Start,TimeOnly End,bool Work,int Pause,long Version)
{
    internal ShiftSchedule ToSchedule() => new(Date.ToDateTime(Start),
        Work ? Date.ToDateTime(End) : Date.AddDays(1).ToDateTime(TimeOnly.MinValue),Work,Pause);
}
public record ShiftBatch(ShiftRow Shift,int Days);

public static partial class AccountEndpoints
{
    private static void MapCalendar(RouteGroupBuilder dispatcher)
    {
        dispatcher.MapGet("/calendar", async (RoutingDb db, HttpContext ctx) =>
        {
            var company = Actor(ctx).CompanyId;
            var drivers = await db.Database.SqlQuery<DriverRow>($"""
                SELECT id "Id",full_name "Name",email "Email" FROM employees
                WHERE company_id={company} AND role='Driver' AND active AND password_hash<>'' ORDER BY id
                """).ToListAsync();
            var shifts = await db.Database.SqlQuery<ShiftRow>($"""
                SELECT s.id "Id",driver_id "DriverId",work_date "Date", starts "Start",ends "End",
                    work "Work",pause "Pause",s.version "Version"
                FROM shifts s JOIN employees e ON s.driver_id=e.id
                WHERE e.company_id={company} AND e.active ORDER BY work_date,starts
                """).ToListAsync();
            var hours = await db.Database.SqlQuery<string>($"SELECT hours FROM companies WHERE id={company}").ToListAsync();
            var actual=await db.Database.SqlQuery<WorkPeriod>($"""
                SELECT s.id "Id",work_date "Date",starts "Start",ends "End",pause "Pause",actual_start "ActualStart",actual_end "ActualEnd"
                FROM shifts s JOIN employees e ON e.id=s.driver_id WHERE e.company_id={company} AND actual_start IS NOT NULL
                """).ToListAsync();
            return Results.Ok(new { drivers,shifts,actual,hours=hours.Single() });
        });
        dispatcher.MapPost("/shifts", SaveShifts);
        dispatcher.MapDelete("/shifts/{id:long}", async (long id,long version,RoutingDb db,HttpContext ctx) =>
        {
            var actor = Actor(ctx);
            await using var tx = await db.Database.BeginTransactionAsync();
            var n = await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM shifts s USING employees e WHERE s.driver_id=e.id AND e.company_id={actor.CompanyId}
                    AND actual_start IS NULL AND s.id={id} AND s.version={version}
                """);
            if (n!=1) return Stale();
            await LogChange(db,ctx,actor,"delete","shift",id);
            await tx.CommitAsync();
            return Results.Ok();
        });
    }

    private static async Task<IResult> SaveShifts(ShiftBatch batch,RoutingDb db,HttpContext ctx)
    {
        var s = batch.Shift;
        if (s==null || batch.Days is <1 or >366 || s.Date==default || s.Date.DayNumber+batch.Days>DateOnly.MaxValue.DayNumber ||
            s.Id!=0 && batch.Days!=1 || s.Work && (s.Start>=s.End || s.Pause<0 || s.Pause>(s.End-s.Start).TotalMinutes))
            return Results.BadRequest("Перевірте дати, межі зміни й тривалість перерви.");
        if (!s.Work) s=s with { Start=default,End=default,Pause=0 };
        var actor = Actor(ctx);
        await using var tx = await db.Database.BeginTransactionAsync();
        // Серіалізуємо перевірку та запис у межах одного водія.
        var drivers = await db.Database.SqlQuery<long>($"""
            SELECT id FROM employees WHERE id={s.DriverId} AND company_id={actor.CompanyId} AND role='Driver'
                AND active AND password_hash<>'' FOR UPDATE
            """).ToListAsync();
        if (drivers.Count==0) return Results.NotFound("Водій недоступний.");
        var others = await db.Database.SqlQuery<ShiftRow>($"""
            SELECT id "Id",driver_id "DriverId",work_date "Date",starts "Start",ends "End",work "Work",
                pause "Pause",version "Version" FROM shifts WHERE driver_id={s.DriverId} AND id<>{s.Id}
                AND work_date>={s.Date} AND work_date<{s.Date.AddDays(batch.Days)}
            """).ToListAsync();
        var items = Enumerable.Range(0,batch.Days).Select(i=>s with { Date=s.Date.AddDays(i) }).ToList();
        foreach (var item in items)
        {
            var shift = item.ToSchedule();
            if (others.Any(o=>shift.HasConflictWith(o.ToSchedule())))
                return Results.Conflict($"На {item.Date:dd.MM.yyyy} уже є зміна або вихідний у цей час.");
        }
        foreach (var item in items)
        {
            var id = item.Id;
            if (id==0)
            {
                var ids = await db.Database.SqlQuery<long>($"""
                    INSERT INTO shifts(driver_id,work_date,starts,ends,work,pause)
                    VALUES ({s.DriverId},{item.Date},{s.Start},{s.End},{s.Work},{s.Pause}) RETURNING id
                    """).ToListAsync();
                id=ids.Single();
            }
            else
            {
                var n = await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE shifts SET work_date={item.Date},starts={s.Start},ends={s.End},work={s.Work},
                        pause={s.Pause},version=version+1 WHERE actual_start IS NULL AND id={id} AND driver_id={s.DriverId} AND version={s.Version}
                    """);
                if (n!=1) return Stale();
            }
            await LogChange(db,ctx,actor,s.Id==0?"create":"update","shift",id);
        }
        await tx.CommitAsync();
        return Results.Ok();
    }
}
