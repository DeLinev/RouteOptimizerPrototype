using DeliveryPlanning;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Optimizer = DeliveryPlanning.RouteOptimizer;

namespace Lab11.Tests;

internal sealed class Mailbox : IMessageTransport
{
    public List<(string Recipient, string Message)> Sent { get; } = [];
    public bool Accept { get; set; } = true;
    public string? Send(string server, string sender, string? apiKey, string recipient, string message)
    {
        if (!Accept) return null;
        Sent.Add((recipient, message));
        return Sent.Count.ToString();
    }
    public string GetStatus(string id) => int.TryParse(id, out var i) && i > 0 && i <= Sent.Count ? "Прийнято" : "Невідомо";
}

internal sealed class Scenario
{
    public readonly DateTime Departure = new(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc);
    public readonly Coordinate[] Points = [new(50, 28), new(50.1, 28), new(50.2, 28), new(50.3, 28)];
    public readonly Mailbox Mail = new();
    public readonly Optimizer Optimizer = new();
    public Company Company { get; }
    public Dispatcher Dispatcher { get; }
    public Driver Driver { get; }
    public Vehicle Vehicle { get; }
    public RoutingPlan Plan { get; }
    public DistanceMatrix Matrix { get; }
    public FakeTimeProvider Clock { get; }
    public Scenario(int count = 1, double weight = 1)
    {
        Clock = new FakeTimeProvider(Departure);
        Company = Company.Register("Доставка", "Офіс", "Адмін", "admin@example.test", "Депо", Points[0]);
        Dispatcher = (Dispatcher)Company.AddEmployee("Диспетчер", "dispatcher@example.test", UserRole.Dispatcher);
        var depot = Company.GetDepots()[0];
        Plan = new RoutingPlan(Dispatcher, depot, Departure,
            new ExternalNotificationAdapter(Mail, "test", "office@example.test"), Clock);
        (Vehicle, Driver) = Crew("1");
        Plan.AddVehicleDriverPair(Vehicle, Driver);
        var times = new int[,] { { 0, 8, 10, 20 }, { 8, 0, 12, 9 }, { 10, 15, 0, 5 }, { 20, 9, 5, 0 } };
        var distances = new double[4, 4];
        for (var i = 0; i < 4; i++)
        for (var j = 0; j < 4; j++) distances[i, j] = times[i, j] / 2.0;
        Matrix = new DistanceMatrix(Points, distances, times);
        for (var i = 1; i <= count; i++) AddOrder(i, weight);
    }
    public (Vehicle Vehicle, Driver Driver) Crew(string id)
    {
        var driver = (Driver)Company.AddEmployee("Водій " + id, $"driver{id}@example.test", UserRole.Driver);
        driver.AddShift(new ShiftSchedule(Departure.AddHours(-1), Departure.AddHours(9)));
        return (Company.AddVehicle("Авто " + id, 100, 10), driver);
    }
    public Order AddOrder(int point, double weight = 1)
    {
        var order = Company.ReceiveOrder("Клієнт", $"Зупинка {point}", Plan.DeliveryDate, Points[point], weight);
        Plan.AddOrder(order);
        return order;
    }
    public Route Draft() => Assert.Single(Optimizer.Optimize(Plan, Matrix));
    public Route At(string state)
    {
        var route = Draft();
        if (state == "Чорновий") return route;
        route.Assign(Driver, Vehicle);
        if (state == "Призначений") return route;
        route.Start();
        if (state == "На завантаженні") return route;
        route.DepartDepot();
        if (state == "До зупинки") return route;
        route.ArriveAtStop();
        if (state == "На зупинці") return route;
        route.RecordStopResult(Success());
        if (state == "До депо") return route;
        if (state == "Призупинений") route.Suspend();
        else if (state == "Завершений") route.Complete();
        else throw new ArgumentOutOfRangeException(nameof(state));
        return route;
    }
    public DeliveryResult Success()
    {
        var result = new DeliveryResult();
        result.RecordSuccess(Clock.GetUtcNow().UtcDateTime);
        return result;
    }
    public PlanningRun Run() => new(Plan, Optimizer, TimeSpan.FromSeconds(5));
}
