using System.Net;
using System.Text;
using DeliveryPlanning;
using Xunit;

namespace Lab11.Tests;

public sealed class DomainTests
{
    [Fact(DisplayName = "Зміна адреси депо оновлює координати для планування")]
    public void DepotRelocationUpdatesAddressAndLocationTogether()
    {
        var depot = new Scenario().Plan.Depot;
        var point = new Coordinate(50.27, 28.68, "Нове депо");
        depot.UpdateDetails("Склад", point.NormalizedAddress, point);
        Assert.Throws<ArgumentException>(() => depot.UpdateDetails("Інше", "Інша адреса"));
        Assert.Throws<ArgumentException>(() => depot.UpdateDetails("Інше", "Інша адреса", new Coordinate(91, 0)));
        Assert.Equal("Склад", depot.Name);
        Assert.Equal(point.NormalizedAddress, depot.GetAddress());
        Assert.Equal(point, depot.GeocodeAddress());
        depot.UpdateDetails("Основний склад", depot.Address);
        Assert.Equal("Основний склад", depot.Name);
        Assert.Equal(point, depot.Location);
    }

    [Fact(DisplayName = "Лаб. 2: реєстрація компанії, запрошення та передавання прав")]
    public void CompanyCompositionAndAccountActivation()
    {
        var s = new Scenario();
        var owner = Assert.Single(s.Company.GetEmployees().OfType<CompanyAdmin>());
        Assert.Single(s.Company.GetDepots());
        Assert.True(owner.SendInvitation(s.Plan.Notifications, new Uri("https://example.test/activate")));
        var token = s.Mail.Sent.Single().Message.Split("token=")[1];
        Assert.True(owner.Activate(token, "лабораторна-перевірка"));
        Assert.False(owner.Activate(token, "інший"));
        Assert.True(owner.Login(owner.Email, "лабораторна-перевірка"));
        Assert.False(owner.Login(owner.Email, "інший"));
        var next = (CompanyAdmin)s.Company.AddEmployee("Новий", "new@example.test", UserRole.Admin);
        owner.TransferOwnership(next);
        Assert.True(next.IsOwner);
        Assert.False(owner.IsOwner);
        owner.Deactivate();
        Assert.False(owner.Login(owner.Email, "лабораторна-перевірка"));
        Assert.Equal("Прийнято", s.Plan.Notifications.GetDeliveryStatus("1"));
    }

    [Fact(DisplayName = "Лаб. 2: автопарк, доступність водія й активні плани")]
    public void FleetAndDispatch()
    {
        var s = new Scenario();
        var depot = s.Plan.Depot;
        s.Dispatcher.AssignDepot(depot);
        Assert.Same(depot, Assert.Single(s.Dispatcher.GetAssignedDepots()));
        Assert.Same(s.Vehicle, Assert.Single(depot.GetActiveVehicles()));
        s.Vehicle.ChangeStatus(VehicleStatus.InRepair);
        Assert.Empty(depot.GetActiveVehicles());
        Assert.Same(s.Plan, Assert.Single(s.Dispatcher.GetActivePlans()));
        Assert.Equal(1, s.Dispatcher.ActivePlanCount);
        Assert.Equal(s.Points[0], depot.GeocodeAddress());
        var shift = Assert.Single(s.Driver.Shifts);
        Assert.True(shift.IsDriverAvailable(shift.StartTime));
        Assert.False(shift.IsDriverAvailable(shift.EndTime));
        Assert.Equal(10, shift.GetDurationHours());
        Assert.Throws<ArgumentException>(() => s.Driver.AddShift(new ShiftSchedule(s.Departure, s.Departure.AddHours(1))));
    }

    [Fact(DisplayName = "Лаб. 2: імпорт CSV за назвами колонок і журнал помилкових рядків")]
    public void CsvImportSeparatesRejectedRows()
    {
        var s = new Scenario(0);
        using var dir = new TempDirectory();
        var file = new FileInfo(Path.Combine(dir.Path, "orders.csv"));
        File.WriteAllText(file.FullName, "DeliveryAddress;CustomerName\n\"Вул.; 7\";Марія\n;Іван\n");
        var importer = new OrderImporter(s.Company);
        var order = Assert.Single(importer.ImportFromFile(file, s.Plan.DeliveryDate));
        Assert.Equal("Вул.; 7", order.GetAddress());
        Assert.Same(order, Assert.Single(s.Company.Orders));
        Assert.Single(importer.GetFailedRows());
        Assert.Equal(OrderStatus.NeedsGeocoding, order.Status);
        order.Locate(s.Points[1]);
        Assert.Equal(OrderStatus.Unassigned, order.Status);
    }

