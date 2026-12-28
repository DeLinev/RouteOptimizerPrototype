using Phase = DeliveryPlanning.ExecutionPhase;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("RouteOptimizer.Api")]
namespace DeliveryPlanning;

public sealed class TransitionRejectedException(string message) : InvalidOperationException(message);

public sealed class Route
{
    private readonly List<RouteStop> stops = [];
    private bool discarded;
    public int RouteId { get; } = Identity.Next();
    public RoutingPlan Plan { get; }
    public RouteStatus Status { get; private set; } = RouteStatus.Draft;
    public Phase? ExecutionPhase { get; private set; }
    public Driver? Driver { get; private set; }
    public Vehicle? Vehicle { get; private set; }
    public DateTime? SuspendedAt { get; private set; }
    public int CurrentStopIndex { get; private set; }
    public double TotalDistanceKm { get; private set; }
    public int EstimatedDurationMin { get; private set; }
    public DateTime PlannedStartTime { get; }
    public Vehicle? ProposedVehicle { get; }
    public Driver? ProposedDriver { get; }
    public DateTime ReturnLimit { get; }
    public DateTime PlannedEndTime { get; private set; }
    public IReadOnlyList<RouteStop> Stops => stops.AsReadOnly();

    /// <summary>T1. План створює непорожню чернетку за результатом оптимізації.</summary>
    internal Route(RoutingPlan plan, IReadOnlyList<RouteStop> initialStops,
        Vehicle? proposedVehicle=null,Driver? proposedDriver=null,DateTime? start=null,DateTime? limit=null)
    {
        Plan = plan;
        ProposedVehicle=proposedVehicle;
        ProposedDriver=proposedDriver;
        PlannedStartTime=start??plan.Departure;
        ReturnLimit=limit??DateTime.MaxValue;
        if (initialStops.Count == 0) throw new ArgumentException("Маршрут повинен містити зупинку.");
        if (initialStops.Select(s => s.Order).Distinct().Count() != initialStops.Count)
            throw new ArgumentException("Повторне замовлення в маршруті.");
        foreach (var stop in initialStops) CheckNewStop(stop);
        SetStops(initialStops);
    }

    private void Require(RouteStatus status, Phase? phase = null)
    {
        if (discarded || Status != status || (phase.HasValue && ExecutionPhase != phase))
            throw new TransitionRejectedException("Команду відхилено в поточному стані маршруту.");
    }

    private void CheckNewStop(RouteStop stop)
    {
        if (stop.Owner != null || stop.Order.Stop != null || !Plan.Orders.Contains(stop.Order) ||
            stop.Order.DeliveryDate != Plan.DeliveryDate || stop.Order.Status != OrderStatus.Unassigned)
            throw new ArgumentException("Потрібна вільна зупинка для замовлення цього плану.");
    }

    private void SetStops(IReadOnlyList<RouteStop> sequence)
    {
        var matrix = Plan.Matrix ?? throw new InvalidOperationException("Для маршруту потрібна матриця.");
        var depot = matrix.Index(Plan.Depot.Location);
        var previous = depot;
        var time = PlannedStartTime;
        double distance = 0;
        var legs = new List<(int Minutes, double Km, DateTime Arrival)>();
        foreach (var stop in sequence)
        {
            var next = matrix.Index(stop.Order.GeocodeAddress());
            var minutes = matrix.GetTravelTime(previous, next);
            var km = matrix.GetDistance(previous, next);
            time = time.AddMinutes(minutes);
            if (time < stop.Order.TimeWindowStart) time = stop.Order.TimeWindowStart;
            legs.Add((minutes, km, time));
            time = time.AddMinutes(stop.Order.ServiceDurationMin);
            distance += km;
            previous = next;
        }
        var end = time.AddMinutes(matrix.GetTravelTime(previous, depot));
        foreach (var removed in stops.Except(sequence))
        {
            removed.Order.Stop = null;
            removed.Owner = null;
        }
        stops.Clear();
        stops.AddRange(sequence);
        for (var i = 0; i < stops.Count; i++)
        {
            var stop = stops[i];
            stop.Owner = this;
            stop.Order.Stop = stop;
            stop.SetSequence(i + 1);
            (stop.TravelTimeFromPrevMin, stop.DistanceFromPrevKm, stop.EstimatedArrivalTime) = legs[i];
        }
        PlannedEndTime = end;
        TotalDistanceKm = distance + matrix.GetDistance(previous, depot);
        EstimatedDurationMin = (int)Math.Ceiling((end - PlannedStartTime).TotalMinutes);
    }

