using System.Text.Json;
using System.Security.Cryptography;
using Npgsql;
using QuantDesk.Modules.Academy;
namespace QuantDesk.Api.Academy;
public sealed record AcademyStart(string Mode,string Topic="All",int Count=5,Guid? SourceRun=null,string? Video=null,string[]? LessonIds=null);
public sealed record AcademyAnswer(int Ordinal,string Response);
public sealed record AcademyActivity(string Kind,string Item,bool Rating);
public sealed record EpisodeDecision(Guid RequestId,int Exposure);
public sealed record PublicQuestion(string Topic,string Lesson,string Kind,string Prompt,string[] Options);
public sealed record AnswerView(int Ordinal,string Response,bool Correct,string Expected,string Explanation,string Prompt,string Topic,string Lesson);
public sealed record RunView(Guid Id,string Mode,string Topic,int Total,int Score,PublicQuestion? Current,AnswerView[] Answers);
public sealed record RunSummary(Guid Id,string Mode,string Topic,int Total,int Answered,int Score,DateTime CreatedAtUtc);
public sealed record ActivityView(string Kind,string Item,bool Rating,DateTime UpdatedAtUtc);
public sealed record AcademyProgress(long Answered,long Correct,int Streak,ActivityView[] Activity,RunSummary[] Runs,long Episodes,long Assessments);
public sealed record EpisodeResult(Guid Id,int Exposure,EpisodeComparison[] Comparisons);
public sealed class AcademyStore(string connection)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static string Encode<T>(T value)=>JsonSerializer.Serialize(value,Json);
    private static T Decode<T>(string value) where T:class =>JsonSerializer.Deserialize<T>(value,Json)??throw new IOException("Missing learning record.");
    private async Task<NpgsqlConnection> Open(CancellationToken ct){var c=new NpgsqlConnection(connection);try{await c.OpenAsync(ct);return c;}catch{await c.DisposeAsync();throw;}}
    private static NpgsqlCommand Sql(NpgsqlConnection c,NpgsqlTransaction? tx,string sql,params (string Name,object Value)[] args){var cmd=new NpgsqlCommand(sql,c,tx);foreach(var a in args)cmd.Parameters.AddWithValue(a.Name,a.Value);return cmd;}
    private sealed record Run(Guid Id,string Mode,string Topic,AcademyQuestion[] Questions);
    private static async Task<Run> Load(NpgsqlConnection c,NpgsqlTransaction? tx,Guid owner,Guid id,bool locked,CancellationToken ct){
        await using var cmd=Sql(c,tx,"SELECT mode,topic,questions::text FROM qd_education.runs WHERE id=@id AND owner_id=@owner"+(locked?" FOR UPDATE":""),("id",id),("owner",owner));
        await using var r=await cmd.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))throw new KeyNotFoundException();
        return new(id,r.GetString(0),r.GetString(1),Decode<AcademyQuestion[]>(r.GetString(2)));
    }
    private static async Task<RunView> View(NpgsqlConnection c,NpgsqlTransaction? tx,Run run,CancellationToken ct){
        await using var cmd=Sql(c,tx,"SELECT ordinal,response,correct FROM qd_education.answers WHERE run_id=@id ORDER BY ordinal",("id",run.Id));
        await using var r=await cmd.ExecuteReaderAsync(ct);var answers=new List<AnswerView>();
        while(await r.ReadAsync(ct)){var n=r.GetInt32(0);if(n!=answers.Count||n>=run.Questions.Length)throw new IOException("Invalid answer sequence.");var q=run.Questions[n];answers.Add(new(n,r.GetString(1),r.GetBoolean(2),q.Answer,q.Explanation,q.Prompt,q.Topic,q.Lesson));}
        var current=answers.Count<run.Questions.Length?run.Questions[answers.Count]:null;
        return new(run.Id,run.Mode,run.Topic,run.Questions.Length,answers.Count(x=>x.Correct),current is null?null:new(current.Topic,current.Lesson,current.Kind,current.Prompt,current.Options),answers.ToArray());
    }
    public async Task<RunView> Read(Guid owner,Guid id,CancellationToken ct){await using var c=await Open(ct);return await View(c,null,await Load(c,null,owner,id,false,ct),ct);}
    public async Task<RunView> Start(Guid owner,AcademyStart request,CancellationToken ct){
        await using var c=await Open(ct);await using var tx=await c.BeginTransactionAsync(ct);
        // Serialize starts per owner, including daily retries and the bounded creation quota.
        await using(var gate=Sql(c,tx,"SELECT pg_advisory_xact_lock(hashtextextended(CAST(@owner AS text), 820120))",("owner",owner)))await gate.ExecuteNonQueryAsync(ct);
        var today=DateOnly.FromDateTime(DateTime.UtcNow);
        if(request.Mode=="daily"){
            await using var find=Sql(c,tx,"SELECT id FROM qd_education.runs WHERE owner_id=@owner AND mode='daily' AND day_utc=@day",("owner",owner),("day",today));
            if(await find.ExecuteScalarAsync(ct) is Guid existing){var result=await View(c,tx,await Load(c,tx,owner,existing,false,ct),ct);await tx.CommitAsync(ct);return result;}
        }
        await using(var count=Sql(c,tx,"SELECT count(*) FROM qd_education.runs WHERE owner_id=@owner AND created_at_utc>=now()-interval '1 day'",("owner",owner)))if(Convert.ToInt64(await count.ExecuteScalarAsync(ct))>=100)throw new InvalidOperationException("Daily practice creation limit reached. Resume a saved attempt.");
        AcademyQuestion[] questions;string topic=request.Topic;
        switch(request.Mode){
            case "daily":topic="All";questions=AcademyContent.Generate(today.DayNumber,topic,5);break;
            case "practice":
                if(request.LessonIds is not null){topic="Course review";questions=AcademyContent.CourseQuestions(RandomNumberGenerator.GetInt32(int.MaxValue),request.LessonIds);}
                else questions=AcademyContent.Generate(RandomNumberGenerator.GetInt32(int.MaxValue),topic,request.Count);
                break;
            case "video":topic="Fixed income";questions=[AcademyContent.Video(request.Video??"")];break;
            case "review":
                if(request.SourceRun is not Guid source)throw new ArgumentException("Select an attempt to review.");
                var old=await Load(c,tx,owner,source,false,ct);var view=await View(c,tx,old,ct);
                if(view.Current is not null)throw new InvalidOperationException("Finish the attempt before reviewing it.");
                questions=view.Answers.Where(a=>!a.Correct).Select(a=>old.Questions[a.Ordinal]).ToArray();topic=old.Topic;break;
            default:throw new ArgumentException("Unknown practice mode.");
        }
        if(questions.Length==0)throw new ArgumentException("No questions to review.");
        var run=new Run(Guid.NewGuid(),request.Mode,topic,questions);
        await using(var cmd=Sql(c,tx,"INSERT INTO qd_education.runs(id,owner_id,mode,day_utc,topic,questions) VALUES(@id,@owner,@mode,CASE WHEN @mode='daily' THEN @day ELSE NULL END,@topic,CAST(@questions AS jsonb))",("id",run.Id),("owner",owner),("mode",run.Mode),("day",today),("topic",topic),("questions",Encode(questions))))await cmd.ExecuteNonQueryAsync(ct);
        var v=await View(c,tx,run,ct);await tx.CommitAsync(ct);return v;
    }
    public async Task<RunView> Answer(Guid owner,Guid id,AcademyAnswer input,CancellationToken ct){
        if(string.IsNullOrWhiteSpace(input.Response)||input.Response.Length>80)throw new ArgumentException("Enter an answer (maximum 80 characters).");
        await using var c=await Open(ct);await using var tx=await c.BeginTransactionAsync(ct);
        var run=await Load(c,tx,owner,id,true,ct);var before=await View(c,tx,run,ct);
        if(input.Ordinal<0||input.Ordinal>=run.Questions.Length)throw new ArgumentException("Invalid question number.");
        if(input.Ordinal<before.Answers.Length){if(before.Answers[input.Ordinal].Response!=input.Response)throw new InvalidOperationException("This answer is already recorded.");await tx.CommitAsync(ct);return before;}
        if(input.Ordinal!=before.Answers.Length)throw new InvalidOperationException("Answer the current question first.");
        var q=run.Questions[input.Ordinal];if(q.Kind!="number"&&!q.Options.Contains(input.Response))throw new ArgumentException("Select an available answer.");
        await using(var cmd=Sql(c,tx,"INSERT INTO qd_education.answers(run_id,ordinal,response,correct) VALUES(@id,@n,@response,@correct)",("id",id),("n",input.Ordinal),("response",input.Response),("correct",AcademyContent.Correct(q,input.Response))))await cmd.ExecuteNonQueryAsync(ct);
        var after=await View(c,tx,run,ct);await tx.CommitAsync(ct);return after;
    }
    public async Task Mark(Guid owner,AcademyActivity activity,CancellationToken ct){
        if(!AcademyContent.LessonIds.Contains(activity.Item)||activity.Kind is not ("lesson" or "card")||(activity.Kind=="lesson"&&!activity.Rating))throw new ArgumentException("Unknown learning activity.");
        await using var c=await Open(ct);await using var cmd=Sql(c,null,"INSERT INTO qd_education.activity(owner_id,kind,item,rating) VALUES(@owner,@kind,@item,@rating) ON CONFLICT(owner_id,kind,item) DO UPDATE SET rating=EXCLUDED.rating,updated_at_utc=now()",("owner",owner),("kind",activity.Kind),("item",activity.Item),("rating",activity.Rating));await cmd.ExecuteNonQueryAsync(ct);
    }
    public async Task<AcademyProgress> Progress(Guid owner,CancellationToken ct){
        await using var c=await Open(ct);await using var tx=await c.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        long answered=0,correct=0,episodes=0,assessments=0;var dates=new HashSet<DateOnly>();var activity=new List<ActivityView>();var runs=new List<RunSummary>();
        await using(var cmd=Sql(c,tx,"SELECT (a.answered_at_utc AT TIME ZONE 'UTC')::date,count(*),count(*) FILTER(WHERE a.correct) FROM qd_education.answers a JOIN qd_education.runs r ON r.id=a.run_id WHERE r.owner_id=@owner GROUP BY 1",("owner",owner)))
        await using(var r=await cmd.ExecuteReaderAsync(ct)){while(await r.ReadAsync(ct)){dates.Add(r.GetFieldValue<DateOnly>(0));answered+=r.GetInt64(1);correct+=r.GetInt64(2);}}
        await using(var cmd=Sql(c,tx,"SELECT kind,item,rating,updated_at_utc FROM qd_education.activity WHERE owner_id=@owner ORDER BY kind,item",("owner",owner)))
        await using(var r=await cmd.ExecuteReaderAsync(ct)){while(await r.ReadAsync(ct))activity.Add(new(r.GetString(0),r.GetString(1),r.GetBoolean(2),r.GetDateTime(3)));}
        await using(var cmd=Sql(c,tx,"SELECT r.id,r.mode,r.topic,jsonb_array_length(r.questions),count(a.ordinal)::int,count(*) FILTER(WHERE a.correct)::int,r.created_at_utc FROM qd_education.runs r LEFT JOIN qd_education.answers a ON a.run_id=r.id WHERE r.owner_id=@owner GROUP BY r.id ORDER BY r.created_at_utc DESC LIMIT 30",("owner",owner)))
        await using(var r=await cmd.ExecuteReaderAsync(ct)){while(await r.ReadAsync(ct))runs.Add(new(r.GetGuid(0),r.GetString(1),r.GetString(2),r.GetInt32(3),r.GetInt32(4),r.GetInt32(5),r.GetDateTime(6)));}
        await using(var cmd=Sql(c,tx,"SELECT (SELECT count(*) FROM qd_education.episodes WHERE owner_id=@owner)+(SELECT count(*) FROM qd_education.missions WHERE owner_id=@owner AND report IS NOT NULL)",("owner",owner)))episodes=Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        await using(var cmd=Sql(c,tx,"SELECT count(*) FROM qd_education.assessments WHERE owner_id=@owner AND report IS NOT NULL",("owner",owner)))assessments=Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        await tx.CommitAsync(ct);var day=DateOnly.FromDateTime(DateTime.UtcNow);if(!dates.Contains(day))day=day.AddDays(-1);var streak=0;while(dates.Contains(day)){streak++;day=day.AddDays(-1);}
        return new(answered,correct,streak,activity.ToArray(),runs.ToArray(),episodes,assessments);
    }
    public async Task<EpisodeResult> Decide(Guid owner,EpisodeDecision decision,CancellationToken ct){
        if(decision.RequestId==Guid.Empty||decision.Exposure is not (0 or 50 or 100))throw new ArgumentException("Choose a valid allocation.");
        await using var c=await Open(ct);await using var tx=await c.BeginTransactionAsync(ct);
        await using(var gate=Sql(c,tx,"SELECT pg_advisory_xact_lock(hashtextextended(CAST(@owner AS text), 820120))",("owner",owner)))await gate.ExecuteNonQueryAsync(ct);
        await using(var count=Sql(c,tx,"SELECT count(*) FROM qd_education.episodes WHERE owner_id=@owner AND created_at_utc>=now()-interval '1 day'",("owner",owner)))if(Convert.ToInt64(await count.ExecuteScalarAsync(ct))>=100)throw new InvalidOperationException("Daily episode limit reached.");
        var result=new EpisodeResult(decision.RequestId,decision.Exposure,new[]{0,50,100}.Select(HistoricalEpisode.Compare).ToArray());
        await using(var cmd=Sql(c,tx,"INSERT INTO qd_education.episodes(id,owner_id,episode,exposure,result) VALUES(@id,@owner,@episode,@exposure,CAST(@result AS jsonb)) ON CONFLICT(id) DO NOTHING",("id",result.Id),("owner",owner),("episode",HistoricalEpisode.Id),("exposure",result.Exposure),("result",Encode(result))))await cmd.ExecuteNonQueryAsync(ct);
        var stored=await ReadEpisode(c,tx,owner,result.Id,ct);if(stored.Exposure!=decision.Exposure)throw new InvalidOperationException("Conflicting decision retry.");await tx.CommitAsync(ct);return stored;
    }
    private static async Task<EpisodeResult> ReadEpisode(NpgsqlConnection c,NpgsqlTransaction? tx,Guid owner,Guid id,CancellationToken ct){await using var cmd=Sql(c,tx,"SELECT result::text FROM qd_education.episodes WHERE id=@id AND owner_id=@owner",("id",id),("owner",owner));return await cmd.ExecuteScalarAsync(ct) is string json?Decode<EpisodeResult>(json):throw new KeyNotFoundException();}
    public async Task<EpisodeResult[]> Episodes(Guid owner,CancellationToken ct){await using var c=await Open(ct);await using var cmd=Sql(c,null,"SELECT result::text FROM qd_education.episodes WHERE owner_id=@owner ORDER BY created_at_utc DESC LIMIT 20",("owner",owner));await using var r=await cmd.ExecuteReaderAsync(ct);var list=new List<EpisodeResult>();while(await r.ReadAsync(ct))list.Add(Decode<EpisodeResult>(r.GetString(0)));return list.ToArray();}
}
