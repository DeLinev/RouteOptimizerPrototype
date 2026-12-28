using System.Globalization;
using System.Text.Json;

namespace DeliveryPlanning;

// HTTP-клієнт надає застосунок. Це дозволяє тестувати ті самі адаптери без зовнішніх запитів.
public abstract class MapAdapter(HttpClient client, Uri baseUrl, int timeoutMs, string? apiKey)
{
    public Uri BaseUrl { get; } = baseUrl;
    public int TimeoutMs { get; } = timeoutMs;
    protected string? ApiKey { get; } = apiKey;
    protected JsonDocument Read(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(BaseUrl, path));
        request.Headers.UserAgent.ParseAdd("RouteOptimizer-Lab11/1.0");
        if (ApiKey != null) request.Headers.Add("X-Api-Key", ApiKey);
        using var timeout = new CancellationTokenSource(TimeoutMs);
        using var response = client.SendAsync(request, timeout.Token).GetAwaiter().GetResult();
        response.EnsureSuccessStatusCode();
        using var stream = response.Content.ReadAsStream();
        return JsonDocument.Parse(stream);
    }
    protected static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}

public sealed class ExternalRoutingAdapter(HttpClient client, Uri baseUrl, int timeoutMs, string? apiKey = null)
    : MapAdapter(client, baseUrl, timeoutMs, apiKey), IRoutingService
{
    public DistanceMatrix GetDistanceMatrix(IReadOnlyList<Coordinate> coordinates)
    {
        var points = string.Join(";", coordinates.Select(p => $"{Number(p.Longitude)},{Number(p.Latitude)}"));
        using var json = Read($"table/v1/driving/{points}?annotations=distance,duration");
        var root = json.RootElement;
        if (root.GetProperty("code").GetString() != "Ok") throw new InvalidDataException("Сервіс не повернув матрицю.");
        var n = coordinates.Count;
        var distances = new double[n, n];
        var times = new int[n, n];
        for (var i = 0; i < n; i++)
        for (var j = 0; j < n; j++)
        {
            distances[i, j] = root.GetProperty("distances")[i][j].GetDouble() / 1000;
            times[i, j] = checked((int)Math.Ceiling(root.GetProperty("durations")[i][j].GetDouble() / 60));
        }
        return new DistanceMatrix(coordinates, distances, times);
    }
    public int EstimateTravelTime(Coordinate from, Coordinate to) => GetDistanceMatrix([from, to]).GetTravelTime(0, 1);
}

public sealed class ExternalGeocodingAdapter(HttpClient client, Uri baseUrl, int timeoutMs, string? apiKey = null)
    : MapAdapter(client, baseUrl, timeoutMs, apiKey), IGeocodingService
{
    public IReadOnlyList<Coordinate> Geocode(string address)
    {
        using var doc = Read($"search?format=jsonv2&q={Uri.EscapeDataString(address)}");
        return doc.RootElement.EnumerateArray().Select(p => new Coordinate(
            double.Parse(p.GetProperty("lat").GetString()!, CultureInfo.InvariantCulture),
            double.Parse(p.GetProperty("lon").GetString()!, CultureInfo.InvariantCulture),
            p.GetProperty("display_name").GetString()!)).ToArray();
    }
    public string ReverseGeocode(Coordinate coordinate)
    {
        using var doc = Read($"reverse?format=jsonv2&lat={Number(coordinate.Latitude)}&lon={Number(coordinate.Longitude)}");
        return doc.RootElement.GetProperty("display_name").GetString()!;
    }
}

// Транспорт повертає ідентифікатор прийнятого повідомлення та стан доставки за ним.
public interface IMessageTransport
{
    string? Send(string server, string sender, string? apiKey, string recipient, string message);
    string GetStatus(string notificationId);
}

public sealed class ExternalNotificationAdapter(IMessageTransport transport, string smtpServer,
    string senderEmail, string? apiKey = null) : INotificationService
{
    public string SmtpServer { get; } = smtpServer;
    public string SenderEmail { get; } = senderEmail;
    private string? ApiKey { get; } = apiKey;
    public bool SendInvitation(string email, string activationLink) =>
        transport.Send(SmtpServer, SenderEmail, ApiKey, email, $"Активуйте обліковий запис: {activationLink}") != null;
    public bool NotifyDriverAssignment(Driver driver, Route route) =>
        transport.Send(SmtpServer, SenderEmail, ApiKey, driver.Email, $"Вам призначено маршрут №{route.RouteId}.") != null;
    public string GetDeliveryStatus(string notificationId) => transport.GetStatus(notificationId);
}

public sealed class NavigationAppAdapter(string appScheme, string platform, string defaultApp,
    Action<string, string, Uri> launch) : INavigationService
{
    public string AppScheme { get; } = appScheme;
    public string Platform { get; } = platform;
    public string DefaultApp { get; } = defaultApp;
    public void OpenInNavigator(Coordinate coordinate) => BuildRoute([coordinate]);
    public void BuildRoute(IReadOnlyList<Coordinate> waypoints)
    {
        if (waypoints.Count == 0 || waypoints.Any(p => !p.IsValid())) throw new ArgumentException("Некоректні точки навігації.");
        var path = string.Join(";", waypoints.Select(p => FormattableString.Invariant($"{p.Latitude},{p.Longitude}")));
        launch(Platform, DefaultApp, new Uri($"{AppScheme}:{path}"));
    }
}
