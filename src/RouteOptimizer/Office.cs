namespace DeliveryPlanning;

public sealed record AuditFilter(UserRole? Role = null, string? EntityType = null);
public sealed class AuditLogEntry(User user, string action, string entity, int entityId, string ipAddress)
{
    public int EntryId { get; } = Identity.Next();
    public DateTime Timestamp { get; } = DateTime.UtcNow;
    public int UserId { get; } = user.UserId;
    public string UserName { get; } = user.FullName;
    public UserRole UserRole { get; } = user.Role;
    public string IpAddress { get; } = ipAddress;
    public string ActionDescription { get; } = action;
    public string EntityType { get; } = entity;
    public int EntityId { get; } = entityId;
    public string FormatForDisplay() => $"{Timestamp:u} {UserName}: {ActionDescription} ({EntityType} №{EntityId})";
    public bool MatchesFilter(AuditFilter filter) => (filter.Role == null || filter.Role == UserRole) &&
        (filter.EntityType == null || filter.EntityType == EntityType);
}

public sealed partial class OrderImporter(Company company)
{
    public IReadOnlyList<string> SupportedFormats { get; } = Array.AsReadOnly(new[] { ".csv", ".xlsx" });
    private readonly Dictionary<string, string> columnMapping = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> failedRows = [];
    private readonly List<Order> importedOrders = [];
    public IReadOnlyList<Order> ImportedOrders => importedOrders.AsReadOnly();
    public IReadOnlyDictionary<string, string> ColumnMapping => columnMapping.AsReadOnly();
    public IReadOnlyList<string> GetFailedRows() => failedRows.AsReadOnly();

    private FileTable Load(FileInfo file)
    {
        using var stream=file.OpenRead();
        var table=ReadTable(stream,file.Extension.ToLowerInvariant());
        columnMapping.Clear();
        for (var i=0;i<Fields.Length;i++)
            if (table.Mapping[i]>=0) columnMapping[Fields[i]]=table.Headers[table.Mapping[i]];
        return table;
    }

    public IReadOnlyDictionary<string,string> SuggestColumnMapping(FileInfo file)
    {
        Load(file);
        return ColumnMapping;
    }

    public IReadOnlyList<Order> ImportFromFile(FileInfo file, DateOnly deliveryDate)
    {
        failedRows.Clear();
        var table=Load(file);
        if (table.Mapping[0]<0 || table.Mapping[2]<0)
            throw new InvalidDataException("Потрібні стовпці CustomerName і DeliveryAddress.");
        var orders=new List<Order>();
        for (var i=0;i<table.Rows.Count;i++)
        {
            string Get(int field,string fallback="") => table.Mapping[field]<0 ? fallback : table.Rows[i][table.Mapping[field]];
            var row=new DeliveryInput(Get(0),Get(1,"0"),Get(2),Get(3,"0"),Get(4,"0"),Get(5,"00:00"),Get(6,"23:59"),Get(7,"0"));
            if (Validate(row,out var v) is { } error)
            {
                failedRows.Add($"Рядок {i+2}: {error}");
                continue;
            }
            var order=company.ReceiveOrder(row.Name,row.Address,deliveryDate,null,v.Weight,v.Volume,v.Minutes);
            order.CustomerPhone=Get(1);
            order.SetTimeWindow(deliveryDate.ToDateTime(v.Start),deliveryDate.ToDateTime(v.End));
            orders.Add(order);
            importedOrders.Add(order);
        }
        return orders;
    }
}

public sealed record ReportParameters(DateOnly From, DateOnly To);
public sealed record ReportRow(int PlanId, DateOnly Date, int Orders, int Routes, double Progress);
public sealed record ReportDTO(IReadOnlyList<ReportRow> Rows);

public sealed class ReportGenerator(IEnumerable<RoutingPlan> plans, int maxPeriodDays = ReportGenerator.DefaultMaxDays)
{
    public const int DefaultMaxDays = 365;
    public int MaxPeriodDays { get; } = maxPeriodDays;
    public string ExportFormat => "JSON";
    public IReadOnlyList<string> AvailableTemplates { get; } = Array.AsReadOnly(new[] { "Виконання планів" });
    public IReadOnlyList<string> GetAvailableTemplates() => AvailableTemplates;
    public ReportDTO Generate(ReportParameters parameters)
    {
        var days = parameters.To.DayNumber - parameters.From.DayNumber + 1;
        if (days < 1 || days > MaxPeriodDays) throw new ArgumentException("Недопустимий період звіту.");
        return new ReportDTO(plans.Where(p => parameters.From <= p.DeliveryDate && p.DeliveryDate <= parameters.To)
            .Select(p => new ReportRow(p.PlanId, p.DeliveryDate, p.TotalOrders, p.Routes.Count, p.GetProgress())).ToArray());
    }
}
