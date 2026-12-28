using DeliveryPlanning;
using Xunit;

namespace Lab11.Tests;

public sealed class RouteCaseTests
{
    [Fact(DisplayName = "ТК-01 Рейс з однією зупинкою")]
    public void SingleStopTrip()
    {
        var s = new Scenario();
        var route = s.Draft();
        route.Assign(s.Driver, s.Vehicle);
        Assert.Equal(s.Driver.Email, Assert.Single(s.Mail.Sent).Recipient);
        Assert.Throws<TransitionRejectedException>(() => route.RemoveStop(route.Stops[0]));
        route.Start();
        Assert.Equal(ExecutionPhase.Loading, route.ExecutionPhase);
        route.DepartDepot();
        route.ArriveAtStop();
        route.RecordStopResult(s.Success());
        Assert.Equal(ExecutionPhase.Returning, route.ExecutionPhase);
        route.Complete();
        Assert.Equal(RouteStatus.Completed, Assert.Single(s.Plan.Routes).Status);
    }

    [Fact(DisplayName = "ТК-02 Видалення чернетки під час переоптимізації")]
    public void DiscardDraft()
    {
        var s = new Scenario();
        var route = s.Draft();
        route.Discard();
        Assert.Empty(s.Plan.Routes);
        Assert.Throws<TransitionRejectedException>(() => route.Assign(s.Driver, s.Vehicle));
    }

    [Fact(DisplayName = "ТК-03 Скасування призначення та вилучення чернетки")]
    public void UnassignAndDiscard()
    {
        var s = new Scenario();
        var route = s.At("Призначений");
        route.Unassign();
        Assert.Equal(RouteStatus.Draft, route.Status);
        Assert.Null(route.Driver);
        Assert.Null(route.Vehicle);
        Assert.Null(s.Driver.GetAssignedRoute(s.Plan.DeliveryDate));
        route.Discard();
        Assert.Empty(s.Plan.Routes);
    }

    [Fact(DisplayName = "ТК-04 Рейс із двома зупинками")]
    public void TwoStopTrip()
    {
        var s = new Scenario(2);
        var route = s.At("На зупинці");
        route.RecordStopResult(s.Success());
        Assert.Equal(ExecutionPhase.InTransit, route.ExecutionPhase);
        Assert.Same(s.Plan.Orders[1], route.Stops[route.CurrentStopIndex].Order);
        route.ArriveAtStop();
        route.RecordStopResult(s.Success());
        Assert.Equal(ExecutionPhase.Returning, route.ExecutionPhase);
        route.Complete();
        Assert.All(route.Stops, stop => Assert.True(stop.Result!.IsSuccessful));
        Assert.Equal(RouteStatus.Completed, route.Status);
    }

    [Fact(DisplayName = "ТК-05 Відновлення руху до зупинки")]
    public void ResumeToCustomer()
    {
        var s = new Scenario();
        var route = s.At("До зупинки");
        route.Suspend();
        Assert.Equal(RouteStatus.Suspended, route.Status);
        Assert.Equal(s.Departure, route.SuspendedAt);
        route.Resume();
        Assert.Equal(ExecutionPhase.InTransit, route.ExecutionPhase);
        route.ArriveAtStop();
        route.RecordStopResult(s.Success());
        route.Complete();
        Assert.Equal(RouteStatus.Completed, route.Status);
    }

    [Fact(DisplayName = "ТК-06 Відновлення повернення до депо")]
    public void ResumeToDepot()
    {
        var s = new Scenario();
        var route = s.At("До депо");
        route.Suspend();
        Assert.Equal(RouteStatus.Suspended, route.Status);
        Assert.Equal(s.Departure, route.SuspendedAt);
        route.Resume();
        Assert.Equal(ExecutionPhase.Returning, route.ExecutionPhase);
        route.Complete();
        Assert.Equal(RouteStatus.Completed, route.Status);
    }

    [Fact(DisplayName = "ТК-07 Додавання зупинки до чернетки")]
    public void AppendStop()
    {
        var s = new Scenario();
        var route = s.Draft();
        var b = new RouteStop(s.AddOrder(2));
        route.AddStop(b);
        Assert.Equal(s.Plan.Orders.ToArray(), route.Stops.Select(stop => stop.Order).ToArray());
        Assert.Equal(s.Departure.AddMinutes(20), b.EstimatedArrivalTime);
        Assert.Equal(RouteStatus.Draft, route.Status);
        Assert.Empty(s.Mail.Sent);
        route.Discard();
        Assert.Empty(s.Plan.Routes);
    }

    [Fact(DisplayName = "ТК-08 Вилучення однієї з двох зупинок")]
    public void RemoveSecondStop()
    {
        var s = new Scenario(2);
        var route = s.Draft();
        route.RemoveStop(route.Stops[1]);
        Assert.Same(s.Plan.Orders[0], Assert.Single(route.Stops).Order);
        Assert.Equal(s.Departure.AddMinutes(16), route.PlannedEndTime);
        Assert.Equal(RouteStatus.Draft, Assert.Single(s.Plan.Routes).Status);
        route.Discard();
        Assert.Empty(s.Plan.Routes);
    }

