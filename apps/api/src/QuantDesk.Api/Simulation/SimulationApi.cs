using Microsoft.AspNetCore.Antiforgery;
using Npgsql;
using QuantDesk.Modules.Simulation;

namespace QuantDesk.Api.Simulation;

public static class SimulationApi
{
    public static void Map(WebApplication app)
    {
        // Initial academic release: local development only. Operator opts in after building the bridge.
        if(!app.Environment.IsDevelopment()||!app.Configuration.GetValue<bool>("Simulation:Enabled")) return;
        var connection=app.Configuration.GetConnectionString("QuantDesk");
        if(string.IsNullOrWhiteSpace(connection)) return;
        var cs=new NpgsqlConnectionStringBuilder(connection);
        if(cs.Host is not ("127.0.0.1" or "localhost" or "::1") || cs.Database is not ("quantdesk" or "quantdesk_test")) return;
        var matcher=new NativeSimulationMatcher(app.Configuration["Simulation:NativeExecutable"]??"");
        var store=new SimulationStore(connection,matcher);
        var group=app.MapGroup("/api/simulation").RequireAuthorization("PlayerOnly");
        group.AddEndpointFilter(async (context,next)=>
        {
            var http=context.HttpContext; http.Response.Headers.CacheControl="no-store";
            if(!Guid.TryParse(http.User.FindFirst("quantdesk_user_id")?.Value,out var owner)||owner==Guid.Empty||owner==SimulationSession.Maker) return Results.Unauthorized();
            http.Items["SimulationOwner"]=owner;
            if(HttpMethods.IsPost(http.Request.Method)&&!await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http)) return Results.BadRequest(new {error="Invalid CSRF token."});
            try { return await next(context); }
            catch(KeyNotFoundException) { return Results.NotFound(new {error="Session not found."}); }
            catch(ArgumentException ex) { return Results.BadRequest(new {error=ex.Message}); }
            catch(InvalidOperationException ex) { return Results.Conflict(new {error=ex.Message}); }
            catch(IOException ex) { app.Logger.LogWarning("Simulation native/persistence operation failed ({Type}).",ex.GetType().Name); return Results.Json(new {error="Simulation computation unavailable. No uncommitted change was saved; refresh before retrying."},statusCode:503); }
            catch(NpgsqlException ex) { app.Logger.LogWarning("Simulation database operation failed ({Type}).",ex.GetType().Name); return Results.Json(new {error="Simulation database unavailable. Check migration and refresh before retrying."},statusCode:503); }
        });
        static Guid Owner(HttpContext http)=>(Guid)http.Items["SimulationOwner"]!;
        group.MapGet("/cases",()=>Results.Ok(new {cases=SimulationSession.Cases,nativeReady=matcher.Available}));
        group.MapGet("/sessions",async (HttpContext h,CancellationToken ct)=>Results.Ok(await store.List(Owner(h),ct)));
        group.MapPost("/sessions",async (CreateSimulation r,HttpContext h,CancellationToken ct)=>Results.Ok(await store.Create(Owner(h),r,ct)));
        group.MapPost("/sessions/{id:guid}/join",async (Guid id,HttpContext h,CancellationToken ct)=>Results.Ok(await store.Join(Owner(h),id,ct)));
        group.MapGet("/sessions/{id:guid}",async (Guid id,HttpContext h,CancellationToken ct)=>Results.Ok(await store.Read(Owner(h),id,ct)));
        group.MapPost("/sessions/{id:guid}/commands",async (Guid id,SimulationCommand r,HttpContext h,CancellationToken ct)=>Results.Ok(await store.Apply(Owner(h),id,r,ct)));
    }
}
