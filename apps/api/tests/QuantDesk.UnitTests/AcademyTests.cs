using QuantDesk.Modules.Academy;
namespace QuantDesk.UnitTests;
public sealed class AcademyTests
{
    [Fact] public void Seeded_daily_questions_are_stable_and_have_valid_lesson_links(){
        var a=AcademyContent.Generate(42,"All",5);var b=AcademyContent.Generate(42,"All",5);
        Assert.Equal(5,a.Length);Assert.Equal(a.Select(q=>q.Prompt),b.Select(q=>q.Prompt));
        foreach(var q in AcademyContent.Bank(42)){Assert.Contains(q.Lesson,AcademyContent.LessonIds);Assert.True(AcademyContent.Correct(q,q.Answer));if(q.Kind!="number")Assert.Contains(q.Answer,q.Options);}
        Assert.All(AcademyContent.Generate(17,"Options",20),q=>Assert.Equal("Options",q.Topic));
    }
    [Fact] public void Numerical_grading_is_invariant_and_rejects_overflow(){
        var q=new AcademyQuestion("Trading","spread","number","Spread",[],"0.1","Ask minus bid");
        Assert.True(AcademyContent.Correct(q,"0.100"));Assert.False(AcademyContent.Correct(q,"0.11"));Assert.False(AcademyContent.Correct(q,"0,1"));Assert.False(AcademyContent.Correct(q,"-79228162514264337593543950335"));
    }
    [Fact] public void Historical_yields_reprice_exposure_and_cash_remains_constant(){
        var cash=HistoricalEpisode.Compare(0);var half=HistoricalEpisode.Compare(50);var all=HistoricalEpisode.Compare(100);
        Assert.Equal(100000m,cash.Points[^1].Value);Assert.Equal(100000m,all.Points[0].Value);
        Assert.Equal(4.25m,all.Points[^1].YieldPercent);Assert.True(all.FinalReturnPercent<half.FinalReturnPercent&&half.FinalReturnPercent<0);
        Assert.InRange(Math.Abs(half.Points[^1].Value-(100000m+all.Points[^1].Value)/2),0m,.01m);
        Assert.Throws<ArgumentException>(()=>HistoricalEpisode.Compare(101));
    }
}
