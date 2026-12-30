using System.Text.Json;
using Npgsql;
using QuantDesk.Modules.Academy;
namespace QuantDesk.Api.Academy;
public sealed record MissionStart(string Event,string? Profile=null,int Minutes=15);
public sealed record MissionCommit(int Allocation);
public sealed record MissionHistory(MissionBrief Brief,MissionReport? Report);
public sealed class HistoricalMissionStore(string connection)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static string Encode<T>(T value)=>JsonSerializer.Serialize(value,Json);
    private static T Decode<T>(string value) where T:class=>JsonSerializer.Deserialize<T>(value,Json)??throw new IOException("Missing mission record.");
    private async Task<NpgsqlConnection> Open(CancellationToken ct){var c=new NpgsqlConnection(connection);try{await c.OpenAsync(ct);return c;}catch{await c.DisposeAsync();throw;}}
    private static NpgsqlCommand Sql(NpgsqlConnection c,NpgsqlTransaction? tx,string query,params (string Name,object Value)[] args){var cmd=new NpgsqlCommand(query,c,tx);foreach(var a in args)cmd.Parameters.AddWithValue(a.Name,a.Value);return cmd;}
    private static async Task<DateTimeOffset> DatabaseNow(NpgsqlConnection c,NpgsqlTransaction tx,CancellationToken ct){await using var cmd=Sql(c,tx,"SELECT clock_timestamp()");return new DateTimeOffset((DateTime)(await cmd.ExecuteScalarAsync(ct)??throw new IOException("Database clock unavailable.")),TimeSpan.Zero);}
    public async Task<MissionBrief> Start(Guid owner,MissionStart request,CancellationToken ct){
        await using var c=await Open(ct);await using var tx=await c.BeginTransactionAsync(ct);
        await using(var gate=Sql(c,tx,"SELECT pg_advisory_xact_lock(hashtextextended(CAST(@owner AS text), 820121))",("owner",owner)))await gate.ExecuteNonQueryAsync(ct);
        await using(var count=Sql(c,tx,"SELECT count(*) FROM qd_education.missions WHERE owner_id=@owner AND created_at_utc>=now()-interval '1 day'",("owner",owner)))if(Convert.ToInt64(await count.ExecuteScalarAsync(ct))>=100)throw new InvalidOperationException("Daily mission limit reached. Resume an existing mission.");
        var s=HistoricalMissions.CreateForProfile(request.Event,request.Profile??"liquidity",request.Minutes,await DatabaseNow(c,tx,ct));
        await using(var cmd=Sql(c,tx,"INSERT INTO qd_education.missions(id,owner_id,scenario) VALUES(@id,@owner,CAST(@scenario AS jsonb))",("id",s.Brief.Id),("owner",owner),("scenario",Encode(s))))await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);return s.Brief;
    }
    public async Task<MissionReport> Commit(Guid owner,Guid id,MissionCommit input,CancellationToken ct){
        if(input.Allocation is not (0 or 25 or 50 or 75 or 100))throw new ArgumentException("Invalid allocation.");
        await using var c=await Open(ct);await using var tx=await c.BeginTransactionAsync(ct);MissionScenario s;MissionReport? prior;
        await using(var cmd=Sql(c,tx,"SELECT scenario::text,report::text FROM qd_education.missions WHERE id=@id AND owner_id=@owner FOR UPDATE",("id",id),("owner",owner))){await using var r=await cmd.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))throw new KeyNotFoundException();s=Decode<MissionScenario>(r.GetString(0));prior=r.IsDBNull(1)?null:Decode<MissionReport>(r.GetString(1));}
        if(prior is not null){if(prior.Allocation!=input.Allocation)throw new InvalidOperationException("Decision already committed. Start a new mission for another decision.");await tx.CommitAsync(ct);return prior;}
        if(HistoricalMissions.Expired(s.Brief,await DatabaseNow(c,tx,ct)))throw new InvalidOperationException("Mission time expired. Start a new mission; no decision was submitted.");
        var report=HistoricalMissions.Evaluate(s,input.Allocation);
        await using(var cmd=Sql(c,tx,"UPDATE qd_education.missions SET report=CAST(@report AS jsonb) WHERE id=@id AND owner_id=@owner",("report",Encode(report)),("id",id),("owner",owner)))await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);return report;
    }
    public async Task<MissionHistory[]> History(Guid owner,CancellationToken ct){await using var c=await Open(ct);await using var cmd=Sql(c,null,"SELECT scenario::text,report::text FROM qd_education.missions WHERE owner_id=@owner ORDER BY created_at_utc DESC LIMIT 40",("owner",owner));await using var r=await cmd.ExecuteReaderAsync(ct);var list=new List<MissionHistory>();while(await r.ReadAsync(ct))list.Add(new(Decode<MissionScenario>(r.GetString(0)).Brief,r.IsDBNull(1)?null:Decode<MissionReport>(r.GetString(1))));return list.ToArray();}
}
