using DeliveryPlanning;

namespace RouteOptimizer.Api;

// Невеликий локальний довідник. За відсутності збігу потрібне ручне уточнення.
public sealed class AddressBook : IGeocodingService
{
    private static readonly Coordinate[] Places = [
        new(50.479,30.533,"Київ, вул. Електриків, 12"),
        new(50.477,30.531,"Київ, вул. Електриків, 8"),
        new(50.447,30.523,"Київ, Хрещатик, 22"),
        new(50.442,30.520,"Київ, Хрещатик, 78"),
        new(50.4501,30.5234,"Київ, майдан Незалежності, 1"),
        new(50.454,30.512,"Київ, вул. Володимирська, 24"),
        new(50.441,30.511,"Київ, вул. Володимирська, 60"),
        new(50.465,30.515,"Київ, Контрактова площа, 1"),
        new(50.447,30.486,"Київ, Берестейський проспект, 5А"),
        new(50.254,28.658,"Житомир, майдан Соборний, 1"),
        new(50.255,28.664,"Житомир, вул. Київська, 12")
    ];
    public IReadOnlyList<Coordinate> Geocode(string address)
    {
        var words = address.Split([' ',',','.'],StringSplitOptions.RemoveEmptyEntries);
        return Places.Where(p=>words.All(w=>p.NormalizedAddress.Contains(w,StringComparison.OrdinalIgnoreCase))).ToArray();
    }
    public string ReverseGeocode(Coordinate coordinate)
    {
        var nearest = Places.MinBy(p=>p.DistanceTo(coordinate))!;
        return nearest.DistanceTo(coordinate)<=0.15 ? nearest.NormalizedAddress : "";
    }
}

public static class Addresses
{
    public static IGeocodingService Create(IConfiguration config)
    {
        IGeocodingService service = new AddressBook();
        if (config["GeocoderUrl"] is { Length: >0 } url)
            service = new ExternalGeocodingAdapter(new HttpClient(),new Uri(url.TrimEnd('/')+"/"),3000);
        return service;
    }

    public static void MapAddresses(this WebApplication app)
    {
        app.MapPost("/addresses", (SearchAddress query, IGeocodingService service) =>
        {
            try
            {
                if (query.Point is { } point && point.IsValid())
                    return Results.Ok(new { address=service.ReverseGeocode(point) });
                if (query.Text?.Trim().Length is >=2 and <=250)
                    return Results.Ok(service.Geocode(query.Text.Trim()).Take(10));
                return Results.BadRequest("Перевірте адресу або координати.");
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or
                System.Text.Json.JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
            {
                return Results.Json("Пошук недоступний. Уточніть точку вручну.",statusCode:503);
            }
        });
    }
}
public record SearchAddress(string? Text,Coordinate? Point);
