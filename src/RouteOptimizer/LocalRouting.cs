namespace DeliveryPlanning;

/// <summary>UC15. Оцінка за геодезичною відстанню та середньою швидкістю.</summary>
public sealed class LocalRouting(double speedKmh = 30) : IRoutingService
{
    public int EstimateTravelTime(Coordinate from,Coordinate to) =>
        checked((int)Math.Ceiling(from.DistanceTo(to)*60/speedKmh));

    public DistanceMatrix GetDistanceMatrix(IReadOnlyList<Coordinate> coordinates)
    {
        int n=coordinates.Count;
        var distances=new double[n,n];
        var minutes=new int[n,n];
        for (int i=0;i<n;i++)
        for (int j=i+1;j<n;j++)
        {
            distances[i,j]=distances[j,i]=coordinates[i].DistanceTo(coordinates[j]);
            minutes[i,j]=minutes[j,i]=EstimateTravelTime(coordinates[i],coordinates[j]);
        }
        return new DistanceMatrix(coordinates,distances,minutes);
    }
}