    [Fact(DisplayName = "ТК-09 Зміна порядку зупинок у чернетці")]
    public void ReorderStops()
    {
        var s = new Scenario(2);
        var route = s.Draft();
        var a = route.Stops[0];
        var b = route.Stops[1];
        route.ReorderStops([b.StopId, a.StopId]);
        Assert.Equal(new[] { b, a }, route.Stops.ToArray());
        Assert.Equal(s.Departure.AddMinutes(10), b.EstimatedArrivalTime);
        Assert.Equal(s.Departure.AddMinutes(25), a.EstimatedArrivalTime);
        Assert.Equal(RouteStatus.Draft, route.Status);
        route.Discard();
        Assert.Empty(s.Plan.Routes);
    }

    [Fact(DisplayName = "ТК-10 Після поточної зупинки залишається 0")]
    public void NoStopsLeft()
    {
        var s = new Scenario(1);
        var route = s.At("На зупинці");
        var result = s.Success();
        route.RecordStopResult(result);
        Assert.Same(result, route.Stops[0].Result);
        Assert.Equal(0, route.Stops.Count - route.CurrentStopIndex);
        Assert.Equal(ExecutionPhase.Returning, route.ExecutionPhase);
    }

    [Fact(DisplayName = "ТК-11 Після поточної зупинки залишається 1")]
    public void OneStopLeft()
    {
        var s = new Scenario(2);
        var route = s.At("На зупинці");
        var result = s.Success();
        route.RecordStopResult(result);
        Assert.Same(result, route.Stops[0].Result);
        Assert.Equal(1, route.Stops.Count - route.CurrentStopIndex);
        Assert.Equal(ExecutionPhase.InTransit, route.ExecutionPhase);
        Assert.Same(s.Plan.Orders[1], route.Stops[route.CurrentStopIndex].Order);
    }

    [Fact(DisplayName = "ТК-12 Після поточної зупинки залишається 2")]
    public void TwoStopsLeft()
    {
        var s = new Scenario(3);
        var route = s.At("На зупинці");
        var result = s.Success();
        route.RecordStopResult(result);
        Assert.Same(result, route.Stops[0].Result);
        Assert.Equal(2, route.Stops.Count - route.CurrentStopIndex);
        Assert.Equal(ExecutionPhase.InTransit, route.ExecutionPhase);
        Assert.Same(s.Plan.Orders[1], route.Stops[route.CurrentStopIndex].Order);
    }

    [Fact(DisplayName = "ТК-13 Старт до призначення")]
    public void StartBeforeAssignment()
    {
        var route = new Scenario().Draft();
        Assert.Throws<TransitionRejectedException>(route.Start);
        Assert.Equal(RouteStatus.Draft, route.Status);
        Assert.Null(route.ExecutionPhase);
    }

    [Fact(DisplayName = "ТК-14 Редагування після призначення")]
    public void EditAssigned()
    {
        var s = new Scenario();
        var route = s.At("Призначений");
        var a = route.Stops[0];
        var b = new RouteStop(s.AddOrder(2));
        Assert.Throws<TransitionRejectedException>(() => route.AddStop(b));
        Assert.Same(a, Assert.Single(route.Stops));
        Assert.Equal(RouteStatus.Assigned, route.Status);
    }

    [Fact(DisplayName = "ТК-15 Призупинення на зупинці")]
    public void SuspendAtStop()
    {
        var route = new Scenario().At("На зупинці");
        Assert.Throws<TransitionRejectedException>(route.Suspend);
        Assert.Equal(ExecutionPhase.AtStop, route.ExecutionPhase);
        Assert.Equal(RouteStatus.InProgress, route.Status);
        Assert.Null(route.SuspendedAt);
    }

    [Fact(DisplayName = "ТК-16 Завершення під час паузи")]
    public void CompleteDuringPause()
    {
        var route = new Scenario().At("Призупинений");
        Assert.Throws<TransitionRejectedException>(route.Complete);
        Assert.Equal(RouteStatus.Suspended, route.Status);
        Assert.Equal(ExecutionPhase.Returning, route.ExecutionPhase);
    }

    [Fact(DisplayName = "ТК-17 Призначення водія без зміни")]
    public void AssignWithoutShift()
    {
        var s = new Scenario();
        var route = s.Draft();
        s.Driver.RemoveShift(Assert.Single(s.Driver.Shifts));
        s.Driver.StartShift();
        Assert.Throws<TransitionRejectedException>(() => route.Assign(s.Driver, s.Vehicle));
        AssertUnassigned(s, route);
    }

    [Fact(DisplayName = "ТК-18 Призначення неактивного авто")]
    public void AssignInactiveVehicle()
    {
        var s = new Scenario();
        var route = s.Draft();
        s.Vehicle.ChangeStatus(VehicleStatus.InRepair);
        Assert.Throws<TransitionRejectedException>(() => route.Assign(s.Driver, s.Vehicle));
        AssertUnassigned(s, route);
    }

    [Fact(DisplayName = "ТК-19 Призначення авто іншої компанії")]
    public void AssignForeignVehicle()
    {
        var s = new Scenario();
        var route = s.Draft();
        var foreignVehicle = new Scenario().Vehicle;
        Assert.Throws<TransitionRejectedException>(() => route.Assign(s.Driver, foreignVehicle));
        AssertUnassigned(s, route);
    }

    private static void AssertUnassigned(Scenario s, Route route)
    {
        Assert.Equal(RouteStatus.Draft, route.Status);
        Assert.Null(route.Driver);
        Assert.Null(route.Vehicle);
        Assert.Empty(s.Mail.Sent);
    }
}
