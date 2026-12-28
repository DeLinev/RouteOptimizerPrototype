using DeliveryPlanning;
using Xunit;

namespace Lab11.Tests;

public class ItineraryTests
{
    [Fact(DisplayName="UC15. Дві точки, симетрія, нульова діагональ та округлення хвилин")]
    public void TwoPoints()
    {
        var service=new LocalRouting();
        var matrix=service.GetDistanceMatrix([new(0,0),new(0,1)]);
        Assert.InRange(matrix.GetDistance(0,1),111.19,111.20);
        Assert.Equal(matrix.GetDistance(0,1),matrix.GetDistance(1,0));
        Assert.Equal(223,matrix.GetTravelTime(1,0));
        Assert.Equal(0,matrix.GetTravelTime(0,0));
    }

    [Fact(DisplayName="UC14. Повернення після зміни залишає замовлення нерозподіленим")]
    public void LateReturn()
    {
        var s=new Scenario();
        s.Plan.Orders[0].SetTimeWindow(s.Departure.AddHours(9),s.Departure.AddHours(10));
        Assert.Empty(s.Optimizer.Optimize(s.Plan,s.Matrix));
        Assert.Contains("Повернення",Assert.Single(s.Optimizer.Reasons[s.Plan.Orders[0]]));
    }

    [Fact(DisplayName="С-01. Матрицю прийнято на 4999 мс, таймер не скасовує перевірку пар")]
    public void BeforeDeadline()
    {
        var s=new Scenario();
        var run=s.Run();
        s.Clock.Advance(TimeSpan.FromMilliseconds(4999));
        run.ReceiveMatrix(s.Matrix);
        s.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(s.Plan.Routes);
        run.ConfirmAvailability();
        run.ConfirmAvailability();
        Assert.Single(s.Plan.Routes);
        Assert.True(run.Finished);
    }

    [Theory(DisplayName="UC16, T2. Перевантаження і повернення поза зміною блокують призначення чернетки")]
    [InlineData(true)]
    [InlineData(false)]
    public void AssignmentGuard(bool overweight)
    {
        var s=new Scenario();
        var route=s.Draft();
        var extra=s.AddOrder(2,overweight?100:1);
        if (!overweight) extra.SetTimeWindow(s.Departure.AddHours(9),s.Departure.AddHours(10));
        route.AddStop(new RouteStop(extra));
        Assert.NotEmpty(s.Optimizer.ValidateConstraints(route));
        Assert.Throws<TransitionRejectedException>(()=>route.Assign(s.Driver,s.Vehicle));
        Assert.Equal(RouteStatus.Draft,route.Status);
        Assert.Null(route.Driver);
        Assert.Null(route.Vehicle);
        Assert.Empty(s.Mail.Sent);
    }
}
