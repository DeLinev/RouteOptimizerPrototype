using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RouteOptimizer.Persistence;
using System.Text.Json;

namespace RouteOptimizer.Api;

[DbContext(typeof(RoutingDb))]
[Migration("20261215000300_History")]
public sealed class History : Migration
{
    protected override void Up(MigrationBuilder m)=>m.Sql("""
        ALTER TABLE audit_events ADD actor_name text, ADD actor_role text, ADD route_id uuid,
            ADD reason text, ADD changes jsonb NOT NULL DEFAULT '{}';
        UPDATE audit_events a SET actor_name=e.full_name,actor_role=e.role FROM employees e WHERE e.id=a.actor_id;
        UPDATE audit_events a SET route_id=COALESCE(x.route_id,substring(a.action from 1+strpos(a.action,'-'))::uuid)
            FROM assignments x WHERE a.entity='route' AND x.id::text=substring(a.action from 1+strpos(a.action,'-'));
        UPDATE audit_events SET route_id=right(action,36)::uuid WHERE route_id IS NULL AND entity='route'
            AND action ~ '-[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$';
        UPDATE audit_events SET action=split_part(action,'-',1) WHERE entity='route' AND route_id IS NOT NULL;
        UPDATE audit_events SET action='assign',outcome='rejected' WHERE action='rejected' AND entity='route';
        CREATE INDEX company_history ON audit_events(company_id,event_time DESC,id DESC);
        CREATE INDEX route_history ON audit_events(company_id,route_id);
        -- Передаємо тільки дозволені поля в межах поточної транзакції.
        CREATE FUNCTION track_fields() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE a jsonb:=coalesce(to_jsonb(OLD),'{}'); b jsonb:=coalesce(to_jsonb(NEW),'{}');
          field text; delta jsonb:='{}';
        BEGIN
          FOREACH field IN ARRAY ARRAY['status','role','active','category','payload','volume','depot_id','weight',
              'delivery','starts','ends','minutes','driver_id','work_date','work','pause','actual_start','actual_end',
              'hours','name','plate','make','model','full_name','phone','contact','address','customer','license','latitude','longitude']
          LOOP
            IF a->field IS DISTINCT FROM b->field THEN
              IF field IN ('full_name','phone','contact','address','customer','license','latitude','longitude') THEN
                delta:=delta||jsonb_build_object(field,jsonb_build_array(null,'приховано'));
              ELSE
                delta:=delta||jsonb_build_object(field,jsonb_build_array(a->field,b->field));
              END IF;
            END IF;
          END LOOP;
          PERFORM set_config('reis.'||TG_TABLE_NAME,jsonb_build_object('id',coalesce(b->'id',a->'id'),'delta',delta)::text,true);
          RETURN NULL;
        END $$;
        DO $$ DECLARE t text;
        BEGIN
          FOREACH t IN ARRAY ARRAY['companies','employees','depots','vehicles','shifts','orders','plans'] LOOP
            EXECUTE format('CREATE TRIGGER fields AFTER INSERT OR UPDATE OR DELETE ON %I FOR EACH ROW EXECUTE FUNCTION track_fields()',t);
          END LOOP;
        END $$;
        CREATE FUNCTION enrich_audit() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE snapshot jsonb;
        BEGIN
          SELECT full_name,role INTO NEW.actor_name,NEW.actor_role FROM employees
            WHERE id=NEW.actor_id AND company_id=NEW.company_id;
          IF NEW.outcome='success' AND NEW.entity IN ('company','employee','depot','vehicle','shift','order','plan') THEN
            snapshot:=nullif(current_setting('reis.'||CASE WHEN NEW.entity='company' THEN 'companies' ELSE NEW.entity||'s' END,true),'')::jsonb;
            IF (snapshot->>'id')::bigint=NEW.entity_id THEN NEW.changes:=snapshot->'delta'; END IF;
          END IF;
          IF NEW.outcome='rejected' AND NEW.action='login' THEN NEW.reason:='Не вдалося підтвердити облікові дані.'; END IF;
          RETURN NEW;
        END $$;
        CREATE TRIGGER enrich BEFORE INSERT ON audit_events FOR EACH ROW EXECUTE FUNCTION enrich_audit();
        """);
}

public record HistoryRow(long Id,DateTime Time,long? ActorId,string? Name,string? Role,string Action,string Entity,
    long Number,Guid? Route,string Outcome,string? Reason,string Request,string Changes);