    public void RecalculateTimings()
    {
        Require(RouteStatus.Draft);
        SetStops(stops.ToArray());
    }

    /// <summary>I1. Додати зупинку й перерахувати час у чернетці.</summary>
    public void AddStop(RouteStop stop)
    {
        Require(RouteStatus.Draft);
        CheckNewStop(stop);
        SetStops([.. stops, stop]);
    }

    /// <summary>I2. Після видалення останньої зупинки план вилучає чернетку через T14.</summary>
    public void RemoveStop(RouteStop stop)
    {
        Require(RouteStatus.Draft);
        if (!stops.Contains(stop)) throw new ArgumentException("Зупинка іншого маршруту.");
        if (stops.Count == 1) Plan.RemoveRoute(this);
        else SetStops(stops.Where(s => s != stop).ToArray());
    }

    /// <summary>I3. Переставити наявні зупинки та перерахувати час без зміни стану.</summary>
    public void ReorderStops(IReadOnlyList<int> newSequence)
    {
        Require(RouteStatus.Draft);
        var byId = stops.ToDictionary(s => s.StopId);
        if (newSequence.Count != stops.Count || newSequence.Distinct().Count() != stops.Count ||
            !newSequence.All(byId.ContainsKey)) throw new ArgumentException("Очікується перестановка всіх зупинок.");
        SetStops(newSequence.Select(id => byId[id]).ToArray());
    }

    /// <summary>T2. Вхід у Assigned блокує редагування й сповіщає водія.</summary>
    public void Assign(Driver driver, Vehicle vehicle)
    {
        Require(RouteStatus.Draft);
        if (stops.Sum(s=>s.Order.WeightKg)>vehicle.MaxPayloadKg+1e-9 ||
            stops.Sum(s=>s.Order.VolumeM3)>vehicle.MaxVolumeM3+1e-9 ||
            !driver.Shifts.Any(s=>s.IsDriverAvailable(PlannedStartTime) &&
                PlannedEndTime<=s.EndTime.AddMinutes(-s.BreakDurationMin)) || PlannedEndTime>Plan.ClosingTime)
            throw new TransitionRejectedException("Рейс перевищує місткість або межі робочого часу.");
        if (driver.Company != Plan.Depot.Company || vehicle.Company != Plan.Depot.Company ||
            !driver.HasShift(Plan.DeliveryDate) || !vehicle.IsAvailable())
            throw new TransitionRejectedException("Для призначення потрібні зміна водія на дату рейсу й активне авто компанії.");
        (Driver, Vehicle, Status) = (driver, vehicle, RouteStatus.Assigned);
        driver.Assign(this);
        try
        {
            if (!Plan.Notifications.NotifyDriverAssignment(driver, this))
                throw new InvalidOperationException("Сповіщення про призначення не прийнято.");
        }
        catch
        {
            driver.Unassign(this);
            (Driver, Vehicle, Status) = (null, null, RouteStatus.Draft);
            throw;
        }
        foreach (var stop in stops) stop.Order.Status = OrderStatus.Assigned;
        Plan.OnRouteStatusChanged(this);
    }

    internal void RestoreAssignment()
    {
        Require(RouteStatus.Draft);
        Driver=ProposedDriver ?? throw new InvalidOperationException();
        Vehicle=ProposedVehicle ?? throw new InvalidOperationException();
        Driver.Assign(this);
        Status=RouteStatus.Assigned;
    }

