namespace DeliveryPlanning;

public sealed record Coordinate(double Latitude, double Longitude, string NormalizedAddress = "")
{
    public bool IsValid() => Latitude is >= -90 and <= 90 && Longitude is >= -180 and <= 180;
    public double DistanceTo(Coordinate other)
    {
        if (!IsValid() || !other.IsValid()) throw new ArgumentException("Некоректні координати.");
        const double radians = Math.PI / 180;
        var a = Math.Pow(Math.Sin((Latitude - other.Latitude) * radians / 2), 2) +
            Math.Cos(Latitude * radians) * Math.Cos(other.Latitude * radians) *
            Math.Pow(Math.Sin((Longitude - other.Longitude) * radians / 2), 2);
        return 6371 * 2 * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
    }
}

public sealed class Depot : IGeolocatable
{
    internal Depot(Company company, string name, string address, Coordinate location)
    {
        ArgumentNullException.ThrowIfNull(location);
        if (!location.IsValid()) throw new ArgumentException("Некоректні координати депо.");
        (Company, Name, Address, Location) = (company, name, address, location);
    }
    public int DepotId { get; } = Identity.Next();
    public Company Company { get; }
    public string Name { get; private set; }
    public string Address { get; private set; }
    public Coordinate Location { get; private set; }
    public string WorkingHours { get; set; } = "";
    public string ContactInfo { get; set; } = "";
    public DepotStatus Status { get; set; } = DepotStatus.Active;
    public void UpdateDetails(string name, string address)
    {
        if (address != Address) throw new ArgumentException("Для нової адреси потрібні координати.", nameof(address));
        Name = name;
    }

    public void UpdateDetails(string name, string address, Coordinate location)
    {
        ArgumentNullException.ThrowIfNull(location);
        if (!location.IsValid()) throw new ArgumentException("Некоректні координати депо.", nameof(location));
        (Name, Address, Location) = (name, address, location);
    }
    public IReadOnlyList<Vehicle> GetActiveVehicles() => Company.Vehicles.Where(v => v.Depot == this && v.IsAvailable()).ToList();
    public string GetAddress() => Address;
    public Coordinate GeocodeAddress() => Location;
}

public sealed class Vehicle
{
    internal Vehicle(Depot depot, string licensePlate, double payload, double volume)
    {
        (Depot, LicensePlate) = (depot, licensePlate);
        UpdateCharacteristics(payload, volume);
    }
    public Depot Depot { get; }
    public Company Company => Depot.Company;
    public int VehicleId { get; } = Identity.Next();
    public string LicensePlate { get; }
    public string Make { get; set; } = "";
    public string Model { get; set; } = "";
    public string Category { get; set; } = "";
    public double MaxPayloadKg { get; private set; }
    public double MaxVolumeM3 { get; private set; }
    public VehicleStatus Status { get; private set; } = VehicleStatus.Active;
    public void UpdateCharacteristics(double payload, double volume)
    {
        if (!double.IsFinite(payload) || !double.IsFinite(volume) || payload <= 0 || volume <= 0)
            throw new ArgumentOutOfRangeException(nameof(payload));
        (MaxPayloadKg, MaxVolumeM3) = (payload, volume);
    }
    public void ChangeStatus(VehicleStatus status) => Status = status;
    public bool IsAvailable() => Status == VehicleStatus.Active;
    public string GetTotalCapacity() => $"{MaxPayloadKg} кг, {MaxVolumeM3} м³";
}

public sealed class Order : IGeolocatable
{
    internal Order(Company company, string name, string address, DateOnly date, Coordinate? location,
        double weight, double volume, int serviceMinutes)
    {
        if (!double.IsFinite(weight) || !double.IsFinite(volume) || weight < 0 || volume < 0 || serviceMinutes < 0)
            throw new ArgumentException("Некоректні параметри доставки.");
        (Company, CustomerName, DeliveryAddress, DeliveryDate, Location) = (company, name, address, date, location);
        (WeightKg, VolumeM3, ServiceDurationMin) = (weight, volume, serviceMinutes);
        TimeWindowStart = date.ToDateTime(TimeOnly.MinValue);
        TimeWindowEnd = date.ToDateTime(TimeOnly.MaxValue);
        Status = location == null ? OrderStatus.NeedsGeocoding : OrderStatus.Unassigned;
    }
    public Company Company { get; }
    public int OrderId { get; } = Identity.Next();
    public string CustomerName { get; private set; }
    public string CustomerPhone { get; set; } = "";
    public string DeliveryAddress { get; private set; }
    public double WeightKg { get; }
    public double VolumeM3 { get; }
    public DateTime TimeWindowStart { get; private set; }
    public DateTime TimeWindowEnd { get; private set; }
    public int ServiceDurationMin { get; }
    public OrderStatus Status { get; internal set; }
    public DateOnly DeliveryDate { get; private set; }
    public Coordinate? Location { get; private set; }
    internal RouteStop? Stop { get; set; }
    public void SetTimeWindow(DateTime start, DateTime end)
    {
        if (start > end) throw new ArgumentException("Кінець вікна перед початком.");
        (TimeWindowStart, TimeWindowEnd) = (start, end);
    }
    public void UpdateDetails(string customerName, string address)
    {
        if (address != DeliveryAddress)
        {
            if (Stop != null) throw new InvalidOperationException("Замовлення вже включено в маршрут.");
            Location = null;
            Status = OrderStatus.NeedsGeocoding;
        }
        (CustomerName, DeliveryAddress) = (customerName, address);
    }
    public void Locate(Coordinate location)
    {
        if (!location.IsValid() || Stop != null) throw new InvalidOperationException("Неможливо змінити координати.");
        Location = location;
        if (Status == OrderStatus.NeedsGeocoding) Status = OrderStatus.Unassigned;
    }
    public void Cancel()
    {
        if (Stop != null) throw new InvalidOperationException("Замовлення вже включено в маршрут.");
        Status = OrderStatus.Cancelled;
    }
    public void Reschedule(DateOnly newDate)
    {
        if (Stop != null) throw new InvalidOperationException("Замовлення вже включено в маршрут.");
        var days = newDate.DayNumber - DeliveryDate.DayNumber;
        SetTimeWindow(TimeWindowStart.AddDays(days), TimeWindowEnd.AddDays(days));
        DeliveryDate = newDate;
        Status = Location == null ? OrderStatus.NeedsGeocoding : OrderStatus.Unassigned;
    }
    public string GetAddress() => DeliveryAddress;
    public Coordinate GeocodeAddress() => Location ?? throw new InvalidOperationException("Адресу ще не геокодовано.");
}

