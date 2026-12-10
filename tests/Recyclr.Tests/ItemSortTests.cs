using Recyclr.Models;
using Recyclr.ViewModels;
using static Recyclr.Tests.TestData;

namespace Recyclr.Tests;

public class ItemSortTests
{
    private static readonly DateTime T = new(2026, 12, 1, 9, 0, 0);

    private static string[] Sorted(IEnumerable<RecycleItem> items, SortColumn column, bool descending) =>
        [.. items.Order(new ItemSort(column, descending)).Select(i => i.Name)];

    [Fact]
    public void Names_sort_like_Explorer()
    {
        var items = new[] { Item("File 10.txt"), Item("file 2.txt"), Item("File 1.txt") };
        Assert.Equal(["File 1.txt", "file 2.txt", "File 10.txt"], Sorted(items, SortColumn.Name, false));
        Assert.Equal(["File 10.txt", "file 2.txt", "File 1.txt"], Sorted(items, SortColumn.Name, true));
    }

    [Fact]
    public void Sizes_and_dates_sort_by_value()
    {
        var items = new[] { Item("a", size: 300, at: T), Item("b", size: 10, at: T.AddHours(2)), Item("c", size: 2000, at: T.AddHours(1)) };
        Assert.Equal(["c", "a", "b"], Sorted(items, SortColumn.Size, true));
        Assert.Equal(["b", "c", "a"], Sorted(items, SortColumn.Deleted, true));
        Assert.Equal(["a", "c", "b"], Sorted(items, SortColumn.Deleted, false));
    }

    [Fact]
    public void People_sort_by_name()
    {
        var items = new[] { Item("x", by: Priya), Item("y", by: Jamie) };
        Assert.Equal(["y", "x"], Sorted(items, SortColumn.DeletedBy, false));
    }

    [Fact]
    public void Ties_fall_back_to_newest_first()
    {
        var items = new[] { Item("old", "/A", at: T), Item("new", "/A", at: T.AddDays(1)) };
        Assert.Equal(["new", "old"], Sorted(items, SortColumn.Location, false));
        Assert.Equal(["new", "old"], Sorted(items, SortColumn.Location, true));
    }

    [Theory]
    [InlineData(SortColumn.Name, false)]
    [InlineData(SortColumn.Location, false)]
    [InlineData(SortColumn.DeletedBy, false)]
    [InlineData(SortColumn.Deleted, true)]
    [InlineData(SortColumn.Size, true)]
    public void Each_column_starts_in_its_natural_direction(SortColumn column, bool descending) =>
        Assert.Equal(descending, ItemSort.DescendingByDefault(column));
}
