using System.Text.Json;
using Npgsql;
using QuantDesk.Modules.Academy;
namespace QuantDesk.Api.Academy;
public sealed record AssessmentStart(string Event,int Minutes=15);
public sealed record AssessmentAnswer(int Ordinal,int Choice);
public sealed record AssessmentSummary(MissionBrief Brief,int Answered,int Total,int? Score,bool Submitted);
public sealed class ProfessionalAssessmentStore(string connection)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static string Encode<T>(T value)=>JsonSerializer.Serialize(value,Json);
    private static T Decode<T>(string value) where T:class=>JsonSerializer.Deserialize<T>(value,Json)??throw new IOException("Invalid assessment record.");
    private async Task<NpgsqlConnection> Open(CancellationToken ct){var c=new NpgsqlConnection(connection);try{await c.OpenAsync(ct);return c;}catch{await c.DisposeAsync();throw;}}
    private static NpgsqlCommand Sql(NpgsqlConnection c,NpgsqlTransaction? tx,string query,params (string Name,object Value)[] args){var cmd=new NpgsqlCommand(query,c,tx);foreach(var a in args)cmd.Parameters.AddWithValue(a.Name,a.Value);return cmd;}
    private static async Task<DateTimeOffset> Now(NpgsqlConnection c,NpgsqlTransaction? tx,CancellationToken ct){await using var cmd=Sql(c,tx,"SELECT clock_timestamp()");return new DateTimeOffset((DateTime)(await cmd.ExecuteScalarAsync(ct)??throw new IOException("Database clock unavailable.")),TimeSpan.Zero);}
    public async Task<AssessmentView> Start(Guid owner,AssessmentStart request,CancellationToken ct){
        if(!HistoricalMissions.Events.Contains(request.Event)||request.Minutes is not (10 or 15))throw new ArgumentException("Select a supported event and 10 or 15 minutes.");
        await using var c=await Open(ct);await using var tx=await c.BeginTransactionAsync(ct);
        await using(var gate=Sql(c,tx,"SELECT pg_advisory_xact_lock(hashtextextended(CAST(@owner AS text), 820122))",("owner",owner)))await gate.ExecuteNonQueryAsync(ct);
        // Resume an active attempt for this event instead of accidentally starting a duplicate timer.
        var now=await Now(c,tx,ct);AssessmentCase? previous=null;int?[]? priorAnswers=null;bool submitted=false;
        await using(var last=Sql(c,tx,"SELECT scenario::text,answers::text,report IS NOT NULL FROM qd_education.assessments WHERE owner_id=@owner AND event_id=@event ORDER BY created_at_utc DESC,id DESC LIMIT 1 FOR UPDATE",("owner",owner),("event",request.Event))){await using var r=await last.ExecuteReaderAsync(ct);if(await r.ReadAsync(ct)){previous=Decode<AssessmentCase>(r.GetString(0));priorAnswers=Decode<int?[]>(r.GetString(1));submitted=r.GetBoolean(2);}}
        if(previous is not null&&!submitted&&!HistoricalMissions.Expired(previous.Scenario.Brief,now)){await tx.CommitAsync(ct);return ProfessionalAssessment.View(previous,priorAnswers!,null,now);}
        await using(var count=Sql(c,tx,"SELECT count(*) FROM qd_education.assessments WHERE owner_id=@owner AND created_at_utc>=now()-interval '1 day'",("owner",owner)))if(Convert.ToInt64(await count.ExecuteScalarAsync(ct))>=100)throw new InvalidOperationException("Daily assessment limit reached.");
        var scenario=ProfessionalAssessment.Create(request.Event,request.Minutes,now,previousProfile:previous?.Scenario.Brief.Profile);var answers=new int?[scenario.Questions.Length];
        await using(var cmd=Sql(c,tx,"INSERT INTO qd_education.assessments(id,owner_id,event_id,scenario,answers) VALUES(@id,@owner,@event,CAST(@scenario AS jsonb),CAST(@answers AS jsonb))",("id",scenario.Scenario.Brief.Id),("owner",owner),("event",request.Event),("scenario",Encode(scenario)),("answers",Encode(answers))))await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);return ProfessionalAssessment.View(scenario,answers,null,now);
    }
    public async Task<AssessmentSummary[]> History(Guid owner,CancellationToken ct){await using var c=await Open(ct);await using var cmd=Sql(c,null,"SELECT scenario::text,answers::text,report::text FROM qd_education.assessments WHERE owner_id=@owner ORDER BY created_at_utc DESC,id DESC LIMIT 50",("owner",owner));await using var r=await cmd.ExecuteReaderAsync(ct);var list=new List<AssessmentSummary>();while(await r.ReadAsync(ct)){var s=Decode<AssessmentCase>(r.GetString(0));var a=Decode<int?[]>(r.GetString(1));var result=r.IsDBNull(2)?null:Decode<AssessmentResult>(r.GetString(2));list.Add(new(s.Scenario.Brief,a.Count(x=>x.HasValue),a.Length,result?.Score,result is not null));}return list.ToArray();}
    public Task<AssessmentView> Read(Guid owner,Guid id,CancellationToken ct)=>Access(owner,id,null,false,ct);
    public Task<AssessmentView> Answer(Guid owner,Guid id,AssessmentAnswer answer,CancellationToken ct)=>Access(owner,id,answer,false,ct);
    public Task<AssessmentView> Submit(Guid owner,Guid id,CancellationToken ct)=>Access(owner,id,null,true,ct);
    private async Task<AssessmentView> Access(Guid owner,Guid id,AssessmentAnswer? input,bool submit,CancellationToken ct){
        await using var c=await Open(ct);await using var tx=await c.BeginTransactionAsync(ct);AssessmentCase scenario;int?[] answers;AssessmentResult? report;
        await using(var cmd=Sql(c,tx,"SELECT scenario::text,answers::text,report::text FROM qd_education.assessments WHERE id=@id AND owner_id=@owner FOR UPDATE",("id",id),("owner",owner))){await using var r=await cmd.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))throw new KeyNotFoundException();scenario=Decode<AssessmentCase>(r.GetString(0));answers=Decode<int?[]>(r.GetString(1));report=r.IsDBNull(2)?null:Decode<AssessmentResult>(r.GetString(2));}
        var now=await Now(c,tx,ct);var expired=HistoricalMissions.Expired(scenario.Scenario.Brief,now);
        if(input is not null){if(report is not null||expired)throw new InvalidOperationException("Answers are locked. Submit or reopen your result.");if(input.Ordinal<0||input.Ordinal>=answers.Length||input.Choice<0||input.Choice>=scenario.Questions[input.Ordinal].Options.Length)throw new ArgumentException("Invalid question or answer.");answers[input.Ordinal]=input.Choice;
            await using var update=Sql(c,tx,"UPDATE qd_education.assessments SET answers=CAST(@answers AS jsonb) WHERE id=@id AND owner_id=@owner",("answers",Encode(answers)),("id",id),("owner",owner));await update.ExecuteNonQueryAsync(ct);}
        if(submit&&report is null){if(!expired&&answers.Any(a=>a is null))throw new InvalidOperationException("Answer every question before submitting, or submit saved answers after the deadline.");report=ProfessionalAssessment.Grade(scenario,answers,expired);await using var update=Sql(c,tx,"UPDATE qd_education.assessments SET report=CAST(@report AS jsonb) WHERE id=@id AND owner_id=@owner",("report",Encode(report)),("id",id),("owner",owner));await update.ExecuteNonQueryAsync(ct);}
        await tx.CommitAsync(ct);return ProfessionalAssessment.View(scenario,answers,report,now);
    }
}
