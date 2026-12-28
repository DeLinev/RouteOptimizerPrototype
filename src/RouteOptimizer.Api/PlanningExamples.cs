using Microsoft.EntityFrameworkCore;
using RouteOptimizer.Persistence;

namespace RouteOptimizer.Api;

internal static class PlanningExamples
{
    // С-02 та С-03. Номери нижчі за початок робочих послідовностей.
    internal static Task<int> Seed(RoutingDb db) => db.Database.ExecuteSqlRawAsync("""
        INSERT INTO plans(id,company_id,depot_id,creator_id,delivery,request_key)
        SELECT sample.id,p.company_id,p.depot_id,p.creator_id,sample.day::date,gen_random_uuid()
        FROM plans p CROSS JOIN (VALUES (40,'2026-10-06'),(41,'2026-10-07')) sample(id,day)
        WHERE p.id=42 AND NOT EXISTS (SELECT FROM plans WHERE id=40)
        ON CONFLICT DO NOTHING;
        """);

    internal static Task Populate(RoutingDb db) => db.Database.ExecuteSqlRawAsync("""
        INSERT INTO vehicles(company_id,depot_id,plate,make,model,category,payload,volume,status)
        SELECT company_id,depot_id,plate,'Renault','Twizy Cargo','B',100,0.18,'Active' FROM plans
        CROSS JOIN (VALUES ('KA 6040 AK'),('KA 6041 AK')) v(plate)
        WHERE id=40 ON CONFLICT DO NOTHING;
        INSERT INTO orders(id,company_id,delivery,customer,phone,address,weight,volume,starts,ends,minutes,latitude,longitude,source)
        SELECT v.oid,p.company_id,p.delivery,v.customer,v.phone,v.address,v.kg,0.06,v.a::time,v.b::time,
            10,v.lat,v.lon,'example:'||v.oid
        FROM plans p JOIN (VALUES
            (40,1083,'Ірина Косач','050 000 1083','Київ, Хрещатик, 22',60,'09:00','14:00',50.447,30.523),
            (40,1084,'Юрій Дуб','050 000 1084','Київ, вул. Володимирська, 60',60,'10:00','17:00',50.441,30.511),
            (41,1085,'Анна Сич','050 000 1085','Київ, Контрактова площа, 1',12,'10:00','16:00',50.465,30.515),
            (41,1086,'Іван Макар','050 000 1086','Київ, Хрещатик, 22',17,'06:00','07:00',50.447,30.523)
        ) v(pid,oid,customer,phone,address,kg,a,b,lat,lon) ON v.pid=p.id;
        INSERT INTO plan_orders(company_id,plan_id,order_id,delivery)
        SELECT p.company_id,p.id,o.id,p.delivery FROM plans p JOIN orders o
            ON o.company_id=p.company_id AND o.delivery=p.delivery WHERE p.id IN (40,41) AND o.id BETWEEN 1083 AND 1086;
        INSERT INTO shifts(driver_id,work_date,starts,ends,work,pause)
        SELECT e.id,p.delivery,'08:00','18:00',true,30 FROM plans p JOIN employees e ON e.company_id=p.company_id
        WHERE p.id IN (40,41) AND (e.email='driver@north.example.test' OR (p.id=40 AND e.email='reserve@north.example.test'))
            AND NOT EXISTS (SELECT FROM shifts WHERE driver_id=e.id AND work_date=p.delivery);
        INSERT INTO plan_pairs(company_id,plan_id,driver_id,vehicle_id)
        SELECT p.company_id,p.id,e.id,v.id FROM plans p JOIN employees e ON e.company_id=p.company_id
        JOIN vehicles v ON v.company_id=p.company_id AND v.depot_id=p.depot_id WHERE p.id IN (40,41)
          AND v.plate='KA 6040 AK' AND e.email='driver@north.example.test';
        """);
    internal static async Task DriverDay(RoutingDb db)
    {
        await AddDay(db,39,new DateOnly(2026,10,8),1081,1082);
        await AddDay(db,38,new DateOnly(2026,10,9),1079,1080);
    }

    private static async Task AddDay(RoutingDb db,long plan,DateOnly date,long first,long second)
    {
        var n=await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO plans(id,company_id,depot_id,creator_id,delivery,request_key)
            SELECT {plan},p.company_id,p.depot_id,p.creator_id,{date},gen_random_uuid()
            FROM plans p JOIN companies c ON c.id=p.company_id
            WHERE p.id=42 AND c.demo_key='north' AND NOT EXISTS(SELECT FROM orders WHERE id IN ({first},{second}))
                AND EXISTS(SELECT FROM vehicles WHERE depot_id=p.depot_id AND plate='KA 6040 AK')
                AND EXISTS(SELECT FROM employees WHERE company_id=p.company_id AND email='driver@north.example.test')
            ON CONFLICT DO NOTHING
            """);
        if(n==0) return;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO orders(id,company_id,delivery,customer,phone,address,weight,volume,starts,ends,minutes,latitude,longitude,source)
            SELECT v.oid,p.company_id,p.delivery,v.customer,v.phone,v.address,8,0.05,'09:00','17:00',
                10,v.lat,v.lon,'example:'||v.oid
            FROM plans p CROSS JOIN (VALUES
                ({first}::bigint,'Максим Гай','050 000 '||{first}::text,'Київ, Контрактова площа, 1',50.465,30.515),
                ({second}::bigint,'Марія Ліс','050 000 '||{second}::text,'Київ, Хрещатик, 22',50.447,30.523)
            ) v(oid,customer,phone,address,lat,lon) WHERE p.id={plan};
            INSERT INTO plan_orders(company_id,plan_id,order_id,delivery)
            SELECT p.company_id,p.id,o.id,p.delivery FROM plans p JOIN orders o
                ON o.company_id=p.company_id WHERE p.id={plan} AND o.id IN ({first},{second});
            INSERT INTO shifts(driver_id,work_date,starts,ends,work,pause)
            SELECT e.id,p.delivery,'08:00','18:00',true,30 FROM plans p JOIN employees e ON e.company_id=p.company_id
            WHERE p.id={plan} AND e.email='driver@north.example.test'
                AND NOT EXISTS (SELECT FROM shifts WHERE driver_id=e.id AND work_date=p.delivery);
            INSERT INTO plan_pairs(company_id,plan_id,driver_id,vehicle_id)
            SELECT p.company_id,p.id,e.id,v.id FROM plans p JOIN employees e ON e.company_id=p.company_id
            JOIN vehicles v ON v.company_id=p.company_id AND v.depot_id=p.depot_id WHERE p.id={plan}
              AND v.plate='KA 6040 AK' AND e.email='driver@north.example.test';
            """);
    }
}
