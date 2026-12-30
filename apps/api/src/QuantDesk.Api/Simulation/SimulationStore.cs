using System.Text.Json;
using Npgsql;
using QuantDesk.Modules.Simulation;

namespace QuantDesk.Api.Simulation;

public sealed record CreateSimulation(Guid RequestId,string CaseId,string Mode,int Seed,decimal? InitialCash=null,int? TotalSteps=null,int SecondsPerStep=0,string Model="bounded-walk-v1");
public sealed record SimulationListItem(Guid Id,string CaseId,string Mode,string State,long Version,bool IsHost,DateTimeOffset UpdatedAtUtc);
public sealed class SimulationStore(string connection, ISimulationMatcher matcher)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web) { IgnoreReadOnlyProperties=true };
    private static string Encode<T>(T x)=>JsonSerializer.Serialize(x,Json);
    private static SimulationSession Decode(string json) { var s=JsonSerializer.Deserialize<SimulationSession>(json,Json)??throw new IOException("Missing session snapshot."); s.Validate();return s; }
    private async Task<NpgsqlConnection> Open(CancellationToken ct) { var c=new NpgsqlConnection(connection); try { await c.OpenAsync(ct); return c; } catch { await c.DisposeAsync(); throw; } }
    private static NpgsqlCommand Sql(NpgsqlConnection c,NpgsqlTransaction? tx,string sql,params (string Name,object Value)[] args)
    { var cmd=new NpgsqlCommand(sql,c,tx); foreach(var a in args) cmd.Parameters.AddWithValue(a.Name,a.Value); return cmd; }
    private static async Task<SimulationSession> Load(NpgsqlConnection c,NpgsqlTransaction? tx,Guid id,bool locked,CancellationToken ct)
    {
        await using var cmd=Sql(c,tx,"SELECT snapshot::text,version,state,host_id FROM qd_simulation.sessions WHERE id=@id"+(locked?" FOR UPDATE":""),("id",id));
        await using var reader=await cmd.ExecuteReaderAsync(ct);
        if(!await reader.ReadAsync(ct)) throw new KeyNotFoundException();
        var s=Decode(reader.GetString(0));
        if(s.Id!=id||s.Version!=reader.GetInt64(1)||s.State!=reader.GetString(2)||s.Host!=reader.GetGuid(3)) throw new IOException("Session snapshot identity mismatch.");
        return s;
    }
    private static async Task Save(NpgsqlConnection c,NpgsqlTransaction tx,SimulationSession s,CancellationToken ct)
    {
        await using var cmd=Sql(c,tx,"UPDATE qd_simulation.sessions SET snapshot=CAST(@data AS jsonb),state=@state,version=@v,updated_at_utc=now() WHERE id=@id",
            ("data",Encode(s)),("state",s.State),("v",s.Version),("id",s.Id));
        if(await cmd.ExecuteNonQueryAsync(ct)!=1) throw new IOException("Session update failed.");
    }
    private static async Task AddMember(NpgsqlConnection c,NpgsqlTransaction tx,Guid session,Guid user,CancellationToken ct)
    { await using var cmd=Sql(c,tx,"INSERT INTO qd_simulation.members(session_id,user_id) VALUES(@id,@user)",("id",session),("user",user)); await cmd.ExecuteNonQueryAsync(ct); }
    public async Task<SimulationListItem[]> List(Guid actor,CancellationToken ct)
    {
        await using var c=await Open(ct); await using var cmd=Sql(c,null,"""
            SELECT s.id,s.case_id,s.mode,s.state,s.version,s.host_id,s.updated_at_utc
            FROM qd_simulation.members m JOIN qd_simulation.sessions s ON s.id=m.session_id
            WHERE m.user_id=@user ORDER BY (s.state='Completed'),s.updated_at_utc DESC,s.id LIMIT 100
            """,("user",actor));
        await using var r=await cmd.ExecuteReaderAsync(ct); var rows=new List<SimulationListItem>();
        while(await r.ReadAsync(ct)) rows.Add(new(r.GetGuid(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetInt64(4),r.GetGuid(5)==actor,new DateTimeOffset(r.GetDateTime(6))));
        return rows.ToArray();
    }
    public async Task<SimulationView> Create(Guid actor,CreateSimulation request,CancellationToken ct)
    {
        var s=SimulationSession.Create(request.RequestId,actor,request.CaseId,request.Mode,request.Seed,request.InitialCash,request.TotalSteps,request.SecondsPerStep,request.Model); s.Validate();
        await using var c=await Open(ct); await using var tx=await c.BeginTransactionAsync(ct);
        // Serialize the bounded creation quota. No external call occurs under this global lock.
        await using(var gate=Sql(c,tx,"SELECT pg_advisory_xact_lock(6130620)")) await gate.ExecuteNonQueryAsync(ct);
        await using(var existing=Sql(c,tx,"SELECT EXISTS(SELECT 1 FROM qd_simulation.sessions WHERE id=@id)",("id",s.Id)))
        if((bool)(await existing.ExecuteScalarAsync(ct)??false))
        {
            var old=await Load(c,tx,s.Id,true,ct);
            if(old.Host!=actor) throw new KeyNotFoundException();
            if(old.CaseId!=s.CaseId||old.Mode!=s.Mode||old.Seed!=s.Seed||old.InitialCash!=s.InitialCash||old.TotalSteps!=s.TotalSteps||old.SecondsPerStep!=s.SecondsPerStep||old.ModelVersion!=s.ModelVersion) throw new InvalidOperationException("Conflicting creation retry.");
            await tx.CommitAsync(ct); return old.View(actor);
        }
        await using(var count=Sql(c,tx,"SELECT count(*) FROM qd_simulation.sessions WHERE host_id=@user AND state<>'Completed'",("user",actor)))
            if(Convert.ToInt64(await count.ExecuteScalarAsync(ct))>=5) throw new InvalidOperationException("Finish an existing session before creating another (limit 5 active hosted sessions).");
        await using(var cmd=Sql(c,tx,"""
            INSERT INTO qd_simulation.sessions(id,host_id,case_id,mode,state,version,snapshot)
            VALUES(@id,@host,@case,@mode,@state,@v,CAST(@data AS jsonb))
            """,("id",s.Id),("host",actor),("case",s.CaseId),("mode",s.Mode),("state",s.State),("v",s.Version),("data",Encode(s)))) await cmd.ExecuteNonQueryAsync(ct);
        await AddMember(c,tx,s.Id,actor,ct); await tx.CommitAsync(ct); return s.View(actor);
    }
    public async Task<SimulationView> Join(Guid actor,Guid id,CancellationToken ct)
    {
        await using var c=await Open(ct); await using var tx=await c.BeginTransactionAsync(ct);
        var s=await Load(c,tx,id,true,ct);
        if(!s.Members.Contains(actor)) { s.Join(actor); s.Validate(); await AddMember(c,tx,id,actor,ct); await Save(c,tx,s,ct); }
        await tx.CommitAsync(ct); return s.View(actor);
    }
    public async Task<SimulationView> Read(Guid actor,Guid id,CancellationToken ct)
    {
        await using var c=await Open(ct); var s=await Load(c,null,id,false,ct);
        if(!s.Members.Contains(actor)) throw new KeyNotFoundException(); return s.View(actor);
    }
    public async Task<(Guid Id, Guid Host, long Version)[]> Due(CancellationToken ct)
    {
        await using var c=await Open(ct);
        await using var cmd=Sql(c,null,"""
            SELECT id,host_id,version FROM qd_simulation.sessions
            WHERE state='Running' AND snapshot->>'nextStepUtc' IS NOT NULL
              AND (snapshot->>'nextStepUtc')::timestamptz <= now()
            ORDER BY (snapshot->>'nextStepUtc')::timestamptz,id LIMIT 16
            """);
        await using var r=await cmd.ExecuteReaderAsync(ct); var due=new List<(Guid,Guid,long)>();
        while(await r.ReadAsync(ct)) due.Add((r.GetGuid(0),r.GetGuid(1),r.GetInt64(2)));
        return due.ToArray();
    }
    public Task<SimulationView> Apply(Guid actor,Guid id,SimulationCommand command,CancellationToken ct) => ApplyCore(actor,id,command,false,ct);
    public Task<SimulationView> AdvanceDue(Guid id,Guid host,long version,CancellationToken ct) =>
        ApplyCore(host,id,new(Guid.NewGuid(),version,"advance"),true,ct);
    private async Task<SimulationView> ApplyCore(Guid actor,Guid id,SimulationCommand command,bool clockTick,CancellationToken ct)
    {
        if(command.RequestId==Guid.Empty) throw new ArgumentException("Request ID is required.");
        await using var c=await Open(ct); await using var tx=await c.BeginTransactionAsync(ct);
        var s=await Load(c,tx,id,true,ct); if(!s.Members.Contains(actor)) throw new KeyNotFoundException();
        if(clockTick && (s.Version!=command.ExpectedVersion || s.State!="Running" || s.NextStepUtc is not { } due || due>DateTimeOffset.UtcNow))
        { await tx.CommitAsync(ct); return s.View(actor); } // another worker, trader or host won the revision
        var payload=Encode(command);
        await using(var old=Sql(c,tx,"SELECT payload FROM qd_simulation.commands WHERE session_id=@id AND request_id=@request AND user_id=@user",
            ("id",id),("request",command.RequestId),("user",actor)))
        {
            if(await old.ExecuteScalarAsync(ct) is string original)
            { if(original!=payload) throw new InvalidOperationException("Conflicting command retry."); await tx.CommitAsync(ct); return s.View(actor); }
        }
        if(s.Version>=1500 && !clockTick && command.Action is not ("finish" or "advance" or "pause" or "resume" or "cancel" or "cancel-all" or "clock")) throw new InvalidOperationException("Session command capacity reached; finish the session.");
        // Only automatic ticks may be skipped. All interactive mutations fence older requests.
        // The original payload is retained for idempotency; no blind client retry or price adjustment.
        var effective = !clockTick && s.CanUseClockUpdatedVersion(command)
            ? command with { ExpectedVersion = s.Version } : command;
        await s.ApplyAsync(actor,effective,matcher,ct,clockTick:clockTick);
        await using(var receipt=Sql(c,tx,"INSERT INTO qd_simulation.commands(session_id,user_id,request_id,version,payload) VALUES(@id,@user,@request,@v,@data)",
            ("id",id),("user",actor),("request",command.RequestId),("v",s.Version),("data",payload))) await receipt.ExecuteNonQueryAsync(ct);
        await Save(c,tx,s,ct); await tx.CommitAsync(ct); return s.View(actor);
    }
}