    internal void RestoreProgress(Phase phase,int index,DateTime? paused,DateTime? arrival)
    {
        Require(RouteStatus.Assigned);
        Status=paused.HasValue?RouteStatus.Suspended:RouteStatus.InProgress;
        (ExecutionPhase,CurrentStopIndex,SuspendedAt)=(phase,index,paused);
        if(arrival.HasValue) stops[index].SetArrival(arrival.Value);
    }

    /// <summary>T3. Зняти обидва підтверджені призначення.</summary>
    public void Unassign()
    {
        Require(RouteStatus.Assigned);
        Driver!.Unassign(this);
        (Driver, Vehicle, Status) = (null, null, RouteStatus.Draft);
        foreach (var stop in stops) stop.Order.Status = OrderStatus.Unassigned;
        Plan.OnRouteStatusChanged(this);
    }

    /// <summary>T4, T5. Почати рейс з автоматичним входом у Loading.</summary>
    public void Start()
    {
        Require(RouteStatus.Assigned);
        (Status, ExecutionPhase) = (RouteStatus.InProgress, Phase.Loading);
        foreach (var stop in stops) stop.Order.Status = OrderStatus.InProgress;
        Plan.OnRouteStatusChanged(this);
    }

    /// <summary>T6. Виїхати з депо.</summary>
    public void DepartDepot()
    {
        Require(RouteStatus.InProgress, Phase.Loading);
        ExecutionPhase = Phase.InTransit;
    }

    /// <summary>T7. Прибути на поточну зупинку.</summary>
    public void ArriveAtStop() => ArriveAtStop(Plan.Clock.GetUtcNow().UtcDateTime);

    internal void ArriveAtStop(DateTime time)
    {
        Require(RouteStatus.InProgress, Phase.InTransit);
        stops[CurrentStopIndex].SetArrival(time);
        ExecutionPhase = Phase.AtStop;
    }

    /// <summary>T8, T9. Після запису результату вибрати наступну зупинку або депо.</summary>
    public void RecordStopResult(DeliveryResult result)
    {
        Require(RouteStatus.InProgress, Phase.AtStop);
        stops[CurrentStopIndex].AttachResult(result);
        CurrentStopIndex++;
        ExecutionPhase = CurrentStopIndex < stops.Count ? Phase.InTransit : Phase.Returning;
    }

    /// <summary>T10, T11. Зберегти фазу руху для H і зафіксувати час входу в паузу.</summary>
    public void Suspend()
    {
        Require(RouteStatus.InProgress);
        if (ExecutionPhase is not (Phase.InTransit or Phase.Returning))
            throw new TransitionRejectedException("Пауза дозволена лише під час руху.");
        SuspendedAt = Plan.Clock.GetUtcNow().UtcDateTime;
        Status = RouteStatus.Suspended;
        Plan.OnRouteStatusChanged(this);
    }

    /// <summary>T12. Вузол історії H повертає маршрут у збережену фазу.</summary>
    public void Resume()
    {
        Require(RouteStatus.Suspended);
        Status = RouteStatus.InProgress;
        Plan.OnRouteStatusChanged(this);
    }

    /// <summary>T13. Зберегти завершений рейс із фазою Returning.</summary>
    public void Complete()
    {
        Require(RouteStatus.InProgress, Phase.Returning);
        Status = RouteStatus.Completed;
        Plan.OnRouteStatusChanged(this);
    }

    /// <summary>T14. Вилучити чернетку з плану й звільнити її зупинки.</summary>
    public void Discard()
    {
        Require(RouteStatus.Draft);
        foreach (var stop in stops)
        {
            stop.Order.Stop = null;
            stop.Owner = null;
        }
        stops.Clear();
        discarded = true;
        Plan.Detach(this);
    }
}
