using DeliveryPlanning;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RouteOptimizer.Persistence;

namespace RouteOptimizer.Api;

[DbContext(typeof(RoutingDb))]
[Migration("20261213000400_Fleet")]
public sealed class Fleet : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE depots ADD COLUMN hours text NOT NULL DEFAULT '09:00–18:00',
            ADD COLUMN contact text NOT NULL DEFAULT '', ADD COLUMN active boolean NOT NULL DEFAULT true,
            ADD COLUMN version bigint NOT NULL DEFAULT 1, ADD UNIQUE(company_id,id);
        CREATE TABLE vehicles (
            id bigint GENERATED ALWAYS AS IDENTITY (START WITH 7) PRIMARY KEY,
            company_id bigint NOT NULL REFERENCES companies ON DELETE CASCADE,
            depot_id bigint NOT NULL, FOREIGN KEY(company_id,depot_id) REFERENCES depots(company_id,id) ON DELETE CASCADE,
            plate text NOT NULL, make text NOT NULL, model text NOT NULL, category text NOT NULL,
            payload double precision NOT NULL CHECK(payload>0), volume double precision NOT NULL CHECK(volume>0),
            status text NOT NULL CHECK(status IN ('Active','InRepair','Decommissioned')),
            version bigint NOT NULL DEFAULT 1
        );
        CREATE UNIQUE INDEX vehicle_plate ON vehicles(company_id,replace(plate,' ',''));
        CREATE TABLE shifts (
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            driver_id bigint NOT NULL REFERENCES employees ON DELETE CASCADE,
            work_date date NOT NULL, starts time NOT NULL, ends time NOT NULL, work boolean NOT NULL,
            pause int NOT NULL CHECK(pause>=0),version bigint NOT NULL DEFAULT 1,
            UNIQUE(driver_id,work_date,starts), CHECK(NOT work OR starts<ends)
        );
        ALTER TABLE companies ADD COLUMN fleet_seeded boolean NOT NULL DEFAULT false;
        """);

    internal static Task Seed(RoutingDb db) => db.Database.ExecuteSqlRawAsync("""
        INSERT INTO vehicles(company_id,depot_id,plate,make,model,category,payload,volume,status)
        SELECT c.id,d.id,v.plate,v.make,v.model,v.category,v.kg,v.m3,v.status
        FROM companies c JOIN depots d ON d.company_id=c.id JOIN (VALUES
            ('north','Північне','AA 4521 BK','Renault','Kangoo','B',650,3.5,'Active'),
            ('north','Центральне','KA 8720 AB','Ford','Transit','B',1400,10.0,'Active'),
            ('north','Північне','KA 6341 BE','Iveco','Daily','C',3100,16.0,'InRepair'),
            ('north','Центральне','AA 8922 CE','Fiat','Doblo','B',750,4.2,'Decommissioned'),
            ('west','Західне','AM 7112 AO','Citroën','Jumper','B',1320,9.0,'Active')
        ) v(key,depot,plate,make,model,category,kg,m3,status)
          ON v.key=c.demo_key AND d.name=v.depot WHERE NOT c.fleet_seeded ORDER BY v.plate;
        INSERT INTO shifts(driver_id,work_date,starts,ends,work,pause)
        SELECT e.id,(now() AT TIME ZONE 'Europe/Kyiv')::date+v.days,v.a::time,v.b::time,v.work,v.pause
        FROM employees e JOIN companies c ON c.id=e.company_id CROSS JOIN (VALUES
            (0,'08:00','17:00',true,45),(1,'00:00','00:00',false,0)
        ) v(days,a,b,work,pause)
        WHERE c.demo_key='north' AND NOT c.fleet_seeded AND e.email='driver@north.example.test';
        UPDATE companies SET fleet_seeded=true WHERE demo_key IN ('north','west') AND NOT fleet_seeded;
        """);
}

public record DepotRow(long Id, string Name, string Contact, string Hours, bool Active, string Address,
    double Latitude, double Longitude, long Version);
public record VehicleRow(long Id, long DepotId, string Plate, string Make, string Model, string Category,
    double Payload, double Volume, string Status, long Version);

public static partial class AccountEndpoints
{
    private static void MapFleet(RouteGroupBuilder admin)
    {
        admin.MapGet("/fleet", async (RoutingDb db, HttpContext ctx) =>
        {
            var company = Actor(ctx).CompanyId;
            var depots = await db.Database.SqlQuery<DepotRow>($"""
                SELECT id "Id",name "Name",contact "Contact",hours "Hours",active "Active",address "Address",
                    latitude "Latitude",longitude "Longitude",version "Version"
                FROM depots WHERE company_id={company} ORDER BY id
                """).ToListAsync();
            var vehicles = await db.Database.SqlQuery<VehicleRow>($"""
                SELECT id "Id",depot_id "DepotId",plate "Plate",make "Make",model "Model",category "Category",
                    payload "Payload", volume "Volume",status "Status", version "Version"
                FROM vehicles WHERE company_id={company} ORDER BY id
                """).ToListAsync();
            var hours = await db.Database.SqlQuery<string>($"SELECT hours FROM companies WHERE id={company}").ToListAsync();
            return Results.Ok(new { depots, vehicles, hours=hours.Single() });
        });
        admin.MapPost("/depots", SaveDepot);
        admin.MapPost("/vehicles", SaveVehicle);
    }

    private static async Task<IResult> SaveDepot(DepotRow d,RoutingDb db,HttpContext ctx)
    {
        var hours = d.Hours?.Split('–');
        if (!ValidName(d.Name) || d.Contact is not { Length: <=120 } || hours is not { Length:2 } ||
            !Hours(hours[0],hours[1]) || string.IsNullOrWhiteSpace(d.Address) || d.Address.Length>250 ||
            !new Coordinate(d.Latitude,d.Longitude).IsValid())
            return Results.BadRequest("Перевірте назву, адресу, координати й години роботи.");
        var actor = Actor(ctx);
        await using var tx = await db.Database.BeginTransactionAsync();
        var id = d.Id;
        if (id==0)
        {
            var ids = await db.Database.SqlQuery<long>($"""
                INSERT INTO depots(company_id,name,address,latitude,longitude,hours,contact,active)
                VALUES ({actor.CompanyId},{d.Name.Trim()},{d.Address.Trim()},{d.Latitude},{d.Longitude},
                    {d.Hours},{d.Contact.Trim()},{d.Active}) RETURNING id
                """).ToListAsync();
            id = ids.Single();
        }
        else
        {
            var n = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE depots SET name={d.Name.Trim()},address={d.Address.Trim()},latitude={d.Latitude},
                    longitude={d.Longitude},hours={d.Hours},contact={d.Contact.Trim()},active={d.Active},version=version+1
                WHERE company_id={actor.CompanyId} AND id={id} AND version={d.Version}
                """);
            if (n!=1) return Stale();
        }
        await LogChange(db,ctx,actor,d.Id==0?"create":"update","depot",id);
        await tx.CommitAsync();
        return Results.Ok(new { id });
    }

    private static async Task<IResult> SaveVehicle(VehicleRow v,RoutingDb db,HttpContext ctx)
    {
        if (!ValidName(v.Plate) || !ValidName(v.Make) || !ValidName(v.Model) || !ValidName(v.Category) ||
            v.Payload<=0 || v.Volume<=0 || !Enum.GetNames<VehicleStatus>().Contains(v.Status))
            return Results.BadRequest("Перевірте дані автомобіля. Місткість і вантажність мають бути додатними.");
        var actor = Actor(ctx);
        var plate = v.Plate.Trim().ToUpperInvariant();
        await using var tx = await db.Database.BeginTransactionAsync();
        var depots = await db.Database.SqlQuery<long>($"""
            SELECT id FROM depots WHERE company_id={actor.CompanyId} AND id={v.DepotId} FOR SHARE
            """).ToListAsync();
        if (depots.Count==0) return Results.NotFound("Депо не знайдено.");
        var id = v.Id;
        if (id==0)
        {
            var ids = await db.Database.SqlQuery<long>($"""
                INSERT INTO vehicles(company_id,depot_id,plate,make,model,category,payload,volume,status)
                VALUES ({actor.CompanyId},{v.DepotId},{plate},{v.Make.Trim()},{v.Model.Trim()},{v.Category.Trim()},
                    {v.Payload},{v.Volume},{v.Status}) RETURNING id
                """).ToListAsync();
            id = ids.Single();
        }
        else
        {
            var n = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE vehicles SET depot_id={v.DepotId},plate={plate},make={v.Make.Trim()},model={v.Model.Trim()},
                    category={v.Category.Trim()},payload={v.Payload},volume={v.Volume},status={v.Status},version=version+1
                WHERE company_id={actor.CompanyId} AND id={id} AND version={v.Version}
                """);
            if (n!=1) return Stale();
        }
        await LogChange(db,ctx,actor,v.Id==0?"create":"update","vehicle",id);
        await tx.CommitAsync();
        return Results.Ok(new { id });
    }
}
