using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Net.Mail;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RouteOptimizer.Persistence;

namespace RouteOptimizer.Api;

[DbContext(typeof(RoutingDb))]
[Migration("20261213000300_Staff")]
public sealed class Staff : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE companies ADD COLUMN hours text NOT NULL DEFAULT '09:00–18:00',
            ADD COLUMN version bigint NOT NULL DEFAULT 1;
        ALTER TABLE employees ADD COLUMN license text NOT NULL DEFAULT '',
            ADD COLUMN category text NOT NULL DEFAULT '';
        CREATE TABLE invitations (
            employee_id bigint PRIMARY KEY REFERENCES employees ON DELETE CASCADE,
            mailbox text UNIQUE NOT NULL, token_hash text UNIQUE NOT NULL,
            sent timestamptz NOT NULL DEFAULT now(), expires timestamptz NOT NULL DEFAULT now()+interval '1 day'
        );
        """);
}

public record Settings(string Name, string Contact, string Start, string End, long Version);
public record StaffInput(string Name, string Email, string Role, string Phone, string License, string Category, long Version);
public record Activation(string Token, string Password);
public record MailKey(string Key);
public record StaffRow(long Id, string Name, string Email, string Role, string Phone, string License,
    string Category, long Version, string Status, string? Mailbox, DateTime? Expires);
public record CompanyRow(string Name, string Contact, string Hours, long Version);
public record Letter(string Email, string Company, string Name, DateTime Sent, DateTime Expires);

public static partial class AccountEndpoints
{
    private static bool Hours(string start, string end) =>
        TimeOnly.TryParseExact(start, "HH:mm", out var a) &&
        TimeOnly.TryParseExact(end, "HH:mm", out var b) && a < b;

    private static Task LogChange(RoutingDb db, HttpContext ctx, Account actor, string action, string entity, long id) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audit_events(company_id,actor_id,action,entity,entity_id,outcome,request_id)
            VALUES ({actor.CompanyId},{actor.Id},{action},{entity},{id},'success',{ctx.TraceIdentifier})
            """);

    private static IResult Stale() => Results.Conflict("Дані змінилися. Оновіть сторінку й повторіть дію.");

    private static RouteGroupBuilder ForRole(WebApplication app, string role)
    {
        var group = app.MapGroup("/" + role.ToLowerInvariant());
        group.AddEndpointFilter(async (context, next) =>
        {
            var ctx = context.HttpContext;
            var actor = await Current(ctx, ctx.RequestServices.GetRequiredService<RoutingDb>());
            if (actor == null) return Results.Unauthorized();
            if (actor.Role != role) return Results.StatusCode(403);
            ctx.Items[typeof(Account)] = actor;
            object? result;
            try { result=await next(context); }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation && e.TableName=="plan_orders")
            {
                result=Results.Conflict("Спочатку вилучіть замовлення зі складу плану.");
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                result=Results.Conflict("Такий запис уже існує. Перевірте введені дані.");
            }
            await RecordFailure(context,actor,result);
            return result;
        });
        return group;
    }

    private static Account Actor(HttpContext ctx) => (Account)ctx.Items[typeof(Account)]!;

    public static void MapStaff(this WebApplication app, RouteGroupBuilder admin, bool local)
    {
        admin.MapGet("/company", async (RoutingDb db, HttpContext ctx) =>
            await db.Database.SqlQuery<CompanyRow>($"""
                SELECT name "Name",contact "Contact",hours "Hours",version "Version"
                FROM companies WHERE id={Actor(ctx).CompanyId}
                """).SingleAsync());
        admin.MapPut("/company", async (Settings data, RoutingDb db, HttpContext ctx) =>
        {
            if (!ValidName(data.Name) || !ValidName(data.Contact) || !Hours(data.Start,data.End))
                return Results.BadRequest("Перевірте назву, контакти й порядок годин роботи.");
            var actor = Actor(ctx);
            await using var tx = await db.Database.BeginTransactionAsync();
            var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE companies SET name={data.Name.Trim()}, contact={data.Contact.Trim()},
                    hours={data.Start+"–"+data.End},version=version+1
                WHERE id={actor.CompanyId} AND version={data.Version}
                """);
            if (changed != 1) return Stale();
            await LogChange(db,ctx,actor,"update","company",actor.CompanyId);
            await tx.CommitAsync();
            return Results.Ok();
        });
        admin.MapGet("/staff", async (RoutingDb db, HttpContext ctx) =>
            await db.Database.SqlQuery<StaffRow>($"""
                SELECT e.id "Id",full_name "Name",email "Email",role "Role",phone "Phone",license "License",
                    category "Category",version "Version",CASE WHEN NOT active THEN 'Deactivated'
                    WHEN password_hash='' THEN 'PendingActivation' ELSE 'Active' END "Status",
                    CASE WHEN {local} THEN mailbox END "Mailbox",expires "Expires"
                FROM employees e LEFT JOIN invitations ON e.id=employee_id
                WHERE company_id={Actor(ctx).CompanyId} ORDER BY e.id
                """).ToListAsync());
        admin.MapPost("/staff", (StaffInput data, RoutingDb db, HttpContext ctx) => SaveStaff(0,data,db,ctx));
        admin.MapPut("/staff/{id:long}", SaveStaff);
        admin.MapPost("/staff/{id:long}/resend", (long id,long version,RoutingDb db,HttpContext ctx) =>
            ChangeAccess(id,version,true,db,ctx));
        admin.MapPost("/staff/{id:long}/deactivate", (long id,long version,RoutingDb db,HttpContext ctx) =>
            ChangeAccess(id,version,false,db,ctx));
        if (local) app.MapPost("/mail", async (MailKey data, RoutingDb db) =>
        {
            if (data.Key is not { Length: 64 }) return InvalidInvite();
            var letter = await db.Database.SqlQuery<Letter>($"""
                SELECT e.email "Email",c.name "Company",e.full_name "Name",i.sent "Sent",i.expires "Expires"
                FROM invitations i JOIN employees e ON e.id=i.employee_id JOIN companies c ON c.id=e.company_id
                WHERE i.mailbox={data.Key} AND i.expires>now() AND e.active
                """).SingleOrDefaultAsync();
            return letter == null ? InvalidInvite() : Results.Ok(new { letter, token=Digest("activate:"+data.Key) });
        });
        app.MapPost("/activate", Activate);
    }

    private static async Task<IResult> SaveStaff(long id, StaffInput data, RoutingDb db, HttpContext ctx)
    {
        var email = data.Email?.Trim().ToLowerInvariant();
        if (!ValidName(data.Name) || email is not { Length: <=254 } || !MailAddress.TryCreate(email,out var parsed)
            || parsed.Address!=email || data.Role is not ("Dispatcher" or "Driver") ||
            data.Phone is not { Length: <=32 } || data.Phone.Any(c => !char.IsDigit(c) && !"+- ()".Contains(c))
            || data.License is not { Length: <=40 } || data.Category is not { Length: <=20 })
            return Results.BadRequest("Перевірте контактні дані й роль працівника.");
        var actor = Actor(ctx);
        await using var tx = await db.Database.BeginTransactionAsync();
        var create = id == 0;
        if (create)
        {
            var ids = await db.Database.SqlQuery<long>($"""
                INSERT INTO employees(company_id,email,full_name,role,password_hash,phone,license,category)
                VALUES ({actor.CompanyId},{email},{data.Name.Trim()},{data.Role},'',{data.Phone},{data.License},{data.Category})
                RETURNING id
                """).ToListAsync();
            id = ids.Single();
            if (!await Invite(db,id,ctx)) return Unsent();
        }
        else
        {
            var n = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE employees SET full_name={data.Name.Trim()},phone={data.Phone},license={data.License},
                    category={data.Category},version=version+1
                WHERE id={id} AND company_id={actor.CompanyId} AND version={data.Version} AND active
                  AND email={email} AND role={data.Role}
                """);
            if (n == 0) return Stale();
        }
        await LogChange(db,ctx,actor,create?"invite":"update","employee",id);
        await tx.CommitAsync();
        return Results.Ok(new { id });
    }

    private static async Task<IResult> ChangeAccess(long id,long version,bool resend,RoutingDb db,HttpContext ctx)
    {
        var actor = Actor(ctx);
        await using var tx = await db.Database.BeginTransactionAsync();
        var n = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE employees SET active={resend},version=version+1
            WHERE id={id} AND company_id={actor.CompanyId} AND role<>'Admin' AND version={version}
                AND active AND (NOT {resend} OR password_hash='')
            """);
        if (n == 0) return Stale();
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM invitations WHERE employee_id={id}");
        if (resend && !await Invite(db,id,ctx)) return Unsent();
        if (!resend) await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM sessions WHERE employee_id={id}");
        await LogChange(db,ctx,actor,resend?"resend":"deactivate","employee",id);
        await tx.CommitAsync();
        return Results.Ok();
    }

    private static IResult Unsent() => Results.Json("Не вдалося надіслати лист. Повторіть дію.",statusCode:503);
    private static IResult InvalidInvite() => Results.BadRequest("Запрошення недійсне або його строк минув. Попросіть новий лист.");

    private static async Task<bool> Invite(RoutingDb db,long id,HttpContext ctx)
    {
        var config = ctx.RequestServices.GetRequiredService<IConfiguration>();
        if (!config.GetValue<bool>("DemoMode") || config.GetValue<bool>("RejectInvitations")) return false;
        await QueueInvitation(db,id);
        return true;
    }

    internal static Task QueueInvitation(RoutingDb db,long id)
    {
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO invitations(employee_id,mailbox,token_hash)
            VALUES ({id},{key},{Digest(Digest("activate:"+key))})
            """);
    }

    private static async Task<IResult> Activate(Activation data, RoutingDb db, HttpContext ctx)
    {
        if (!ValidPassword(data.Password)) return Results.BadRequest("Пароль має містити 8–128 символів.");
        if (data.Token is not { Length: 64 }) return InvalidInvite();
        await using var tx = await db.Database.BeginTransactionAsync();
        var emails = await db.Database.SqlQuery<string>($"""
            SELECT e.email FROM employees e JOIN invitations i ON e.id=i.employee_id
            WHERE i.token_hash={Digest(data.Token)} AND i.expires>clock_timestamp() AND e.active
                AND e.password_hash='' FOR UPDATE OF e
            """).ToListAsync();
        if (emails.Count != 1) return InvalidInvite();
        var user = (await FindByEmail(db, emails.Single()))!;
        var hash = Hasher.HashPassword(user.Email,data.Password);
        var removed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM invitations WHERE employee_id={user.Id} AND token_hash={Digest(data.Token)}
                AND expires>clock_timestamp()
            """);
        if (removed != 1) return InvalidInvite();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE employees SET password_hash={hash},version=version+1 WHERE id={user.Id}
            """);
        await Audit(db,ctx,user,"activate");
        await tx.CommitAsync();
        return Results.Ok(new { user.Email });
    }
}
