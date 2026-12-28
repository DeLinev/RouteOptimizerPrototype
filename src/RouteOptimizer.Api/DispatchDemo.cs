using DeliveryPlanning;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using RouteOptimizer.Persistence;

namespace RouteOptimizer.Api;

public static partial class AccountEndpoints
{
    // Reserved demo plan numbers are below the generated range (43+).
    internal static async Task SeedDispatchDemo(RoutingDb db)
    {
        var today = await db.Database.SqlQueryRaw<DateOnly>(
            """SELECT (now() AT TIME ZONE 'Europe/Kyiv')::date AS "Value" """).SingleAsync();
        var company = await db.Database.SqlQueryRaw<long>(
            """SELECT id AS "Value" FROM companies WHERE demo_key='north' """).SingleAsync();
        var hasher = new PasswordHasher<string>();
        var password = Environment.GetEnvironmentVariable("NORTH_DRIVER_PASSWORD")!;
        foreach (var (login, name) in new[] {
            ("reserve","Данило Бойко"), ("courier","Ірина Савченко"),
            ("east","Микола Гнатюк"), ("city","Леся Ткаченко") })
        {
            var email = login + "@north.example.test";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO employees(company_id,email,full_name,role,password_hash)
                VALUES ({company},{email},{name},'Driver',{hasher.HashPassword(email,password)})
                ON CONFLICT(email) DO UPDATE SET password_hash=EXCLUDED.password_hash
                WHERE employees.company_id=EXCLUDED.company_id
                """);
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH profiles AS (
                SELECT e.id, row_number() OVER (ORDER BY e.email) AS n
                FROM employees e JOIN companies c ON c.id=e.company_id
                WHERE c.demo_key IN ('north','west')
            )
            UPDATE employees e SET phone='+380 50 000 '||lpad(p.n::text,4,'0')
            FROM profiles p WHERE e.id=p.id AND e.phone='';

            INSERT INTO vehicles(company_id,depot_id,plate,make,model,category,payload,volume,status)
            SELECT company_id,id,'KA 5812 CM','Peugeot','Partner','B',800,3.7,'Active'
            FROM depots WHERE company_id={company} AND name='Північне';

            INSERT INTO shifts(driver_id,work_date,starts,ends,work,pause)
            SELECT id,{today},'08:00','18:00',true,30 FROM employees
            WHERE company_id={company} AND email IN ('reserve@north.example.test','courier@north.example.test');
            """);

        // Current and previous seven-day intervals, including a second route on busy days.
        for (int ago=13; ago>=0; ago--)
        {
            var date=today.AddDays(-ago);
            await SeedDayPlan(db,company,23-ago,date,"city","KA 8720 AB",2+ago%3,
                failed:ago%4==0, late:ago%5==2);
            if (ago%3==0)
                await SeedDayPlan(db,company,36-ago/3,date,"east","KA 5812 CM",3,
                    running:ago==0, late:ago==6);
        }
        await SeedDayPlan(db,company,37,today,"driver","AA 4521 BK",2,draft:true);
    }

