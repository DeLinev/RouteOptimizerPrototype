namespace DeliveryPlanning;

public sealed class RoutingPlan
{
    private readonly List<Route> routes = [];
    private readonly List<Order> orders = [];
    private readonly List<(Vehicle Vehicle, Driver Driver)> pairs = [];
    public int PlanId { get; } = Identity.Next();
    public Dispatcher Creator { get; }
    public Depot Depot { get; }
    public DateOnly DeliveryDate { get; }
    public DateTime Departure { get; }
    public DateTime ClosingTime { get; init; } = DateTime.MaxValue;
    internal void Track(Route route) => routes.Add(route);

    public Route RestoreDraft(IReadOnlyList<RouteStop> stops,Vehicle vehicle,Driver driver,DateTime start,DateTime limit)
    {
        if (!pairs.Contains((vehicle,driver))) throw new ArgumentException("Пара не належить плану.");
        var route=new Route(this,stops,vehicle,driver,start,limit);
        Track(route);
        return route;
    }
    public DateTime CreatedAt { get; }
    public PlanStatus Status { get; internal set; } = PlanStatus.Draft;
    public IReadOnlyList<Route> Routes => routes.AsReadOnly();
    public IReadOnlyList<Order> Orders => orders.AsReadOnly();
    public IReadOnlyList<(Vehicle Vehicle, Driver Driver)> Pairs => pairs.AsReadOnly();
    public int TotalOrders => orders.Count;
    public int TotalVehicles => pairs.Count;
    public DistanceMatrix? Matrix { get; private set; }
    public RouteOptimizer? Optimizer { get; private set; }
    public INotificationService Notifications { get; }
    public TimeProvider Clock { get; }

    public RoutingPlan(Dispatcher creator, Depot depot, DateTime departure, INotificationService notifications,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(notifications);
        if (creator.Company != depot.Company) throw new ArgumentException("Депо іншої компанії.");
        (Creator, Depot, Departure, Notifications) = (creator, depot, departure, notifications);
        Clock = clock ?? TimeProvider.System;
        CreatedAt = Clock.GetUtcNow().UtcDateTime;
        DeliveryDate = DateOnly.FromDateTime(departure);
        creator.RegisterPlan(this);
    }

    public void AddOrder(Order order)
    {
        if (order.Company != Depot.Company || order.DeliveryDate != DeliveryDate || orders.Contains(order))
            throw new ArgumentException("Замовлення не належить плану або вже додано.");
        orders.Add(order);
    }

    public void RemoveOrder(Order order)
    {
        if (routes.Any(r => r.Stops.Any(s => s.Order == order))) throw new InvalidOperationException("Замовлення має маршрут.");
        orders.Remove(order);
    }

    public void AddVehicleDriverPair(Vehicle vehicle, Driver driver)
    {
        if (vehicle.Depot != Depot || driver.Company != Depot.Company || pairs.Any(p => p.Vehicle == vehicle || p.Driver == driver))
            throw new ArgumentException("Авто або водія неможливо додати до плану.");
        pairs.Add((vehicle, driver));
    }

    public IReadOnlyList<Order> GetUnassignedOrders() => orders.Where(o =>
        o.DeliveryDate == DeliveryDate && o.Status != OrderStatus.Cancelled && o.Stop == null).ToList();

    public void UseMatrix(RouteOptimizer optimizer, DistanceMatrix matrix)
    {
        if (matrix.Plan != null && matrix.Plan != this)
            throw new ArgumentException("Матриця вже належить іншому плану.");
        if (Optimizer != null && Optimizer != optimizer)
            throw new ArgumentException("План закріплено за іншим оптимізатором.");
        if (Matrix != null) Matrix.Plan = null;
        matrix.Plan = this;
        (Optimizer, Matrix) = (optimizer, matrix);
    }

    /// <summary>T1. Прийняти впорядковані зупинки оптимізатора в новий маршрут плану.</summary>
    public Route CreateDraft(IReadOnlyList<RouteStop> stops)
    {
        var route = new Route(this, stops);
        routes.Add(route);
        return route;
    }

    public void RemoveRoute(Route route)
    {
        if (!routes.Contains(route)) throw new ArgumentException("Маршрут іншого плану.");
        route.Discard();
    }
    internal void Detach(Route route)
    {
        routes.Remove(route);
        if (routes.Count == 0) Status = PlanStatus.Draft;
        else OnRouteStatusChanged(routes[0]);
    }

    // Для часткового знімка API повний стан обчислює обробник черги після фіксації транзакції.
    public bool DeferAggregation { get; init; }
    public void OnRouteStatusChanged(Route route)
    {
        if (!routes.Contains(route)) throw new ArgumentException("Маршрут іншого плану.");
        if(DeferAggregation) return;
        Status=AggregateStatus(routes.Select(r=>r.Status).ToArray(),GetUnassignedOrders().Count);
    }

