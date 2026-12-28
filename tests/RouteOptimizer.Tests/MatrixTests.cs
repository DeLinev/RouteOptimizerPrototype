using DeliveryPlanning;
using Xunit;

namespace Lab11.Tests;

public sealed class MatrixTests
{
    // У Markdown перший стовпчик містить команду, другий — псевдостан «До створення».
    public static IEnumerable<object[]> HiddenPaths()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "models", "lab10_matrix_and_scenarios.md");
        var rows = File.ReadLines(path).SkipWhile(s => !s.StartsWith("| Подія")).TakeWhile(s => s.StartsWith('|'))
            .Select(row => row.Trim('|').Split('|', StringSplitOptions.TrimEntries)).ToList();
        var headers = rows[0];
        foreach (var row in rows.Skip(2))
        {
            var operation = row[0].Trim('`').Split('(')[0];
            for (var i = 2; i < headers.Length; i++)
                if (row[i] is "-" or "—") yield return [headers[i], operation];
        }
    }

    [Fact(DisplayName = "Матриця містить 90 різних прихованих шляхів")]
    public void EveryHiddenCellOccursOnce()
    {
        var pairs = HiddenPaths().Select(p => (p[0], p[1])).ToList();
        Assert.Equal(90, pairs.Count);
        Assert.Equal(90, pairs.Distinct().Count());
        Assert.Equal(8, pairs.Select(p => p.Item1).Distinct().Count());
    }

    [Theory(DisplayName = "Прихований шлях зберігає всі дані маршруту")]
    [MemberData(nameof(HiddenPaths))]
    public void RejectHiddenPath(string state, string operation)
    {
        var s = new Scenario();
        var route = s.At(state);
        var extra = new RouteStop(s.AddOrder(2));
        var first = route.Stops[0];
        var result = s.Success();
        Action command = operation switch
        {
            "addStop" => () => route.AddStop(extra),
            "removeStop" => () => route.RemoveStop(first),
            "reorderStops" => () => route.ReorderStops([first.StopId]),
            "assign" => () => route.Assign(s.Driver, s.Vehicle),
            "unassign" => route.Unassign,
            "start" => route.Start,
            "departDepot" => route.DepartDepot,
            "arriveAtStop" => route.ArriveAtStop,
            "recordStopResult" => () => route.RecordStopResult(result),
            "suspend" => route.Suspend,
            "resume" => route.Resume,
            "complete" => route.Complete,
            "discard" => route.Discard,
            _ => throw new InvalidDataException(operation)
        };
        object Snapshot() => (route.Status, route.ExecutionPhase, route.Driver, route.Vehicle, route.CurrentStopIndex,
            route.SuspendedAt, s.Mail.Sent.Count, s.Plan.Status, route.PlannedEndTime, first.EstimatedArrivalTime,
            first.ActualArrivalTime, first.Status, first.Order.Status, first.Result);
        var before = Snapshot();
        Assert.Throws<TransitionRejectedException>(command);
        Assert.Equal(before, Snapshot());
        Assert.Same(first, Assert.Single(route.Stops));
        Assert.Same(route, Assert.Single(s.Plan.Routes));
        Assert.Null(extra.Owner);
        Assert.Null(result.Owner);
    }
}
