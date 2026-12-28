using System.Security.Cryptography;

namespace DeliveryPlanning;

public sealed class Company
{
    private readonly List<User> employees = [];
    private readonly List<Depot> depots = [];
    private readonly List<Vehicle> vehicles = [];
    private readonly List<Order> orders = [];
    private readonly List<AuditLogEntry> audit = [];

    public int CompanyId { get; } = Identity.Next();
    public string Name { get; private set; }
    public string ContactInfo { get; private set; }
    public string DefaultWorkingHours { get; set; } = "09:00–18:00";
    public DateTime RegistrationDate { get; } = DateTime.UtcNow;
    public IReadOnlyList<Vehicle> Vehicles => vehicles.AsReadOnly();
    public IReadOnlyList<Order> Orders => orders.AsReadOnly();

    private Company(string name, string contactInfo)
    {
        Name = name;
        ContactInfo = contactInfo;
    }

    public static Company Register(string name, string contactInfo, string adminName, string adminEmail,
        string depotAddress, Coordinate depotLocation)
    {
        var company = new Company(name, contactInfo);
        company.employees.Add(new CompanyAdmin(company, adminName, adminEmail, true));
        company.AddDepot("Основне депо", depotAddress, depotLocation);
        return company;
    }

    public void UpdateCompanyData(string name, string contactInfo) => (Name, ContactInfo) = (name, contactInfo);
    public IReadOnlyList<User> GetEmployees() => employees.AsReadOnly();
    public IReadOnlyList<Depot> GetDepots() => depots.AsReadOnly();

