using Recyclr.Models;
using Recyclr.Services;
using static Recyclr.Tests.TestData;

namespace Recyclr.Tests;

public class DeletionEventDetectorTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0);

    private static IEnumerable<RecycleItem> Burst(int count, DateTime start, TimeSpan spacing, Person? by = null,
                                                  string location = "/Shared Documents/Q4 Close") =>
        Enumerable.Range(0, count).Select(i => Item($"f{i}.txt", location, by, start + spacing * i));

    [Fact]
    public void Finds_a_burst_of_100_items_by_one_person()
    {
        var start = Now.AddHours(-2);
        var e = DeletionEventDetector.Detect(Burst(100, start, TimeSpan.FromSeconds(30)), Now);

        Assert.NotNull(e);
        Assert.Equal(100, e.Items.Count);
        Assert.Same(Jamie, e.Person);
        Assert.Equal(start, e.Start);
        Assert.Equal(start.AddSeconds(30 * 99), e.End);
        Assert.Equal("Q4 Close", e.FolderName);
    }

    [Fact]
    public void Finds_every_burst_newest_first_and_the_largest_for_the_banner()
    {
        var items = Burst(100, Now.AddHours(-6), TimeSpan.FromSeconds(10))                    // Jamie, early
            .Concat(Burst(300, Now.AddHours(-4), TimeSpan.FromSeconds(10), Priya, "/Shared Documents/HR"))
            .Concat(Burst(150, Now.AddHours(-1), TimeSpan.FromSeconds(10)))                     // Jamie again
            .ToList();

        var all = DeletionEventDetector.DetectAll(items, Now);

        Assert.Equal([150, 300, 100], all.Select(e => e.Items.Count));
        Assert.Equal(300, DeletionEventDetector.Detect(items, Now)?.Items.Count);
    }

    [Fact]
    public void Ignores_a_burst_of_99()
    {
        Assert.Null(DeletionEventDetector.Detect(Burst(99, Now.AddHours(-2), TimeSpan.FromSeconds(30)), Now));
    }

    [Fact]
    public void A_gap_of_exactly_three_minutes_keeps_the_burst_together()
    {
        var items = Burst(100, Now.AddHours(-5), TimeSpan.FromMinutes(3));
        Assert.Equal(100, DeletionEventDetector.Detect(items, Now)?.Items.Count);
    }

    [Fact]
    public void A_longer_gap_splits_bursts_and_the_larger_one_wins()
    {
        var first = Burst(120, Now.AddHours(-5), TimeSpan.FromSeconds(10)).ToList();
        var second = Burst(150, first[^1].DeletedAt.AddMinutes(3).AddSeconds(1), TimeSpan.FromSeconds(10));

        var e = DeletionEventDetector.Detect(first.Concat(second), Now);

        Assert.Equal(150, e?.Items.Count);
    }

    [Fact]
    public void Ignores_bursts_older_than_the_lookback()
    {
        var items = Burst(200, Now - DetectorOptions.Default.Lookback - TimeSpan.FromHours(1), TimeSpan.FromSeconds(5));
        Assert.Null(DeletionEventDetector.Detect(items, Now));
    }

    [Fact]
    public void Does_not_merge_different_people()
    {
        var start = Now.AddHours(-1);
        var items = Burst(60, start, TimeSpan.FromSeconds(10), Jamie)
            .Concat(Burst(60, start.AddSeconds(5), TimeSpan.FromSeconds(10), Priya));

        Assert.Null(DeletionEventDetector.Detect(items, Now));
    }

    [Fact]
    public void Thresholds_can_be_changed()
    {
        var items = Burst(30, Now.AddDays(-20), TimeSpan.FromMinutes(8)).ToList();
        Assert.Null(DeletionEventDetector.Detect(items, Now));

        var loose = new DetectorOptions(MinItems: 30, MaxGapMinutes: 10, LookbackDays: 30);
        Assert.Equal(30, DeletionEventDetector.Detect(items, Now, loose)?.Items.Count);
    }

    [Fact]
    public void Folder_name_is_the_deepest_folder_shared_by_every_item()
    {
        var start = Now.AddHours(-1);
        var items = Burst(50, start, TimeSpan.FromSeconds(1), location: "/Shared Documents/Q4 Close/Accruals")
            .Concat(Burst(50, start.AddSeconds(50), TimeSpan.FromSeconds(1), location: "/Shared Documents/Q4 Close/Tax"))
            // A deleted folder counts as being inside itself.
            .Append(Item("Q4 Close", "/Shared Documents", at: start.AddSeconds(100), folder: true));

        Assert.Equal("Q4 Close", DeletionEventDetector.Detect(items, Now)?.FolderName);
    }

    [Fact]
    public void Folder_name_falls_back_when_nothing_is_shared()
    {
        var start = Now.AddHours(-1);
        var items = Burst(50, start, TimeSpan.FromSeconds(1), location: "/Shared Documents")
            .Concat(Burst(50, start.AddSeconds(50), TimeSpan.FromSeconds(1), location: "/Site Assets"));

        Assert.Equal("the site", DeletionEventDetector.Detect(items, Now)?.FolderName);
    }
}
