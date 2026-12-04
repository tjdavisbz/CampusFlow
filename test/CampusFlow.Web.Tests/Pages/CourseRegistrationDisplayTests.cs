using CampusFlow.CourseSelections;
using Xunit;
namespace CampusFlow.Pages;
public sealed class CourseRegistrationDisplayTests
{
    [Theory] [InlineData(true,false,"Approved")] [InlineData(false,true,"Approved")] [InlineData(false,false,"Unofficial")]
    public void Manual_and_scheduler_approved_courses_display_approved_while_pending_courses_remain_distinct(bool entered,bool approved,string label)
    {var row=new CourseSelectionRegistrationDto{Status="Unofficial",IsEnteredInElements=entered,IsApprovedByScheduler=approved,NeedsReview=!entered&&!approved};Assert.Equal(label,row.DisplayStatus);}
    [Fact] public void Official_or_withdrawn_status_is_not_relabelled()
    {Assert.Equal("Official",new CourseSelectionRegistrationDto{Status="Official",IsEnteredInElements=true}.DisplayStatus);Assert.Equal("Withdrawn",new CourseSelectionRegistrationDto{Status="Withdrawn",IsEnteredInElements=true}.DisplayStatus);}
}