public sealed class DistanceMatrix
{
    private readonly double[,] distances;
    private readonly int[,] travelTimes;
    public int MatrixId { get; } = Identity.Next();
    public RoutingPlan? Plan { get; internal set; }
    public DateTime CalculatedAt { get; } = DateTime.UtcNow;
    public IReadOnlyList<Coordinate> Points { get; }
    public DistanceMatrix(IReadOnlyList<Coordinate> points, double[,] distances, int[,] travelTimes)
    {
        if (distances.GetLength(0) != points.Count || distances.GetLength(1) != points.Count ||
            travelTimes.GetLength(0) != points.Count || travelTimes.GetLength(1) != points.Count ||
            distances.Cast<double>().Any(v => !double.IsFinite(v) || v < 0) || travelTimes.Cast<int>().Any(v => v < 0))
            throw new ArgumentException("Некоректна матриця відстаней або часу.");
        Points = Array.AsReadOnly(points.ToArray());
        this.distances = (double[,])distances.Clone();
        this.travelTimes = (int[,])travelTimes.Clone();
    }
    public double GetDistance(int fromIndex, int toIndex) => distances[fromIndex, toIndex];
    public int GetTravelTime(int fromIndex, int toIndex) => travelTimes[fromIndex, toIndex];
    public int GetSize() => Points.Count;
    internal int Index(Coordinate point)
    {
        for (var i = 0; i < Points.Count; i++)
            if (Points[i].Latitude == point.Latitude && Points[i].Longitude == point.Longitude) return i;
        throw new ArgumentException("Точка відсутня в матриці.");
    }
}

public sealed class RouteStop(Order order)
{
    public int StopId { get; } = Identity.Next();
    public Order Order { get; } = order ?? throw new ArgumentNullException(nameof(order));
    public Route? Owner { get; internal set; }
    public int SequenceNumber { get; private set; }
    public DateTime EstimatedArrivalTime { get; internal set; }
    public DateTime? ActualArrivalTime { get; private set; }
    public StopStatus Status { get; private set; } = StopStatus.Pending;
    public double DistanceFromPrevKm { get; internal set; }
    public int TravelTimeFromPrevMin { get; internal set; }
    public DeliveryResult? Result { get; private set; }
    public void UpdateSequence(int newNumber)
    {
        var route = Owner ?? throw new InvalidOperationException("Зупинка ще не включена в маршрут.");
        if (newNumber < 1 || newNumber > route.Stops.Count) throw new ArgumentOutOfRangeException(nameof(newNumber));
        var ids = route.Stops.Where(s => s != this).Select(s => s.StopId).ToList();
        ids.Insert(newNumber - 1, StopId);
        route.ReorderStops(ids);
    }
    public void MarkArrived(DateTime time) => CurrentRoute().ArriveAtStop(time);
    public void RecordResult(DeliveryResult result) => CurrentRoute().RecordStopResult(result);
    private Route CurrentRoute()
    {
        if (Owner == null || Owner.CurrentStopIndex >= Owner.Stops.Count || Owner.Stops[Owner.CurrentStopIndex] != this)
            throw new InvalidOperationException("Зупинка не є поточною.");
        return Owner;
    }
    internal void SetSequence(int number) => SequenceNumber = number;
    internal void SetArrival(DateTime time) => ActualArrivalTime = time;
    internal void AttachResult(DeliveryResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Owner != null || Result != null || result.DeliveryTime == null)
            throw new InvalidOperationException("Результат має бути заповнений і належати одній зупинці.");
        Result = result;
        result.Owner = this;
        Status = result.IsSuccessful ? StopStatus.Completed : StopStatus.Failed;
        Order.Status = result.IsSuccessful ? OrderStatus.Delivered : OrderStatus.Failed;
    }
    public string ExportToNavigator()
    {
        var point = Order.GeocodeAddress();
        return FormattableString.Invariant($"geo:{point.Latitude},{point.Longitude}");
    }
}

public sealed class DeliveryResult
{
    public int ResultId { get; } = Identity.Next();
    public RouteStop? Owner { get; internal set; }
    public DateTime? DeliveryTime { get; private set; }
    public bool IsSuccessful { get; private set; }
    public string? FailureReason { get; private set; }
    public string? PhotoUrl { get; private set; }
    public string Comment { get; init; } = "";
    public void RecordSuccess(DateTime time,string? photo=null)
    {
        GuardEditable();
        (DeliveryTime, IsSuccessful, FailureReason, PhotoUrl) = (time, true, null, photo);
    }
    public void RecordFailure(string reason, string? photo,DateTime? time=null)
    {
        GuardEditable();
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        (DeliveryTime, IsSuccessful, FailureReason, PhotoUrl) = (time??DateTime.UtcNow, false, reason, photo);
    }
    private void GuardEditable()
    {
        if (Owner != null) throw new InvalidOperationException("Результат уже зафіксовано.");
    }
}
