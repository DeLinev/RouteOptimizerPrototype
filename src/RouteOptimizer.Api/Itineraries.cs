using DeliveryPlanning;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RouteOptimizer.Persistence;
using System.Text.Json;
using Trip = DeliveryPlanning.Route;
using Optimizer = DeliveryPlanning.RouteOptimizer;

namespace RouteOptimizer.Api;

[DbContext(typeof(RoutingDb))]
[Migration("20261214000300_Itineraries")]
public sealed class Itineraries : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE routing_results(
            plan_id bigint PRIMARY KEY REFERENCES plans ON DELETE CASCADE,
            result jsonb NOT NULL
        );
        CREATE TABLE routing_jobs(
            id uuid PRIMARY KEY,plan_id bigint NOT NULL REFERENCES plans ON DELETE CASCADE,
            started timestamptz NOT NULL DEFAULT now(),finished timestamptz,error text
        );
        CREATE UNIQUE INDEX one_job ON routing_jobs(plan_id) WHERE finished IS NULL;
        CREATE TABLE routed_orders(
            order_id bigint PRIMARY KEY REFERENCES orders ON DELETE CASCADE,
            plan_id bigint NOT NULL REFERENCES plans ON DELETE CASCADE,route_id uuid NOT NULL,
            position int NOT NULL, UNIQUE(route_id,position)
        );
        """);
}

public record MatrixData(Guid Id,Coordinate[] Points,double[][] Km,int[][] Minutes)
{
    public static MatrixData From(DistanceMatrix matrix)
    {
        var indices=Enumerable.Range(0,matrix.GetSize()).ToArray();
        return new(Guid.NewGuid(),matrix.Points.ToArray(),
            indices.Select(i=>indices.Select(j=>matrix.GetDistance(i,j)).ToArray()).ToArray(),
            indices.Select(i=>indices.Select(j=>matrix.GetTravelTime(i,j)).ToArray()).ToArray());
    }

    public DistanceMatrix Restore()
    {
        int n=Points.Length;
        var km=new double[n,n];
        var minutes=new int[n,n];
        for(int i=0;i<n;i++)
        for(int j=0;j<n;j++) (km[i,j],minutes[i,j])=(Km[i][j],Minutes[i][j]);
        return new(Points,km,minutes);
    }
}

public record VehicleChoice(long Id,string Plate,double Payload,double Volume);
public record PersonChoice(long Id,string Name);
public record ShiftChoice(long Id,string Name,TimeOnly Start,TimeOnly End,int Pause);
public record Origin(double Latitude,double Longitude,string Name,string Address,string Hours);
public record Visit(OrderRow Order,DateTime Arrival,int Wait,int Travel,double Km);
public record Itinerary(Guid Id,VehicleChoice Car,PersonChoice Driver,DateTime Start,DateTime End,DateTime Limit,
    double Distance,int Duration,double Weight,double Volume,Visit[] Stops,string[] Warnings,string Status="Draft",
    Guid? AssignmentId=null,VehicleChoice? AssignedCar=null,PersonChoice? AssignedDriver=null,TripState? Execution=null);
public record Pending(OrderRow Order,string[] Reasons);
public record Calculation(MatrixData Matrix,Origin Depot,VehicleChoice[] ReserveCars,
    PersonChoice[] ReserveDrivers,Itinerary[] Routes,Pending[] Remaining);
public record JobInfo(Guid Id,DateTime Started,DateTime? Finished,string? Error);
public record CalculationRequest(long Version);

// У чернетці немає підтвердженого призначення і повідомлення не надсилаються.
internal sealed class DraftNotifications : INotificationService
{
    public bool SendInvitation(string email,string activationLink)=>throw new NotSupportedException();
    public bool NotifyDriverAssignment(Driver driver,Trip route)=>throw new NotSupportedException();
    public string GetDeliveryStatus(string notificationId)=>throw new NotSupportedException();
}

internal sealed class AssemblyPlan
{
    internal RoutingPlan Plan { get; }
    internal Optimizer Optimizer { get; }=new();
    internal Dictionary<Order,OrderRow> Rows { get; }=[];
    internal Dictionary<Vehicle,VehicleChoice> Cars { get; }=[];
    internal Dictionary<Driver,PersonChoice> Drivers { get; }=[];
    internal Dictionary<Trip,Guid> Keys { get; }=[];
    internal Origin Depot { get; }
    internal Coordinate[] Points { get; }
    private readonly Company company;
    internal VehicleChoice[] ReserveCars=[];
    internal PersonChoice[] ReserveDrivers=[];

    internal AssemblyPlan(Origin depot,DateOnly date,List<OrderRow> orders,INotificationService? notifications=null)
    {
        Depot=depot;
        var location=new Coordinate(depot.Latitude,depot.Longitude,depot.Address);
        company=Company.Register("План","","","admin@example.test",depot.Address,location);
        var dispatcher=(Dispatcher)company.AddEmployee("Диспетчер","dispatcher@example.test",UserRole.Dispatcher);
        var home=company.GetDepots().Single();
        home.UpdateDetails(depot.Name,depot.Address,location);
        var hours=depot.Hours.Split('–').Select(s=>date.ToDateTime(TimeOnly.ParseExact(s,"HH:mm"))).ToArray();
        Plan=new RoutingPlan(dispatcher,home,hours[0],notifications??new DraftNotifications())
            {ClosingTime=hours[1],DeferAggregation=notifications!=null};
        foreach (var row in orders)
        {
            var order=company.ReceiveOrder(row.Name,row.Address,date,new Coordinate(row.Latitude,row.Longitude,row.Address),
                row.Weight,row.Volume,row.Minutes);
            order.CustomerPhone=row.Phone;
            order.SetTimeWindow(date.ToDateTime(row.Start),date.ToDateTime(row.End));
            Plan.AddOrder(order);
            Rows[order]=row;
        }
        Points=Rows.Keys.Select(o=>o.GeocodeAddress()).Prepend(location).DistinctBy(p=>(p.Latitude,p.Longitude)).ToArray();
    }

    internal async Task CheckResources(RoutingDb db,long companyId,long id,long depotId)
    {
        var pairs=await db.Database.SqlQuery<Pair>($"""
            SELECT vehicle_id "VehicleId",driver_id "DriverId" FROM plan_pairs WHERE plan_id={id} ORDER BY vehicle_id
            """).ToListAsync();
        var cars=await db.Database.SqlQuery<VehicleChoice>($"""
            SELECT id "Id",plate "Plate",payload "Payload",volume "Volume" FROM vehicles
            WHERE company_id={companyId} AND depot_id={depotId} AND status='Active' ORDER BY id FOR SHARE
            """).ToListAsync();
        var shifts=await db.Database.SqlQuery<ShiftChoice>($"""
            SELECT e.id "Id",e.full_name "Name",s.starts "Start",s.ends "End",s.pause "Pause"
            FROM employees e JOIN shifts s ON e.id=s.driver_id WHERE e.company_id={companyId} AND e.active
                AND e.role='Driver' AND e.password_hash<>'' AND s.work AND s.work_date={Plan.DeliveryDate}
            ORDER BY e.id,s.starts FOR SHARE OF e,s
            """).ToListAsync();
        if (pairs.Count==0) throw new InvalidOperationException("Потрібна хоча б одна пара.");
        foreach (var pair in pairs)
        {
            var car=cars.Find(v=>v.Id==pair.VehicleId);
            var crew=shifts.Where(s=>s.Id==pair.DriverId).ToArray();
            if (car==null || crew.Length==0)
                throw new InvalidOperationException("Перевірте стан автомобіля, депо та графік водія на дату плану.");
            var vehicle=company.AddVehicle(car.Plate,car.Payload,car.Volume);
            var driver=(Driver)company.AddEmployee(crew[0].Name,$"{pair.DriverId}@example.test",UserRole.Driver);
            foreach (var s in crew)
                driver.AddShift(new ShiftSchedule(Plan.DeliveryDate.ToDateTime(s.Start),Plan.DeliveryDate.ToDateTime(s.End),true,s.Pause));
            Plan.AddVehicleDriverPair(vehicle,driver);
            Cars[vehicle]=car;
            Drivers[driver]=new(pair.DriverId,crew[0].Name);
        }
        ReserveCars=cars.Except(Cars.Values).ToArray();
        ReserveDrivers=shifts.Select(s=>new PersonChoice(s.Id,s.Name)).Except(Drivers.Values).ToArray();
    }

    internal Calculation Export(MatrixData matrix)
    {
        var routes=Plan.Routes.Select(route=>{
            var time=route.PlannedStartTime;
            var visits=route.Stops.Select(s=>{
                var arrival=s.EstimatedArrivalTime;
                int wait=(int)(arrival-time).TotalMinutes-s.TravelTimeFromPrevMin;
                time=arrival.AddMinutes(s.Order.ServiceDurationMin);
                return new Visit(Rows[s.Order],arrival,wait,s.TravelTimeFromPrevMin,s.DistanceFromPrevKm);
            }).ToArray();
            return new Itinerary(Keys.GetValueOrDefault(route,Guid.NewGuid()),Cars[route.ProposedVehicle!],
                Drivers[route.ProposedDriver!],route.PlannedStartTime,route.PlannedEndTime,route.ReturnLimit,
                route.TotalDistanceKm,route.EstimatedDurationMin,visits.Sum(s=>s.Order.Weight),
                visits.Sum(s=>s.Order.Volume),visits,Optimizer.ValidateConstraints(route).ToArray());
        }).ToArray();
        var pending=Plan.GetUnassignedOrders().Select(o=>new Pending(Rows[o],
            Optimizer.Reasons.GetValueOrDefault(o)?.ToArray()??["Вилучено з рейсу"])).ToArray();
        return new(matrix,Depot,ReserveCars,ReserveDrivers,routes,pending);
    }
}

public static partial class AccountEndpoints
{
    internal static async Task<Calculation?> ResultFor(RoutingDb db,long id)
    {
        var json=await db.Database.SqlQuery<string>($"SELECT result::text FROM routing_results WHERE plan_id={id}").ToListAsync();
        return json.Count==0?null:JsonSerializer.Deserialize<Calculation>(json.Single());
    }

    private static async Task SaveResult(RoutingDb db,long id,Calculation output)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO routing_results(plan_id,result) VALUES ({id},{JsonSerializer.Serialize(output)}::jsonb)
            ON CONFLICT(plan_id) DO UPDATE SET result=excluded.result
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM routed_orders WHERE plan_id={id}");
        foreach(var route in output.Routes)
        {
            var ids=route.Stops.Select(s=>s.Order.Id).ToArray();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO routed_orders(order_id,plan_id,route_id,position)
                SELECT unnest({ids}),{id},{route.Id},generate_series(1,{ids.Length})
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE orders SET status='Assigned',version=version+1 WHERE id=ANY({ids}) AND status='Unassigned'");
        }
        var state=RoutingPlan.AggregateStatus(output.Routes.Select(r=>Enum.Parse<RouteStatus>(r.Status)).ToArray(),
            output.Remaining.Length).ToString();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE plans SET status={state},version=version+1 WHERE id={id}");
    }

    private static async Task<Origin> LoadOrigin(RoutingDb db,long company,long depot)
    {
        var depots=await db.Database.SqlQuery<Origin>($"""
            SELECT latitude "Latitude",longitude "Longitude",name "Name",address "Address",hours "Hours"
            FROM depots WHERE company_id={company} AND id={depot} AND active FOR SHARE
            """).ToListAsync();
        return depots.SingleOrDefault()??throw new InvalidOperationException("Депо недоступне.");
    }

    private static async Task<List<OrderRow>> PlanOrders(RoutingDb db,long id,long company)
    {
        return await db.Database.SqlQuery<OrderRow>($"""
            SELECT o.id "Id",o.delivery "Date",customer "Name",phone "Phone",address "Address",
                weight "Weight",volume "Volume",starts "Start",ends "End",minutes "Minutes",
                latitude "Latitude",longitude "Longitude",status "Status",version "Version"
            FROM orders o JOIN plan_orders po ON po.order_id=o.id
            WHERE po.plan_id={id} AND o.company_id={company} ORDER BY o.id FOR UPDATE OF o
            """).ToListAsync();
    }

    private static async Task<DistanceMatrix> FetchMatrix(IRoutingService service,IConfiguration config,Coordinate[] points,HttpContext ctx)
    {
        int timeout=config.GetValue("MatrixTimeoutMs",5000);
        async Task<DistanceMatrix> Fetch()
        {
            await Task.Delay(config.GetValue("MatrixDelayMs",0));
            if (config.GetValue<bool>("MatrixFailure")) throw new InvalidDataException();
            return await Task.Run(()=>service.GetDistanceMatrix(points));
        }
        var called=System.Diagnostics.Stopwatch.GetTimestamp();
        var clock=System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var result=await Fetch().WaitAsync(TimeSpan.FromMilliseconds(timeout));
            if (clock.ElapsedMilliseconds>=timeout) throw new TimeoutException();
            ctx.Stage("adapter.matrix",called,points.Length);
            return result;
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            ctx.Stage("adapter.matrix",called,points.Length,"MATRIX_TIMEOUT");
            throw new InvalidOperationException("Сплив строк очікування матриці.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ctx.Stage("adapter.matrix",called,points.Length,"MATRIX_UNAVAILABLE");
            throw new InvalidOperationException("Сервіс маршрутизації не повернув матрицю.");
        }
    }

    private static async Task<IResult> Calculate(long id,CalculationRequest input,HttpContext ctx,
        RoutingDb db,IRoutingService service,IConfiguration config)
    {
        var actor=Actor(ctx);
        var job=Guid.NewGuid();
        ctx.Items["operation"]=job;
        var queued=System.Diagnostics.Stopwatch.GetTimestamp();
        var started=await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO routing_jobs(id,plan_id) SELECT {job},id FROM plans
            WHERE company_id={actor.CompanyId} AND id={id} AND version={input.Version} AND status='Draft'
                AND NOT EXISTS (SELECT FROM routing_results WHERE plan_id={id}) ON CONFLICT DO NOTHING
            """);
        if (started==0) return Stale();
        string? error="Не вдалося завершити розрахунок.";
        try
        {
            await using var tx=await db.Database.BeginTransactionAsync();
            var locks=await db.Database.SqlQuery<long>($"""
                SELECT id FROM plans WHERE id={id} AND version={input.Version} AND status='Draft' FOR UPDATE
                """).ToListAsync();
            ctx.Stage("queue.plan",queued,locks.Count,locks.Count==0?"STALE":null);
            if (locks.Count==0) return Stale();
            var plan=(await Summaries(db,actor.CompanyId,id)).Single();
            var origin=await LoadOrigin(db,actor.CompanyId,plan.DepotId);
            var orders=await PlanOrders(db,id,actor.CompanyId);
            if (orders.Count==0 || orders.Any(o=>o.Status!="Unassigned"))
                throw new InvalidOperationException("Замовлення вже в іншому рейсі або недоступне. Перевірте склад плану.");
            var assembly=new AssemblyPlan(origin,plan.Date,orders);
            var matrixTask=FetchMatrix(service,config,assembly.Points,ctx);
            await assembly.CheckResources(db,actor.CompanyId,id,plan.DepotId);
            var matrix=await matrixTask;
            var compute=System.Diagnostics.Stopwatch.GetTimestamp();
            assembly.Optimizer.Optimize(assembly.Plan,matrix);
            ctx.Stage("optimize",compute,orders.Count);
            var saving=System.Diagnostics.Stopwatch.GetTimestamp();
            var result=assembly.Export(MatrixData.From(matrix));
            await SaveResult(db,id,result);
            foreach(var route in result.Routes) await RouteEvent(db,ctx,actor,id,"create",null,route);
            await LogChange(db,ctx,actor,"calculate","plan",id);
            await tx.CommitAsync();
            ctx.Stage("db.plan",saving,result.Routes.Length);
            error=null;
            return Results.Ok(new {job});
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            error=ex.Message;
            return Results.Conflict(error);
        }
        finally
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE routing_jobs SET finished=now(),error={error} WHERE id={job}");
            ctx.RequestServices.GetRequiredService<ILogger<Itineraries>>().LogInformation(
                "Plan {Plan} job {Job} request {RequestId} outcome {Result}",id,job,ctx.TraceIdentifier,error==null?"ok":"rejected");
        }
    }
}
