using DeliveryPlanning;
using Xunit;

namespace Lab11.Tests;

public sealed class InvariantTests
{
    [Fact(DisplayName = "Лаб. 2: матрицю обчислено для одного плану")]
    public void ForeignMatrixDoesNotReplaceExistingDrafts()
    {
        var a = new Scenario();
        var b = new Scenario();
        var first = a.Draft();
        var second = b.Draft();
        Assert.Throws<ArgumentException>(() => b.Optimizer.Optimize(b.Plan, a.Matrix));
        Assert.Same(a.Matrix, a.Plan.Matrix);
        Assert.Same(b.Matrix, b.Plan.Matrix);
        Assert.Same(first, Assert.Single(a.Plan.Routes));
        Assert.Same(second, Assert.Single(b.Plan.Routes));
    }

    [Fact(DisplayName = "Z: маршрут існує щонайменше з однією зупинкою")]
    public void LastStopRemovesDraft()
    {
        var s = new Scenario();
        var route = s.Draft();
        Assert.Throws<ArgumentException>(() => s.Plan.CreateDraft([]));
        route.RemoveStop(Assert.Single(route.Stops));
        Assert.Empty(s.Plan.Routes);
        Assert.Single(s.Plan.GetUnassignedOrders());
        Assert.Throws<TransitionRejectedException>(route.Start);
    }

    [Fact(DisplayName = "Alloy OneRoutePerStop: зупинка має одного власника")]
    public void StopHasOneRoute()
    {
        var s = new Scenario();
        var first = s.Draft();
        var second = s.Plan.CreateDraft([new RouteStop(s.AddOrder(2))]);
        var a = first.Stops[0];
        Assert.Throws<ArgumentException>(() => second.AddStop(a));
        Assert.Throws<ArgumentException>(() => second.AddStop(new RouteStop(a.Order)));
        Assert.Same(first, a.Owner);
        Assert.Single(second.Stops);
    }

    [Fact(DisplayName = "Z: зупинки утворюють послідовність без повторів")]
    public void SequenceIsInjective()
    {
        var s = new Scenario(2);
        var route = s.Draft();
        var ids = route.Stops.Select(stop => stop.StopId).ToArray();
        Assert.Throws<ArgumentException>(() => route.ReorderStops([ids[0], ids[0]]));
        Assert.Throws<ArgumentException>(() => route.AddStop(route.Stops[0]));
        Assert.Equal(ids, route.Stops.Select(stop => stop.StopId).ToArray());
    }

    [Fact(DisplayName = "Alloy ConfirmedAssignment: водій і авто призначаються разом")]
    public void ConfirmedCrewIsPaired()
    {
        var s = new Scenario();
        var r = s.Draft();
        s.Mail.Accept = false;
        Assert.Throws<InvalidOperationException>(() => r.Assign(s.Driver, s.Vehicle));
        Assert.Null(r.Driver);
        Assert.Null(r.Vehicle);
        Assert.Null(s.Driver.GetAssignedRoute(s.Plan.DeliveryDate));
        s.Mail.Accept = true;
        r.Assign(s.Driver, s.Vehicle);
        Assert.Same(s.Driver, r.Driver);
        Assert.Same(s.Vehicle, r.Vehicle);
        r.Unassign();
        Assert.Null(r.Driver);
        Assert.Null(r.Vehicle);
    }

    [Fact(DisplayName = "Alloy PhaseByStatus: фаза збережена під час паузи та після завершення")]
    public void PhaseFollowsStatus()
    {
        var s = new Scenario();
        var r = s.Draft();
        Assert.Null(r.ExecutionPhase);
        r.Assign(s.Driver, s.Vehicle);
        Assert.Null(r.ExecutionPhase);
        r.Start();
        Assert.Equal(ExecutionPhase.Loading, r.ExecutionPhase);
        r.DepartDepot();
        r.Suspend();
        Assert.Equal(ExecutionPhase.InTransit, r.ExecutionPhase);
        r.Resume();
        r.ArriveAtStop();
        r.RecordStopResult(s.Success());
        r.Complete();
        Assert.Equal(ExecutionPhase.Returning, r.ExecutionPhase);
    }

    [Fact(DisplayName = "Alloy OnePlanPerRoute: інший план не може вилучити маршрут")]
    public void RouteHasOnePlan()
    {
        var s = new Scenario();
        var route = s.Draft();
        var other = new RoutingPlan(s.Dispatcher, s.Plan.Depot, s.Departure, s.Plan.Notifications);
        Assert.Throws<ArgumentException>(() => other.RemoveRoute(route));
        Assert.Same(s.Plan, route.Plan);
        Assert.Same(route, Assert.Single(s.Plan.Routes));
        Assert.Empty(other.Routes);
    }
}
