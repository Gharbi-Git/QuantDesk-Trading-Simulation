using System.Text.Json;
using QuantDesk.Modules.Academy;
namespace QuantDesk.UnitTests;
public sealed class ProfessionalAssessmentTests
{
    [Fact] public void All_events_have_randomized_private_gradable_assessments(){
        var now=DateTimeOffset.Parse("2026-12-10T12:00:00Z");
        foreach(var e in HistoricalMissions.Events){
            var profiles=new HashSet<string>();
            for(int seed=0;seed<100;seed++){
                var c=ProfessionalAssessment.Create(e,15,now,seed);
                var b=c.Scenario.Brief;profiles.Add(b.Profile!);
                Assert.Equal(now.AddMinutes(15),b.DeadlineUtc!.Value);
                Assert.Equal(6,c.Questions.Length);
                foreach(var q in c.Questions){Assert.InRange(q.Correct,0,q.Options.Length-1);Assert.Equal(q.Options.Length,q.Options.Distinct().Count());}
                var q4=c.Questions[3];var w=q4.Exposures![q4.Correct];
                Assert.True(b.Capital*(100-w)/100>=b.CashNeed);Assert.True(w>=b.MinimumExposure);
                Assert.True(b.DrawdownBudget is null||w*(1-c.StressFactor)<=b.DrawdownBudget.Value);
                var blank=new int?[6];var v=ProfessionalAssessment.View(c,blank,null,now);
                using var json=JsonDocument.Parse(JsonSerializer.Serialize(v,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
                Assert.False(json.RootElement.TryGetProperty("scenario",out _));
                Assert.False(json.RootElement.GetProperty("questions")[0].TryGetProperty("correct",out _));
                Assert.False(json.RootElement.GetProperty("questions")[0].TryGetProperty("explanation",out _));
                var grade=ProfessionalAssessment.Grade(c,c.Questions.Select(q=>(int?)q.Correct).ToArray(),false);
                Assert.Equal(6,grade.Score);Assert.Equal(w,grade.FinancialOutcome!.Allocation);
                Assert.Equal(0,ProfessionalAssessment.Grade(c,blank,true).Score);
                Assert.Null(ProfessionalAssessment.Grade(c,blank,true).FinancialOutcome);
                Assert.NotEqual(b.Profile,ProfessionalAssessment.Create(e,10,now,seed,b.Profile).Scenario.Brief.Profile);
            }
            Assert.Equal(3,profiles.Count);
        }
    }
    [Fact] public void Invalid_answers_are_rejected(){var c=ProfessionalAssessment.Create("credit-2008",10,DateTimeOffset.UtcNow,42);Assert.Throws<ArgumentException>(()=>ProfessionalAssessment.Grade(c,[99,null,null,null,null,null],false));Assert.Throws<ArgumentException>(()=>ProfessionalAssessment.Grade(c,[],false));}
}
