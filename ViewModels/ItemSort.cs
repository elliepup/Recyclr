using System.Collections;
using System.Runtime.InteropServices;
using Recyclr.Models;

namespace Recyclr.ViewModels;

public enum SortColumn { Name, Location, DeletedBy, Deleted, Size }

/// <summary>
/// Orders the bin for a column header. Names and locations sort the way Explorer does
/// ("File 2" before "File 10"); ties fall back to newest deleted first, so the order is stable.
/// A comparer rather than SortDescriptions: those use reflection, slow over 10k+ items.
/// </summary>
public sealed class ItemSort(SortColumn column, bool descending) : IComparer, IComparer<RecycleItem>
{
    public SortColumn Column { get; } = column;
    public bool Descending { get; } = descending;

    /// <summary>Text reads A to Z first; dates and sizes newest and largest first.</summary>
    public static bool DescendingByDefault(SortColumn column) => column is SortColumn.Deleted or SortColumn.Size;

    public int Compare(object? x, object? y) => Compare(x as RecycleItem, y as RecycleItem);

    public int Compare(RecycleItem? a, RecycleItem? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a is null) return -1;
        if (b is null) return 1;

        int result = Column switch
        {
            SortColumn.Name => Natural(a.Name, b.Name),
            SortColumn.Location => Natural(a.Location, b.Location),
            SortColumn.DeletedBy => string.Compare(a.DeletedBy.Name, b.DeletedBy.Name, StringComparison.CurrentCultureIgnoreCase),
            SortColumn.Size => a.SizeBytes.CompareTo(b.SizeBytes),
            _ => a.DeletedAt.CompareTo(b.DeletedAt),
        };
        if (Descending) result = -result;
        if (result != 0) return result;

        result = b.DeletedAt.CompareTo(a.DeletedAt);
        return result != 0 ? result : string.CompareOrdinal(a.Id, b.Id);
    }

    private static int Natural(string a, string b) => StrCmpLogicalW(a ?? "", b ?? "");

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string x, string y);
}