    private static async Task SeedDayPlan(RoutingDb db,long company,int id,DateOnly day,string login,
        string plate,int count,bool draft=false,bool running=false,bool failed=false,bool late=false)
    {
        var email=login+"@north.example.test";
        var depot=await db.Database.SqlQuery<long>($"""
            INSERT INTO plans(id,company_id,depot_id,creator_id,delivery,created_at,request_key)
            SELECT {id},{company},depot_id,e.id,{day},({day}::date-1+time '16:30') AT TIME ZONE 'Europe/Kyiv',gen_random_uuid()
            FROM vehicles v JOIN employees e ON e.company_id=v.company_id
            WHERE v.company_id={company} AND v.plate={plate} AND e.email='dispatcher@north.example.test'
            RETURNING depot_id
            """).ToListAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO plan_pairs(company_id,plan_id,driver_id,vehicle_id)
            SELECT {company},{id},e.id,v.id FROM employees e JOIN vehicles v ON v.company_id=e.company_id
            WHERE e.company_id={company} AND e.email={email} AND v.plate={plate};

            INSERT INTO shifts(driver_id,work_date,starts,ends,work,pause)
            SELECT driver_id,{day},'08:00','18:00',true,30 FROM plan_pairs pp WHERE pp.plan_id={id}
                AND NOT EXISTS (SELECT FROM shifts WHERE driver_id=pp.driver_id AND work_date={day});

            WITH added AS (
                INSERT INTO orders(company_id,delivery,customer,phone,address,weight,volume,starts,ends,minutes,latitude,longitude,source)
                SELECT {company},{day},v.customer,'050 710 '||({id}*100+i)::text,v.address,
                    12+({id}*17+i*13)%68,0.08+0.03*(({id}+i)%7),
                    time '09:00'+i*interval '25 min',time '11:00'+i*interval '25 min',
                    10+i*2,v.lat,v.lon,'dispatch:'||{id}::text||':'||i::text
                FROM generate_series(0,{count}-1) i JOIN (VALUES
                    (0,'Марта Шульга','Київ, вул. Електриків, 8',50.477,30.531),
                    (1,'Вадим Левчук','Київ, Контрактова площа, 1',50.465,30.515),
                    (2,'Лідія Мазур','Київ, Хрещатик, 22',50.447,30.523),
                    (3,'Павло Литвин','Київ, вул. Володимирська, 24',50.454,30.512),
                    (4,'Вікторія Ткач','Київ, Берестейський проспект, 5А',50.447,30.486),
                    (5,'Ігор Сокіл','Київ, Хрещатик, 78',50.442,30.520),
                    (6,'Тетяна Бондар','Київ, вул. Володимирська, 60',50.441,30.511),
                    (7,'Руслан Гриценко','Київ, майдан Незалежності, 1',50.4501,30.5234)
                ) v(n,customer,address,lat,lon) ON v.n=({id}+i)%8
                RETURNING company_id,id,delivery
            )
            INSERT INTO plan_orders(company_id,plan_id,order_id,delivery)
            SELECT company_id,{id},id,delivery FROM added;
            """);
        if (draft) return;

        var origin=await LoadOrigin(db,company,depot.Single());
        var assembly=new AssemblyPlan(origin,day,await PlanOrders(db,id,company));
        await assembly.CheckResources(db,company,id,depot.Single());
        var matrix=new LocalRouting().GetDistanceMatrix(assembly.Points);
        assembly.Optimizer.Optimize(assembly.Plan,matrix);
        var data=assembly.Export(MatrixData.From(matrix));
        var route=data.Routes.Single();
        if (route.Stops.Length!=count) throw new InvalidOperationException("Incomplete demo route");

        // PostgreSQL has the Kyiv time zone database even in the minimal Alpine deployment.
        var start=await db.Database.SqlQuery<DateTime>($"""
            SELECT {LocalTime(route.Start)} AT TIME ZONE 'Europe/Kyiv' AS "Value"
            """).SingleAsync();
        var assignment=Guid.NewGuid();
        var receipts=new List<Receipt>();
        for (int i=0;i<count;i++)
        {
            var visit=route.Stops[i];
            var order=visit.Order;
            var status="InProgress";
            if (!running || i==0)
            {
                var success=!(failed && i==count-1);
                var arrival=start.Add(visit.Arrival-route.Start).AddMinutes(late && i==count-1 ? 128 : 2+(id+i)%6);
                receipts.Add(new(order.Id,arrival,arrival.AddMinutes(order.Minutes),success,
                    success?null:(id%3==0?"Адресат недоступний":"Клієнт відсутній"),null,false));
                status=success?"Delivered":"Failed";
            }
            route.Stops[i]=visit with {Order=order with {Status=status}};
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE orders SET status={status},version=version+1 WHERE id={order.Id}");
        }
        DateTime? finished=running?null:receipts[^1].Time.AddMinutes(20);
        var execution=new TripState(2+2*receipts.Count+(running?0:1),running?"InTransit":"Returning",
            receipts.Count,start,start.AddMinutes(2),null,null,finished,receipts.ToArray());
        data.Routes[0]=route with {Status=running?"InProgress":"Completed",AssignmentId=assignment,
            AssignedCar=route.Car,AssignedDriver=route.Driver,Execution=execution};
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE shifts SET actual_start={start}-interval '15 min',actual_end={finished}::timestamptz+interval '10 min'
            WHERE driver_id={route.Driver.Id} AND work_date={day};
            INSERT INTO assignments(id,plan_id,route_id,driver_id,vehicle_id,starts,ends,accepted,delivered,shift_id,finished)
            SELECT {assignment},{id},{route.Id},{route.Driver.Id},{route.Car.Id},{LocalTime(route.Start)},
                {LocalTime(route.End)},{start}-interval '30 min',{start}-interval '29 min',id,{finished}
            FROM shifts WHERE driver_id={route.Driver.Id} AND work_date={day};
            """);
        await SaveResult(db,id,data);
    }
}
