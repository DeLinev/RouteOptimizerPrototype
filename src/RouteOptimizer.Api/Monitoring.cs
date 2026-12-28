using Microsoft.EntityFrameworkCore;
using RouteOptimizer.Persistence;
using System.Net.WebSockets;
using System.Text;

namespace RouteOptimizer.Api;

public static partial class AccountEndpoints
{
    // Передаємо тільки версію. Повний знімок завжди проходить звичайну перевірку доступу.
    private static async Task<IResult> MonitorPlan(long id,HttpContext ctx,RoutingDb db)
    {
        if(!ctx.WebSockets.IsWebSocketRequest) return Results.BadRequest();
        if(!Uri.TryCreate(ctx.Request.Headers.Origin.ToString(),UriKind.Absolute,out var origin) ||
            !string.Equals(origin.Authority,ctx.Request.Host.Value,StringComparison.OrdinalIgnoreCase))
            return Results.StatusCode(403);
        var actor=Actor(ctx);
        Task<long> Version()=>db.Database.SqlQuery<long>($"""
            SELECT version AS "Value" FROM plans WHERE id={id} AND company_id={actor.CompanyId}
            """).SingleOrDefaultAsync(ctx.RequestAborted);
        long version=await Version();
        if(version==0) return Results.NotFound();
        using var socket=await ctx.WebSockets.AcceptWebSocketAsync();
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        try
        {
            var closed=socket.ReceiveAsync(new ArraySegment<byte>(new byte[32]),cancel.Token);
            long last=0;
            while(!closed.IsCompleted && version>0)
            {
                if(version!=last)
                {
                    await socket.SendAsync(Encoding.UTF8.GetBytes(version.ToString()),WebSocketMessageType.Text,true,cancel.Token);
                    last=version;
                }
                if(await Task.WhenAny(closed,Task.Delay(1000,cancel.Token))==closed) break;
                if(await Current(ctx,db) is not {Role:"Dispatcher"} user || user.Id!=actor.Id) break;
                version=await Version();
            }
            if(socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"",cancel.Token);
        }
        catch(WebSocketException) { }
        catch(OperationCanceledException) { }
        finally {cancel.Cancel();}
        return Results.Empty;
    }
}