public record StaffChoice(long Id,string Name);
public static partial class AccountEndpoints
{
    private static async Task<IResult> BrowseHistory(HttpContext ctx,RoutingDb db,DateOnly? from,DateOnly? to,
        long? employee,string? action,string? entity,string? number,string? outcome,string? q,bool? oldest,int? page)
    {
        if(from>to || to==DateOnly.MaxValue || page is <1 or >1000000) return Results.BadRequest("Перевірте період і сторінку.");
        long company=Actor(ctx).CompanyId;
        var rows=db.Database.SqlQuery<HistoryRow>($"""
            SELECT id "Id",event_time "Time",actor_id "ActorId",actor_name "Name",actor_role "Role",
                action "Action",entity "Entity",entity_id "Number",route_id "Route",outcome "Outcome",
                reason "Reason",request_id "Request",changes::text "Changes"
            FROM audit_events WHERE company_id={company}
              AND ({from}::date IS NULL OR event_time >= ({from}::date::timestamp AT TIME ZONE 'Europe/Kyiv'))
              AND ({to}::date IS NULL OR event_time < (({to}::date+1)::timestamp AT TIME ZONE 'Europe/Kyiv'))
            """);
        if(employee.HasValue)rows=rows.Where(x=>x.ActorId==employee);
        if(action!=null)rows=rows.Where(x=>x.Action==action);
        if(entity!=null)rows=rows.Where(x=>x.Entity==entity);
        if(outcome!=null)rows=rows.Where(x=>x.Outcome==outcome);
        if(number!=null)
        {
            if(Guid.TryParse(number,out var route)) rows=rows.Where(x=>x.Route==route);
            else if(long.TryParse(number,out var n)) rows=rows.Where(x=>x.Number==n);
            else return Results.BadRequest("Введіть номер об’єкта або ідентифікатор рейсу.");
        }
        if(!string.IsNullOrWhiteSpace(q))
        {
            var term=q.Trim().ToLowerInvariant();
            rows=rows.Where(x=>(x.Name??"").ToLower().Contains(term)||x.Request.ToLower().Contains(term)||
                (x.Reason??"").ToLower().Contains(term)||x.Action.Contains(term)||x.Number.ToString().Contains(term)||
                (x.Route??Guid.Empty).ToString().Contains(term)||x.Changes.ToLower().Contains(term));
        }
        int total=await rows.CountAsync();
        var sorted=oldest==true?rows.OrderBy(x=>x.Time).ThenBy(x=>x.Id):rows.OrderByDescending(x=>x.Time).ThenByDescending(x=>x.Id);
        var items=await sorted.Skip(((page??1)-1)*20).Take(20).ToListAsync();
        var employees=await db.Database.SqlQuery<StaffChoice>($"""
            SELECT id "Id",full_name "Name" FROM employees WHERE company_id={company} ORDER BY full_name,id
            """).ToListAsync();
        var actions=await db.Database.SqlQuery<string>($"SELECT DISTINCT action FROM audit_events WHERE company_id={company} ORDER BY action").ToListAsync();
        return Results.Ok(new {total,items,employees,actions});
    }

    private static Task RouteEvent(RoutingDb db,HttpContext ctx,Account actor,long plan,string action,
        Itinerary? before,Itinerary? after,string? reason=null,Guid? key=null)
    {
        var changes=new Dictionary<string,object?[]>();
        void Change(string field,object? a,object? b)
        {
            if(!Equals(a,b))changes.Add(field,[a,b]);
        }
        string? Sequence(Itinerary? r)=>r==null?null:string.Join(", ",r.Stops.Select(v=>v.Order.Id));
        Change("status",before?.Status,after?.Status);
        Change("phase",before?.Execution?.Phase,after?.Execution?.Phase);
        Change("driver_id",before?.AssignedDriver?.Id,after?.AssignedDriver?.Id);
        Change("vehicle_id",before?.AssignedCar?.Id,after?.AssignedCar?.Id);
        Change("stops",Sequence(before),Sequence(after));
        Change("processed",before?.Execution?.Index,after?.Execution?.Index);
        Change("attempt",before?.Execution?.Receipts.LastOrDefault()?.Time,after?.Execution?.Receipts.LastOrDefault()?.Time);
        var route=key??before?.Id??after?.Id;
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audit_events(company_id,actor_id,action,entity,entity_id,outcome,request_id,route_id,reason,changes)
            VALUES({actor.CompanyId},{actor.Id},{action},'route',{plan},{(reason==null?"success":"rejected")},
                {ctx.TraceIdentifier},{route},{reason},{JsonSerializer.Serialize(changes)}::jsonb)
            """);
    }
}
