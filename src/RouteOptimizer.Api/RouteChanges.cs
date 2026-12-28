using DeliveryPlanning;
using Microsoft.EntityFrameworkCore;
using RouteOptimizer.Persistence;

namespace RouteOptimizer.Api;

public record RouteChange(long Version,string Action,Guid RouteId=default,long OrderId=0,
    long[]? Sequence=null,DateOnly? Date=null,Pair? Reserve=null,bool Confirm=false);

public static partial class AccountEndpoints
{
    private static async Task<IResult> ChangeRoute(long id,RouteChange input,HttpContext ctx,RoutingDb db)
    {
        var actor=Actor(ctx);
        await using var tx=await db.Database.BeginTransactionAsync();
        var ids=await db.Database.SqlQuery<long>($"""
            SELECT id FROM plans WHERE id={id} AND company_id={actor.CompanyId} AND version={input.Version}
                FOR UPDATE
            """).ToListAsync();
        if (ids.Count==0) return Stale();
        var original=await ResultFor(db,id);
        if (original==null || original.Routes.Any(r=>r.Status!="Draft" && (input.Action=="reserve" || r.Id==input.RouteId)))
            return Results.Conflict("Змінювати можна лише чернетки рейсів.");
        var summary=(await Summaries(db,actor.CompanyId,id)).Single();
        var rows=await PlanOrders(db,id,actor.CompanyId);
        var wasRouted=original.Routes.SelectMany(r=>r.Stops).Select(s=>s.Order.Id).ToHashSet();
        var oldOrders=original.Remaining.Select(x=>x.Order).Concat(original.Routes.SelectMany(r=>r.Stops)
            .Select(s=>s.Order)).ToDictionary(o=>o.Id);
        if (rows.Count!=oldOrders.Count || rows.Any(row=>!oldOrders.TryGetValue(row.Id,out var old)
            || row.Status!=(old.Status is "Delivered" or "Failed" or "InProgress"?old.Status:wasRouted.Contains(row.Id)?"Assigned":"Unassigned")
            || row with {Status=old.Status,Version=old.Version}!=old))
            return Results.Conflict("Склад замовлень змінився. Перевірте план.");
        if (input.Action=="reserve")
        {
            var pair=input.Reserve;
            if (pair==null || original.Remaining.Length==0 ||
                !original.ReserveCars.Any(v=>v.Id==pair.VehicleId) || !original.ReserveDrivers.Any(d=>d.Id==pair.DriverId))
                return Results.Conflict("Ця пара недоступна в резерві плану.");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO plan_pairs(company_id,plan_id,vehicle_id,driver_id)
                VALUES ({actor.CompanyId},{id},{pair.VehicleId},{pair.DriverId})
                """);
        }
        AssemblyPlan state;
        try
        {
            var depot=await LoadOrigin(db,actor.CompanyId,summary.DepotId);
            if (depot.Latitude!=original.Depot.Latitude || depot.Longitude!=original.Depot.Longitude)
                return Results.Conflict("Координати депо змінилися. Потрібен новий план.");
            state=new AssemblyPlan(depot,summary.Date,rows);
            await state.CheckResources(db,actor.CompanyId,id,summary.DepotId);
        }
        catch (InvalidOperationException ex) { return Results.Conflict(ex.Message); }
        // Нова пара може лише скоротити початковий резерв.
        state.ReserveCars=state.ReserveCars.Where(v=>original.ReserveCars.Any(c=>c.Id==v.Id)).ToArray();
        state.ReserveDrivers=state.ReserveDrivers.Where(d=>original.ReserveDrivers.Any(c=>c.Id==d.Id)).ToArray();
        var plan=state.Plan;
        var matrix=original.Matrix.Restore();
        plan.UseMatrix(state.Optimizer,matrix);
        var orders=state.Rows.ToDictionary(x=>x.Value.Id,x=>x.Key);
        foreach (var pending in original.Remaining)
            state.Optimizer.Reasons[orders[pending.Order.Id]]=pending.Reasons.ToHashSet();
        foreach (var saved in original.Routes)
        {
            var car=state.Cars.Single(v=>v.Value.Id==saved.Car.Id).Key;
            var driver=state.Drivers.Single(v=>v.Value.Id==saved.Driver.Id).Key;
            var shift=driver.Shifts.SingleOrDefault(s=>s.IsDriverAvailable(saved.Start));
            if (shift==null && input.Action!="reserve")
                return Results.Conflict("Графік водія змінився. Перевірте час початку рейсу.");
            var limit=shift?.EndTime.AddMinutes(-shift.BreakDurationMin)??saved.Limit;
            var route=plan.RestoreDraft(saved.Stops.Select(v=>new RouteStop(orders[v.Order.Id])).ToArray(),
                car,driver,saved.Start,limit<plan.ClosingTime?limit:plan.ClosingTime);
            state.Keys.Add(route,saved.Id);
        }
        var target=state.Keys.FirstOrDefault(k=>k.Value==input.RouteId).Key;
        orders.TryGetValue(input.OrderId,out var order);
        if (input.Action is "cancel" or "postpone" or "add" &&
            (order==null || !plan.GetUnassignedOrders().Contains(order)))
            return Results.Conflict("Потрібне нерозподілене замовлення цього плану.");
        switch(input.Action)
        {
            case "reserve":
                // С-02. Усі зміни, включаючи додану пару, фіксуємо однією транзакцією.
                foreach(var draft in plan.Routes.ToArray()) plan.RemoveRoute(draft);
                try { state.Optimizer.Optimize(plan,matrix); }
                catch(TimeoutException ex) { return Results.Conflict(ex.Message); }
                break;
            case "postpone":
            case "cancel":
                if (input.Action=="postpone" && (input.Date==null || input.Date<=summary.Date))
                    return Results.BadRequest("Виберіть пізнішу дату.");
                var other=await db.Database.SqlQuery<long>($"""
                    SELECT plan_id FROM plan_orders WHERE order_id={input.OrderId} AND plan_id<>{id}
                    """).ToListAsync();
                if (other.Count>0) return Results.Conflict("Спочатку вилучіть замовлення з інших чернеток.");
                if (input.Action=="postpone") order!.Reschedule(input.Date!.Value);
                else order!.Cancel();
                plan.RemoveOrder(order);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE FROM plan_orders WHERE plan_id={id} AND order_id={input.OrderId}
                    """);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE orders SET status={order.Status.ToString()},delivery={order.DeliveryDate},version=version+1
                    WHERE id={input.OrderId} AND company_id={actor.CompanyId}
                    """);
                break;
            case "add" when target!=null:
                target.AddStop(new RouteStop(order!));
                break;
            case "remove" when target!=null:
                var stop=target.Stops.SingleOrDefault(s=>s.Order==order);
                if (stop==null) return Results.BadRequest("Зупинка не належить рейсу.");
                target.RemoveStop(stop);
                break;
            case "reorder" when target!=null:
                var stops=target.Stops.ToDictionary(s=>state.Rows[s.Order].Id,s=>s.StopId);
                if (input.Sequence==null || input.Sequence.Length!=stops.Count ||
                    !stops.Keys.ToHashSet().SetEquals(input.Sequence))
                    return Results.BadRequest("Потрібна перестановка всіх зупинок рейсу.");
                target.ReorderStops(input.Sequence.Select(n=>stops[n]).ToArray());
                break;
            default: return Results.BadRequest("Перевірте дію й вибраний рейс.");
        }
        var output=state.Export(original.Matrix);
        for(var i=0;i<output.Routes.Length;i++)
            if(original.Routes.FirstOrDefault(r=>r.Id==output.Routes[i].Id && r.Status!="Draft") is {} frozen)
                output.Routes[i]=frozen;
        var warnings=output.Routes.Where(r=>r.Id==input.RouteId).SelectMany(r=>r.Warnings).ToList();
        if (!input.Confirm && (warnings.Count>0 || input.Action=="add"))
        {
            if (warnings.Count==0) warnings.Add("Включити замовлення до рейсу вручну?");
            return Results.Ok(new { warnings });
        }
        var released=wasRouted.Except(output.Routes.SelectMany(r=>r.Stops).Select(s=>s.Order.Id)).ToArray();
        if (released.Length>0)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE orders SET status='Unassigned',version=version+1 WHERE id=ANY({released}) AND company_id={actor.CompanyId}
                """);
        await SaveResult(db,id,output);
        foreach(var previous in original.Routes.Where(r=>input.Action=="reserve" || r.Id==input.RouteId))
        {
            var next=output.Routes.SingleOrDefault(r=>r.Id==previous.Id);
            await RouteEvent(db,ctx,actor,id,next==null?"discard":input.Action,previous,next);
        }
        foreach(var route in output.Routes.Where(r=>!original.Routes.Any(x=>x.Id==r.Id)))
            await RouteEvent(db,ctx,actor,id,"create",null,route);
        await LogChange(db,ctx,actor,input.Action,"plan",id);
        if (input.OrderId>0) await LogChange(db,ctx,actor,input.Action,"order",input.OrderId);
        await tx.CommitAsync();
        return Results.Ok(new {calculation=output,version=input.Version+1});
    }
}
