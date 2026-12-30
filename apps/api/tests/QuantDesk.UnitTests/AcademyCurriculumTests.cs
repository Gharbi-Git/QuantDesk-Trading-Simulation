using QuantDesk.Modules.Academy;
namespace QuantDesk.UnitTests;
public sealed class AcademyCurriculumTests
{
    [Fact] public void Every_known_lesson_has_one_server_authored_question()
    {
        Assert.Equal(85,AcademyContent.LessonIds.Distinct().Count());
        foreach(var id in AcademyContent.LessonIds)
        {
            var q=Assert.Single(AcademyContent.CourseQuestions(42,[id]));
            Assert.Equal(id,q.Lesson);Assert.Contains(q.Topic,AcademyContent.Topics);
            Assert.Equal(q.Options.Length,q.Options.Distinct().Count());
            Assert.Contains(q.Answer,q.Options);Assert.True(AcademyContent.Correct(q,q.Answer));
            Assert.All(q.Options,x=>Assert.InRange(x.Length,1,80));
        }
    }
    [Fact] public void Unit_scope_is_validated_and_remains_in_requested_order()
    {
        var ids=new[]{"compoundInterest","presentValue","annuities"};
        var questions=AcademyContent.CourseQuestions(9,ids);Assert.Equal(ids,questions.Select(q=>q.Lesson).ToArray());
        Assert.Throws<ArgumentException>(()=>AcademyContent.CourseQuestions(9,[]));
        Assert.Throws<ArgumentException>(()=>AcademyContent.CourseQuestions(9,["unknown"]));
        Assert.Throws<ArgumentException>(()=>AcademyContent.CourseQuestions(9,["stocks","stocks"]));
        Assert.Throws<ArgumentException>(()=>AcademyContent.CourseQuestions(9,AcademyContent.LessonIds.Take(21).ToArray()));
    }
}
