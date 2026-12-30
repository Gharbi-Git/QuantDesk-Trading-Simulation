using Microsoft.AspNetCore.Antiforgery;
using Npgsql;
using QuantDesk.Modules.Academy;
namespace QuantDesk.Api.Academy;
public static class AcademyApi
{
    public static void Map(WebApplication app,string connection)
    {
        var store=new AcademyStore(connection);
        var missions=new HistoricalMissionStore(connection);
        var assessments=new ProfessionalAssessmentStore(connection);
        var group=app.MapGroup("/api/academy").RequireAuthorization("PlayerOnly");
        group.AddEndpointFilter(async (context,next)=>{
            var h=context.HttpContext;h.Response.Headers.CacheControl="no-store";
            if(!Guid.TryParse(h.User.FindFirst("quantdesk_user_id")?.Value,out var owner)||owner==Guid.Empty)return Results.Unauthorized();
            h.Items["AcademyOwner"]=owner;
            if(HttpMethods.IsPost(h.Request.Method)&&!await h.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(h))return Results.BadRequest(new{error="Invalid CSRF token."});
            try{return await next(context);}
            catch(KeyNotFoundException){return Results.NotFound(new{error="Learning record not found."});}
            catch(ArgumentException ex){return Results.BadRequest(new{error=ex.Message});}
            catch(InvalidOperationException ex){return Results.Conflict(new{error=ex.Message});}
            catch(NpgsqlException ex){app.Logger.LogWarning("Academy database error ({Type})",ex.GetType().Name);return Results.Json(new{error="Academy storage unavailable. Check database migration."},statusCode:503);}
            catch(IOException){return Results.Json(new{error="Learning record unavailable."},statusCode:503);}
        });
        static Guid Owner(HttpContext h)=>(Guid)h.Items["AcademyOwner"]!;
        group.MapGet("/assessments",async(HttpContext h,CancellationToken ct)=>Results.Ok(await assessments.History(Owner(h),ct)));
        group.MapPost("/assessments",async(AssessmentStart input,HttpContext h,CancellationToken ct)=>Results.Ok(await assessments.Start(Owner(h),input,ct)));
        group.MapGet("/assessments/{id:guid}",async(Guid id,HttpContext h,CancellationToken ct)=>Results.Ok(await assessments.Read(Owner(h),id,ct)));
        group.MapPost("/assessments/{id:guid}/answer",async(Guid id,AssessmentAnswer input,HttpContext h,CancellationToken ct)=>Results.Ok(await assessments.Answer(Owner(h),id,input,ct)));
        group.MapPost("/assessments/{id:guid}/submit",async(Guid id,HttpContext h,CancellationToken ct)=>Results.Ok(await assessments.Submit(Owner(h),id,ct)));
        group.MapGet("/missions",async(HttpContext h,CancellationToken ct)=>Results.Ok(await missions.History(Owner(h),ct)));
        group.MapPost("/missions",async(MissionStart input,HttpContext h,CancellationToken ct)=>Results.Ok(await missions.Start(Owner(h),input,ct)));
        group.MapPost("/missions/{id:guid}/commit",async(Guid id,MissionCommit input,HttpContext h,CancellationToken ct)=>Results.Ok(await missions.Commit(Owner(h),id,input,ct)));
        group.MapGet("/progress",async(HttpContext h,CancellationToken ct)=>Results.Ok(await store.Progress(Owner(h),ct)));
        group.MapPost("/runs",async(AcademyStart input,HttpContext h,CancellationToken ct)=>Results.Ok(await store.Start(Owner(h),input,ct)));
        group.MapGet("/runs/{id:guid}",async(Guid id,HttpContext h,CancellationToken ct)=>Results.Ok(await store.Read(Owner(h),id,ct)));
        group.MapPost("/runs/{id:guid}/answers",async(Guid id,AcademyAnswer input,HttpContext h,CancellationToken ct)=>Results.Ok(await store.Answer(Owner(h),id,input,ct)));
        group.MapPost("/activity",async(AcademyActivity input,HttpContext h,CancellationToken ct)=>{await store.Mark(Owner(h),input,ct);return Results.Ok(new{saved=true});});
        group.MapGet("/time-machine",()=>Results.Ok(new{id=HistoricalEpisode.Id,initial=HistoricalEpisode.Initial,capital=HistoricalEpisode.Capital}));
        group.MapGet("/episodes",async(HttpContext h,CancellationToken ct)=>Results.Ok(await store.Episodes(Owner(h),ct)));
        group.MapPost("/episodes",async(EpisodeDecision input,HttpContext h,CancellationToken ct)=>Results.Ok(await store.Decide(Owner(h),input,ct)));
    }
}
