namespace DeliveryPlanning;

public enum UserStatus { Active, PendingActivation, Deactivated }
public enum UserRole { Admin, Dispatcher, Driver }
public enum VehicleStatus { Active, InRepair, Decommissioned }
public enum DepotStatus { Active, Inactive }
public enum OrderStatus { Unassigned, Assigned, InProgress, Delivered, Failed, Cancelled, NeedsGeocoding }
public enum PlanStatus { Draft, Optimized, Assigned, InProgress, Completed }
public enum RouteStatus { Draft, Assigned, InProgress, Suspended, Completed }
public enum ExecutionPhase { Loading, InTransit, AtStop, Returning }
public enum StopStatus { Pending, Completed, Failed, Skipped }

internal static class Identity
{
    private static int lastId;
    public static int Next() => Interlocked.Increment(ref lastId);
}

public interface IRoutingService
{
    DistanceMatrix GetDistanceMatrix(IReadOnlyList<Coordinate> coordinates);
    int EstimateTravelTime(Coordinate from, Coordinate to);
}

public interface IGeocodingService
{
    IReadOnlyList<Coordinate> Geocode(string address);
    string ReverseGeocode(Coordinate coordinate);
}

public interface INotificationService
{
    bool SendInvitation(string email, string activationLink);
    bool NotifyDriverAssignment(Driver driver, Route route);
    string GetDeliveryStatus(string notificationId);
}

public interface INavigationService
{
    void OpenInNavigator(Coordinate coordinate);
    void BuildRoute(IReadOnlyList<Coordinate> waypoints);
}

public interface IGeolocatable
{
    string GetAddress();
    Coordinate GeocodeAddress();
}