    public static PlanStatus AggregateStatus(RouteStatus[] states,int remaining)
    {
        if(states.Length>0 && states.All(s=>s==RouteStatus.Completed)) return PlanStatus.Completed;
        if(states.Any(s=>s is RouteStatus.InProgress or RouteStatus.Suspended or RouteStatus.Completed))
            return PlanStatus.InProgress;
        if(states.Length>0 && states.All(s=>s==RouteStatus.Assigned)) return PlanStatus.Assigned;
        return remaining==0?PlanStatus.Optimized:PlanStatus.Draft;
    }

    public double GetProgress() => routes.Count == 0 ? 0 : (double)routes.Count(r => r.Status == RouteStatus.Completed) / routes.Count;
}

public sealed class RouteOptimizer(int maxIterations = 100000, int timeoutSeconds = 30)
{
    public int MaxIterations { get; } = maxIterations;
    public int TimeoutSeconds { get; } = timeoutSeconds;
    public string Algorithm => "Послідовне заповнення рейсів за доступністю, місткістю та часовими вікнами";

    public Dictionary<Order,HashSet<string>> Reasons { get; } = [];

    /// <summary>T1, UC14. Побудова рейсів за матрицею після перевірки ресурсів.</summary>
    public IReadOnlyList<Route> Optimize(RoutingPlan plan, DistanceMatrix matrix)
    {
        if (matrix.Plan != null && matrix.Plan != plan) throw new ArgumentException("Матриця іншого плану.");
        if (plan.Routes.Count!=0) throw new InvalidOperationException("Спочатку вилучіть попередні чернетки.");
        plan.UseMatrix(this,matrix);
        Reasons.Clear();
        var pending=plan.GetUnassignedOrders().Where(o=>o.Location!=null && o.Status==OrderStatus.Unassigned)
            .OrderBy(o=>o.TimeWindowEnd).ThenBy(o=>o.TimeWindowStart).ToList();
        foreach (var order in pending) Reasons[order]=[];
        var depot=matrix.Index(plan.Depot.Location);
        var timer=System.Diagnostics.Stopwatch.StartNew();
        int iterations=0;
        foreach (var (vehicle,driver) in plan.Pairs)
        {
            if (!vehicle.IsAvailable()) continue;
            List<Order> best=[];
            DateTime start=default,limit=default;
            foreach (var shift in driver.Shifts.Where(s=>s.WorkDate==plan.DeliveryDate && s.IsWorkDay).OrderBy(s=>s.StartTime))
            {
                var begin=shift.StartTime>plan.Departure?shift.StartTime:plan.Departure;
                var end=shift.EndTime.AddMinutes(-shift.BreakDurationMin);
                if (end>plan.ClosingTime) end=plan.ClosingTime;
                int previous=depot;
                var time=begin;
                double load=0,volume=0;
                var candidate=new List<Order>();
                foreach (var order in pending)
                {
                    if (++iterations>MaxIterations || timer.Elapsed.TotalSeconds>=TimeoutSeconds)
                        throw new TimeoutException("Вичерпано час розрахунку.");
                    int next=matrix.Index(order.GeocodeAddress());
                    var arrival=time.AddMinutes(matrix.GetTravelTime(previous,next));
                    if (arrival<order.TimeWindowStart) arrival=order.TimeWindowStart;
                    var leave=arrival.AddMinutes(order.ServiceDurationMin);
                    var problems=new List<string>();
                    if (load+order.WeightKg>vehicle.MaxPayloadKg+1e-9) problems.Add("Недостатньо вантажності");
                    if (volume+order.VolumeM3>vehicle.MaxVolumeM3+1e-9) problems.Add("Недостатньо об’єму");
                    if (arrival>order.TimeWindowEnd) problems.Add("Запізнення до одержувача");
                    if (leave.AddMinutes(matrix.GetTravelTime(next,depot))>end)
                        problems.Add("Повернення після завершення зміни або закриття депо");
                    if (problems.Count>0)
                    {
                        foreach (var problem in problems) Reasons[order].Add(vehicle.LicensePlate+" · "+problem);
                        continue;
                    }
                    candidate.Add(order);
                    load+=order.WeightKg;
                    volume+=order.VolumeM3;
                    previous=next;
                    time=leave;
                }
                if (candidate.Count>best.Count) (best,start,limit)=(candidate,begin,end);
            }
            if (best.Count==0) continue;
            var route=new Route(plan,best.Select(o=>new RouteStop(o)).ToArray(),vehicle,driver,start,limit);
            if (ValidateConstraints(route).Count!=0) throw new InvalidOperationException("Порушено обмеження рейсу.");
            plan.Track(route);
            foreach (var order in best) pending.Remove(order);
        }
        plan.Status=plan.GetUnassignedOrders().Count==0?PlanStatus.Optimized:PlanStatus.Draft;
        return plan.Routes.ToArray();
    }

