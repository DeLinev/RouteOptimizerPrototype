using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using DeliveryPlanning;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RouteOptimizer.Persistence;

namespace RouteOptimizer.Api;

public record Registration(string Company, string Name, string Email, string Password,
    string Address, double? Latitude, double? Longitude);
public record Credentials(string Email, string Password);
public record ProfileEdit(string Name, string Phone, long Version);
public record PasswordEdit(string Current, string Password);
public record Account(long Id, long CompanyId, string Company, string Role, string Name,
    string Phone, string Email, long Version, string PasswordHash)
{
    public object Profile => new { Id, CompanyId, Company, Role, Name, Phone, Email, Version };
}

public static partial class AccountEndpoints
{
    private const string Cookie = "route_session";
    private static readonly PasswordHasher<string> Hasher = new();
    private const string SelectAccount = """
        SELECT e.id AS "Id", e.company_id AS "CompanyId", c.name AS "Company",
               e.role AS "Role", e.full_name AS "Name", e.phone AS "Phone",
               e.email AS "Email", e.version AS "Version", e.password_hash AS "PasswordHash"
        FROM employees e JOIN companies c ON c.id=e.company_id
        """;

    public static void MapAccounts(this WebApplication app)
    {
        var admin = ForRole(app, "Admin");
        MapFleet(admin);
        admin.MapGet("/history",BrowseHistory);
        var dispatcher = ForRole(app, "Dispatcher");
        MapCalendar(dispatcher);
        MapOrders(dispatcher);
        MapPlans(dispatcher);
        dispatcher.MapGet("/reports",Reports);
        admin.MapGet("/reports",Reports);
        dispatcher.MapGet("/plans/{id:long}/live",MonitorPlan);
        dispatcher.MapPost("/plans/{id:long}/assign",AssignTrips);
        MapDriver(ForRole(app,"Driver"));
        app.MapStaff(admin, app.Configuration.GetValue<bool>("DemoMode"));
        app.MapPost("/register", Register);
        app.MapPost("/login", Login);
        app.MapPost("/logout", Logout);
        app.MapGet("/me", async (HttpContext ctx, RoutingDb db) =>
            await Current(ctx, db) is { } user ? Results.Ok(user.Profile) : Results.Unauthorized());
        app.MapGet("/companies/{id:long}", async (long id, HttpContext ctx, RoutingDb db) =>
        {
            var user = await Current(ctx, db);
            if (user == null) return Results.Unauthorized();
            if (user.CompanyId != id || user.Role != "Admin") return Results.NotFound();
            var depots = await db.Database.SqlQuery<string>($"""
                SELECT name || ' · ' || address AS "Value"
                FROM depots WHERE company_id={id} ORDER BY id
                """).ToListAsync();
            return Results.Ok(new { id, user.Company, depots });
        });
        app.MapPut("/me", UpdateProfile);
        app.MapPost("/me/password", ChangePassword);
    }