    [Fact(DisplayName = "Лаб. 2: завершений план у звіті та фільтрація журналу")]
    public void AuditAndReport()
    {
        var s = new Scenario();
        s.At("Завершений");
        Assert.Equal(0, s.Dispatcher.ActivePlanCount);
        var generator = new ReportGenerator([s.Plan]);
        var row = Assert.Single(generator.Generate(new ReportParameters(s.Plan.DeliveryDate, s.Plan.DeliveryDate)).Rows);
        Assert.Equal(1, row.Progress);
        Assert.Equal(1, row.Routes);
        Assert.Single(generator.GetAvailableTemplates());
        s.Company.Log(s.Dispatcher, "Переглянуто план", "RoutingPlan", s.Plan.PlanId, "127.0.0.1");
        var entry = Assert.Single(s.Company.GetAuditLog(new AuditFilter(UserRole.Dispatcher, "RoutingPlan")));
        Assert.Contains("Переглянуто план", entry.FormatForDisplay());
        Assert.Empty(s.Company.GetAuditLog(new AuditFilter(UserRole.Driver)));
    }

    [Fact(DisplayName = "Лаб. 2: геокодер, матриця відстаней і навігаційний адаптер")]
    public void MapServiceContracts()
    {
        var s = new Scenario();
        using var client = new HttpClient(new MapResponses());
        var url = new Uri("https://maps.example.test/");
        var geo = new ExternalGeocodingAdapter(client, url, 1000);
        var point = Assert.Single(geo.Geocode("Депо"));
        Assert.True(point.IsValid());
        Assert.Equal("Депо", geo.ReverseGeocode(point));
        Assert.True(point.DistanceTo(s.Points[1]) > 0);
        var routing = new ExternalRoutingAdapter(client, url, 1000);
        var matrix = routing.GetDistanceMatrix([point, s.Points[1]]);
        Assert.Equal(2, matrix.GetSize());
        Assert.Equal(1.5, matrix.GetDistance(0, 1));
        Assert.Equal(2, routing.EstimateTravelTime(point, s.Points[1]));
        var opened = new List<Uri>();
        var nav = new NavigationAppAdapter("geo", "тест", "карта", (_, _, uri) => opened.Add(uri));
        nav.OpenInNavigator(point);
        nav.BuildRoute([point, s.Points[1]]);
        Assert.Equal("geo:50,28", opened[0].OriginalString);
        Assert.Contains(";", opened[1].OriginalString);
    }

    [Fact(DisplayName = "Лаб. 2: зміни через RouteStop дотримуються переходів Route")]
    public void StopOperationsUseRouteGuards()
    {
        var s = new Scenario(2);
        var r = s.Draft();
        var b = r.Stops[1];
        b.UpdateSequence(1);
        Assert.Same(b, r.Stops[0]);
        Assert.Equal("geo:50.2,28", b.ExportToNavigator());
        r.Assign(s.Driver, s.Vehicle);
        Assert.Empty(s.Optimizer.ValidateConstraints(r));
        Assert.Throws<TransitionRejectedException>(() => b.UpdateSequence(2));
        r.Start();
        r.DepartDepot();
        b.MarkArrived(s.Departure.AddMinutes(10));
        var failed = new DeliveryResult();
        failed.RecordFailure("Одержувач відсутній", "proof.jpg");
        b.RecordResult(failed);
        Assert.Equal(StopStatus.Failed, b.Status);
        Assert.Equal(OrderStatus.Failed, b.Order.Status);
        Assert.Equal(ExecutionPhase.InTransit, r.ExecutionPhase);
        Assert.Throws<InvalidOperationException>(() => failed.RecordSuccess(s.Departure));
    }

    private sealed class MapResponses : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var json = request.RequestUri!.AbsolutePath switch
            {
                "/search" => """[{"lat":"50","lon":"28","display_name":"Депо"}]""",
                "/reverse" => """{"display_name":"Депо"}""",
                _ => """{"code":"Ok","distances":[[0,1500],[1500,0]],"durations":[[0,75],[75,0]]}"""
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("mapz-lab11-");
        public string Path => directory.FullName;
        public void Dispose() => directory.Delete(true);
    }
}