    public IReadOnlyList<string> ValidateConstraints(Route route)
    {
        var errors=new List<string>();
        foreach (var s in route.Stops.Where(s=>s.EstimatedArrivalTime>s.Order.TimeWindowEnd))
            errors.Add($"Запізнення до одержувача на зупинці {s.SequenceNumber}.");
        if ((route.Vehicle??route.ProposedVehicle) is { } v)
        {
            if (route.Stops.Sum(s=>s.Order.WeightKg)>v.MaxPayloadKg+1e-9) errors.Add("Перевищено вантажність.");
            if (route.Stops.Sum(s=>s.Order.VolumeM3)>v.MaxVolumeM3+1e-9) errors.Add("Перевищено об’єм.");
        }
        if (route.PlannedEndTime>route.ReturnLimit) errors.Add("Повернення після зміни або закриття депо.");
        return errors;
    }
}

// Події очікування матриці й перевірки доступності відповідають шлюзам BPMN UC14.
public sealed class PlanningRun
{
    private readonly Lock gate = new();
    private readonly RoutingPlan plan;
    private readonly RouteOptimizer optimizer;
    private readonly DateTimeOffset deadline;
    private readonly ITimer matrixTimer;
    private DistanceMatrix? matrix;
    private bool availabilityConfirmed;
    public string? Error { get; private set; }
    public bool Finished { get { lock (gate) return field; } private set; }
    public bool AwaitingAllocationDecision { get; private set; }

    public PlanningRun(RoutingPlan plan, RouteOptimizer optimizer, TimeSpan timeout)
    {
        if (plan.Status != PlanStatus.Draft || timeout <= TimeSpan.Zero) throw new ArgumentException("Неприпустимий запуск.");
        (this.plan, this.optimizer) = (plan, optimizer);
        deadline = plan.Clock.GetUtcNow() + timeout;
        lock (gate)
            matrixTimer = plan.Clock.CreateTimer(_ => OnMatrixTimeout(), null, timeout, Timeout.InfiniteTimeSpan);
    }

    public void ReceiveMatrix(DistanceMatrix value)
    {
        lock (gate)
        {
            ArgumentNullException.ThrowIfNull(value);
            CheckTimeout();
            if (Finished || matrix != null) return;
            matrix = value;
            matrixTimer.Dispose();
            TryAllocate();
        }
    }

    public void ConfirmAvailability()
    {
        lock (gate)
        {
            CheckTimeout();
            if (Finished || availabilityConfirmed) return;
            availabilityConfirmed = true;
            TryAllocate();
        }
    }

    public void CheckTimeout()
    {
        lock (gate)
        {
            if (plan.Clock.GetUtcNow() >= deadline) OnMatrixTimeout();
        }
    }

    private void OnMatrixTimeout()
    {
        lock (gate)
        {
            if (!Finished && matrix == null)
                Stop("Сплив строк очікування матриці.");
        }
    }

    public void MatrixFailed(string reason)
    {
        lock (gate)
        {
            CheckTimeout();
            if (!Finished && matrix == null) Stop(reason);
        }
    }

    private void Stop(string reason)
    {
        matrixTimer.Dispose();
        Error = reason;
        Finished = true;
    }

    private void TryAllocate()
    {
        if (matrix == null || !availabilityConfirmed) return;
        optimizer.Optimize(plan, matrix);
        Finished = plan.GetUnassignedOrders().Count == 0;
        AwaitingAllocationDecision = !Finished;
    }

    public void AddReserve(Vehicle vehicle, Driver driver)
    {
        lock (gate)
        {
            if (!AwaitingAllocationDecision) throw new InvalidOperationException("Рішення диспетчера наразі не очікується.");
            plan.AddVehicleDriverPair(vehicle, driver);
            foreach (var old in plan.Routes.ToArray()) plan.RemoveRoute(old);
            TryAllocate();
        }
    }

    public void Postpone(Order order, DateOnly date)
    {
        lock (gate)
        {
            if (!AwaitingAllocationDecision || !plan.GetUnassignedOrders().Contains(order) || date <= plan.DeliveryDate)
                throw new InvalidOperationException("Перенесення недоступне.");
            order.Reschedule(date);
            plan.RemoveOrder(order);
            if (plan.GetUnassignedOrders().Count == 0)
            {
                plan.Status = PlanStatus.Optimized;
                Finished = true;
                AwaitingAllocationDecision = false;
            }
        }
    }
}