    private static string Digest(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static Task<Account?> FindByEmail(RoutingDb db, string email) =>
        db.Database.SqlQueryRaw<Account>(SelectAccount + " WHERE e.active AND e.email={0}", email)
            .SingleOrDefaultAsync();

    private static Task<Account?> Current(HttpContext ctx, RoutingDb db)
    {
        if (!ctx.Request.Cookies.TryGetValue(Cookie, out var token))
            return Task.FromResult<Account?>(null);
        return db.Database.SqlQueryRaw<Account>(SelectAccount + """
             JOIN sessions s ON e.id=s.employee_id
             WHERE e.active AND s.token_hash={0} AND s.expires_at > now()
            """, Digest(token)).SingleOrDefaultAsync();
    }

    private static Task Audit(RoutingDb db, HttpContext ctx, Account user, string action, string outcome = "success") =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audit_events(company_id,actor_id,action,entity,entity_id,outcome,request_id)
            VALUES ({user.CompanyId},{user.Id},{action},'employee',{user.Id},{outcome},{ctx.TraceIdentifier})
            """);

    private static bool ValidPassword(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length is >= 8 and <= 128;

    private static bool ValidName(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= 120;

    private static async Task<IResult> Register(Registration input, HttpContext ctx, RoutingDb db)
    {
        var email = input.Email?.Trim().ToLowerInvariant();
        if (email is not { Length: <= 254 } || !MailAddress.TryCreate(email, out var parsed) ||
            parsed.Address != email || !ValidName(input.Company) || !ValidName(input.Name) ||
            !ValidPassword(input.Password) || string.IsNullOrWhiteSpace(input.Address) ||
            input.Address.Length > 250 || input.Latitude is not double lat || input.Longitude is not double lon)
            return Results.BadRequest("Перевірте реквізити компанії, адміністратора й депо.");
        var point = new Coordinate(lat, lon, input.Address.Trim());
        if (!point.IsValid()) return Results.BadRequest("Перевірте координати депо.");
        var company = Company.Register(input.Company.Trim(), email, input.Name.Trim(), email,
            point.NormalizedAddress, point);
        var admin = company.GetEmployees().Single();
        var depot = company.GetDepots().Single();
        var passwordHash = Hasher.HashPassword(email, input.Password);
        await using var transaction = await db.Database.BeginTransactionAsync();
        try
        {
            var ids = await db.Database.SqlQuery<long>($"""
                INSERT INTO companies(name,contact) VALUES ({company.Name},{company.ContactInfo}) RETURNING id
                """).ToListAsync();
            var companyId = ids.Single();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO depots(company_id,name,address,latitude,longitude)
                VALUES ({companyId},{depot.Name},{depot.Address},{lat},{lon})
                """);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO employees(company_id,email,full_name,role,password_hash)
                VALUES ({companyId},{email},{admin.FullName},{admin.Role.ToString()},{passwordHash})
                """);
            var created = await FindByEmail(db, email);
            await Audit(db, ctx, created!, "register");
            await transaction.CommitAsync();
            return Results.Ok();
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Results.Conflict("Ця електронна адреса вже зареєстрована.");
        }
    }

    private static bool Matches(Account user, string? password) =>
        ValidPassword(password) && user.PasswordHash.Length > 0 &&
        Hasher.VerifyHashedPassword(user.Email, user.PasswordHash, password!) != PasswordVerificationResult.Failed;

    private static async Task<IResult> Login(Credentials input, HttpContext ctx, RoutingDb db)
    {
        var user = await FindByEmail(db, input.Email?.Trim().ToLowerInvariant() ?? "");
        if (user != null && Matches(user, input.Password)) return await SignIn(ctx, db, user);
        if (user != null) await Audit(db, ctx, user, "login", "rejected");
        return Results.Json("Перевірте електронну адресу й пароль.", statusCode: 401);
    }

    private static async Task<IResult> SignIn(HttpContext ctx, RoutingDb db, Account user)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM sessions WHERE expires_at <= now() OR token_hash={Digest(ctx.Request.Cookies[Cookie] ?? "")}
            """);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sessions(token_hash,employee_id)
            SELECT {Digest(token)},id FROM employees WHERE id={user.Id} AND active AND version={user.Version} FOR UPDATE
            """);
        if (inserted != 1) return Results.Unauthorized();
        await Audit(db, ctx, user, "login");
        await transaction.CommitAsync();
        ctx.Response.Cookies.Append(Cookie, token, new CookieOptions {
            HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = ctx.Request.IsHttps, Path = "/"
        });
        return Results.Ok(user.Profile);
    }

    private static async Task<IResult> Logout(HttpContext ctx, RoutingDb db)
    {
        var user = await Current(ctx, db);
        if (user != null)
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM sessions WHERE token_hash={Digest(ctx.Request.Cookies[Cookie]!)}");
            await Audit(db, ctx, user, "logout");
            await transaction.CommitAsync();
        }
        ctx.Response.Cookies.Delete(Cookie);
        return Results.Ok();
    }

    private static async Task<IResult> UpdateProfile(ProfileEdit input, HttpContext ctx, RoutingDb db)
    {
        var user = await Current(ctx, db);
        if (user == null) return Results.Unauthorized();
        if (!ValidName(input.Name) || input.Phone == null || input.Phone.Length > 32 ||
            input.Phone.Any(c => !char.IsDigit(c) && !"+- ()".Contains(c)))
            return Results.BadRequest("Перевірте ім’я й номер телефону.");
        await using var transaction = await db.Database.BeginTransactionAsync();
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE employees SET full_name={input.Name.Trim()},phone={input.Phone.Trim()},version=version+1
            WHERE id={user.Id} AND company_id={user.CompanyId} AND version={input.Version} AND active
            """);
        if (changed == 0) return Results.Conflict("Профіль змінився. Оновіть сторінку й повторіть дію.");
        await Audit(db, ctx, user, "profile");
        var updated = await Current(ctx, db);
        await transaction.CommitAsync();
        return Results.Ok(updated!.Profile);
    }

    private static async Task<IResult> ChangePassword(PasswordEdit input, HttpContext ctx, RoutingDb db)
    {
        var user = await Current(ctx, db);
        if (user == null) return Results.Unauthorized();
        if (!Matches(user, input.Current) || !ValidPassword(input.Password))
            return Results.BadRequest("Перевірте поточний пароль. Новий має містити 8–128 символів.");
        var hash = Hasher.HashPassword(user.Email, input.Password);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE employees SET password_hash={hash},version=version+1
            WHERE id={user.Id} AND version={user.Version} AND active
            """);
        if (changed == 0) return Results.Conflict("Профіль змінився. Повторіть вхід.");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM sessions WHERE employee_id={user.Id}");
        await Audit(db, ctx, user, "password");
        await transaction.CommitAsync();
        ctx.Response.Cookies.Delete(Cookie);
        return Results.Ok();
    }
}
