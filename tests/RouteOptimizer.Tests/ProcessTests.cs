using DeliveryPlanning;
using Xunit;

namespace Lab11.Tests;

public sealed class ProcessTests
{
    [Fact(DisplayName = "BPMN: одночасне завершення гілок запускає розподіл один раз")]
    public async Task ConcurrentCompletionCreatesOneRoute()
    {
        var s = new Scenario();
        var run = s.Run();
        await Task.WhenAll(Task.Run(run.ConfirmAvailability), Task.Run(() => run.ReceiveMatrix(s.Matrix)));
        var draft = Assert.Single(s.Plan.Routes);
        run.ConfirmAvailability();
        run.ReceiveMatrix(s.Matrix);
        Assert.Same(draft, Assert.Single(s.Plan.Routes));
        Assert.True(run.Finished);
    }

    [Fact(DisplayName = "С-01 Розподіл після завершення обох паралельних гілок")]
    public void WaitForBothBranches()
    {
        var s = new Scenario();
        var run = s.Run();
        run.ReceiveMatrix(s.Matrix);
        Assert.Empty(s.Plan.Routes);
        Assert.False(run.Finished);
        s.Clock.Advance(TimeSpan.FromSeconds(6));
        Assert.False(run.Finished);
        run.ConfirmAvailability();
        Assert.Equal(RouteStatus.Draft, Assert.Single(s.Plan.Routes).Status);
        Assert.Empty(s.Plan.GetUnassignedOrders());
        Assert.Equal(PlanStatus.Optimized, s.Plan.Status);
        Assert.True(run.Finished);
    }

    [Fact(DisplayName = "С-02 Повторний розрахунок із резервним авто")]
    public void AllocateWithReserve()
    {
        var s = new Scenario(2, weight: 60);
        var run = s.Run();
        run.ConfirmAvailability();
        Assert.Empty(s.Plan.Routes);
        run.ReceiveMatrix(s.Matrix);
        var old = Assert.Single(s.Plan.Routes);
        Assert.Single(s.Plan.GetUnassignedOrders());
        Assert.True(run.AwaitingAllocationDecision);
        var reserve = s.Crew("2");
        run.AddReserve(reserve.Vehicle, reserve.Driver);
        Assert.DoesNotContain(old, s.Plan.Routes);
        Assert.Equal(2, s.Plan.Routes.Count);
        Assert.All(s.Plan.Routes, r => Assert.Equal(RouteStatus.Draft, r.Status));
        Assert.Equal(2, s.Plan.Routes.SelectMany(r => r.Stops).Select(stop => stop.Order).Distinct().Count());
        Assert.Empty(s.Plan.GetUnassignedOrders());
        Assert.Same(s.Matrix, s.Plan.Matrix);
        Assert.True(run.Finished);
        Assert.Equal(PlanStatus.Optimized, s.Plan.Status);
    }

    [Fact(DisplayName = "С-03 Ручне опрацювання після вичерпання резерву")]
    public void ManuallyPostpone()
    {
        var s = new Scenario(2);
        var late = s.Plan.Orders[1];
        late.SetTimeWindow(s.Departure.AddHours(-2), s.Departure.AddHours(-1));
        var run = s.Run();
        run.ReceiveMatrix(s.Matrix);
        run.ConfirmAvailability();
        var draft = Assert.Single(s.Plan.Routes);
        Assert.Same(late, Assert.Single(s.Plan.GetUnassignedOrders()));
        var tomorrow = s.Plan.DeliveryDate.AddDays(1);
        run.Postpone(late, tomorrow);
        Assert.Same(draft, Assert.Single(s.Plan.Routes));
        Assert.Equal(tomorrow, late.DeliveryDate);
        Assert.Equal(OrderStatus.Unassigned, late.Status);
        Assert.Equal(PlanStatus.Optimized, s.Plan.Status);
        Assert.True(run.Finished);
    }

    [Fact(DisplayName = "С-04 Помилка під час розрахунку матриці")]
    public void MatrixError()
    {
        var s = new Scenario();
        var run = s.Run();
        run.ConfirmAvailability();
        run.MatrixFailed("Сервіс маршрутизації недоступний");
        Assert.Equal("Сервіс маршрутизації недоступний", run.Error);
        Assert.True(run.Finished);
        run.ReceiveMatrix(s.Matrix);
        Assert.Empty(s.Plan.Routes);
        Assert.Equal(PlanStatus.Draft, s.Plan.Status);
    }

    [Fact(DisplayName = "С-05 Сплив строк очікування матриці")]
    public void MatrixTimeout()
    {
        var s = new Scenario();
        var run = s.Run();
        run.ConfirmAvailability();
        s.Clock.Advance(TimeSpan.FromMilliseconds(4999));
        Assert.False(run.Finished);
        s.Clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(run.Finished);
        Assert.Equal("Сплив строк очікування матриці.", run.Error);
        run.ReceiveMatrix(s.Matrix);
        Assert.Empty(s.Plan.Routes);
        Assert.Equal(PlanStatus.Draft, s.Plan.Status);
    }
}