    public User AddEmployee(string fullName, string email, UserRole role)
    {
        if (employees.Any(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Працівника з такою поштою вже зареєстровано.");
        User employee = role switch
        {
            UserRole.Admin => new CompanyAdmin(this, fullName, email, false),
            UserRole.Dispatcher => new Dispatcher(this, fullName, email),
            UserRole.Driver => new Driver(this, fullName, email),
            _ => throw new ArgumentOutOfRangeException(nameof(role))
        };
        employees.Add(employee);
        return employee;
    }

    public Vehicle AddVehicle(string licensePlate, double maxPayloadKg, double maxVolumeM3, Depot? depot = null)
    {
        depot ??= depots[0];
        if (depot.Company != this) throw new ArgumentException("Депо іншої компанії.");
        var vehicle = new Vehicle(depot, licensePlate, maxPayloadKg, maxVolumeM3);
        vehicles.Add(vehicle);
        return vehicle;
    }

    public Depot AddDepot(string name, string address, Coordinate location)
    {
        var depot = new Depot(this, name, address, location);
        depots.Add(depot);
        return depot;
    }

    public Order ReceiveOrder(string customer, string address, DateOnly date, Coordinate? location,
        double weightKg = 0, double volumeM3 = 0, int serviceDurationMin = 0)
    {
        var order = new Order(this, customer, address, date, location, weightKg, volumeM3, serviceDurationMin);
        orders.Add(order);
        return order;
    }

    public void Log(User user, string action, string entity, int entityId, string ipAddress)
    {
        if (user.Company != this) throw new ArgumentException("Працівник іншої компанії.");
        audit.Add(new AuditLogEntry(user, action, entity, entityId, ipAddress));
    }

    public IReadOnlyList<AuditLogEntry> GetAuditLog(AuditFilter filter) => audit.Where(e => e.MatchesFilter(filter)).ToList();
}

public abstract class User
{
    protected User(Company company, string name, string email, UserRole role)
        => (Company, FullName, Email, Role) = (company, name, email, role);

    public Company Company { get; }
    public int UserId { get; } = Identity.Next();
    public string FullName { get; private set; }
    public string Email { get; }
    public string Phone { get; private set; } = "";
    protected string PasswordHash { get; private set; } = "";
    private readonly byte[] salt = RandomNumberGenerator.GetBytes(16);
    public UserStatus Status { get; private set; } = UserStatus.PendingActivation;
    public UserRole Role { get; }
    public string InterfaceLanguage { get; set; } = "uk";
    internal string? ActivationToken { get; private set; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public DateTime ActivationTokenExpiresAt { get; } = DateTime.UtcNow.AddDays(1);

    private byte[] Derive(string password) => Rfc2898DeriveBytes.Pbkdf2(password, salt, 210000, HashAlgorithmName.SHA512, 32);

    public bool Login(string email, string password) => Status == UserStatus.Active &&
        string.Equals(Email, email, StringComparison.OrdinalIgnoreCase) &&
        CryptographicOperations.FixedTimeEquals(Convert.FromHexString(PasswordHash), Derive(password));

    public void UpdateProfile(string fullName, string phone) => (FullName, Phone) = (fullName, phone);

    public bool Activate(string token, string newPassword)
    {
        if (Status != UserStatus.PendingActivation || token != ActivationToken || DateTime.UtcNow >= ActivationTokenExpiresAt ||
            string.IsNullOrWhiteSpace(newPassword)) return false;
        PasswordHash = Convert.ToHexString(Derive(newPassword));
        Status = UserStatus.Active;
        ActivationToken = null;
        return true;
    }

    public bool SendInvitation(INotificationService notifications, Uri activationPage) =>
        Status == UserStatus.PendingActivation && notifications.SendInvitation(Email, new UriBuilder(activationPage)
        { Query = "token=" + ActivationToken }.Uri.AbsoluteUri);

    public void Deactivate()
    {
        Status = UserStatus.Deactivated;
        ActivationToken = null;
    }
}

public sealed class CompanyAdmin : User
{
    internal CompanyAdmin(Company company, string name, string email, bool owner)
        : base(company, name, email, UserRole.Admin) => IsOwner = owner;
    public string Position { get; private set; } = "";
    public DateOnly AppointedAt { get; } = DateOnly.FromDateTime(DateTime.UtcNow);
    public bool IsOwner { get; private set; }
    public void UpdatePosition(string position) => Position = position;
    public void TransferOwnership(CompanyAdmin newOwner)
    {
        if (!IsOwner || Company != newOwner.Company) throw new InvalidOperationException("Передавання прав недоступне.");
        IsOwner = false;
        newOwner.IsOwner = true;
    }
}

public sealed class Dispatcher : User
{
    private readonly List<RoutingPlan> plans = [];
    private readonly HashSet<Depot> depots = [];
    internal Dispatcher(Company company, string name, string email) : base(company, name, email, UserRole.Dispatcher) { }
    public string WorkPhone { get; set; } = "";
    public string DefaultMapView { get; private set; } = "";
    public int ActivePlanCount => GetActivePlans().Count;
    public IReadOnlyList<RoutingPlan> GetActivePlans() => plans.Where(p => p.Status != PlanStatus.Completed).ToList();
    public IReadOnlyList<Depot> GetAssignedDepots() => depots.ToList();
    public void SetDefaultMapView(string view) => DefaultMapView = view;
    public void AssignDepot(Depot depot)
    {
        if (depot.Company != Company) throw new ArgumentException("Депо іншої компанії.");
        depots.Add(depot);
    }
    internal void RegisterPlan(RoutingPlan plan) => plans.Add(plan);
}

public sealed class Driver : User
{
    private readonly List<ShiftSchedule> shifts = [];
    private readonly List<Route> routes = [];
    internal Driver(Company company, string name, string email) : base(company, name, email, UserRole.Driver) { }
    public string LicenseNumber { get; set; } = "";
    public string LicenseCategory { get; set; } = "";
    public bool IsOnShift { get; private set; }
    public IReadOnlyList<ShiftSchedule> Shifts => shifts.AsReadOnly();
    public Route? GetAssignedRoute(DateOnly date) => routes.FirstOrDefault(r => r.Plan.DeliveryDate == date);
    public void StartShift() => IsOnShift = true;
    public void EndShift() => IsOnShift = false;
    public void AddShift(ShiftSchedule schedule)
    {
        if (schedule.Owner != null || shifts.Any(schedule.HasConflictWith)) throw new ArgumentException("Зміна вже зайнята.");
        schedule.Owner = this;
        shifts.Add(schedule);
    }
    public void RemoveShift(ShiftSchedule schedule)
    {
        if (shifts.Remove(schedule)) schedule.Owner = null;
    }
    public bool HasShift(DateOnly date) => shifts.Any(s => s.WorkDate == date && s.IsWorkDay);
    internal void Assign(Route route) => routes.Add(route);
    internal void Unassign(Route route) => routes.Remove(route);
}

public sealed class ShiftSchedule
{
    public int ScheduleId { get; } = Identity.Next();
    public Driver? Owner { get; internal set; }
    public DateOnly WorkDate => DateOnly.FromDateTime(StartTime);
    public DateTime StartTime { get; }
    public DateTime EndTime { get; }
    public bool IsWorkDay { get; }
    public int BreakDurationMin { get; }
    public ShiftSchedule(DateTime startTime, DateTime endTime, bool isWorkDay = true, int breakDurationMin = 0)
    {
        if (startTime >= endTime || breakDurationMin < 0 || breakDurationMin > (endTime - startTime).TotalMinutes)
            throw new ArgumentException("Неприпустимий інтервал зміни.");
        (StartTime, EndTime, IsWorkDay, BreakDurationMin) = (startTime, endTime, isWorkDay, breakDurationMin);
    }
    public double GetDurationHours() => (EndTime - StartTime).TotalHours - BreakDurationMin / 60.0;
    public bool HasConflictWith(ShiftSchedule other) => StartTime < other.EndTime && other.StartTime < EndTime;
    public bool IsDriverAvailable(DateTime dateTime) => IsWorkDay && StartTime <= dateTime && dateTime < EndTime;
}
