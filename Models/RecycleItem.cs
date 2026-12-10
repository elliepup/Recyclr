using System.Windows.Media;
using Recyclr.Infrastructure;

namespace Recyclr.Models;

public sealed record Person(string Name, string Initials, Brush AvatarBackground, Brush AvatarForeground);

public sealed record FileKind(string Label, Brush Background, Brush Foreground)
{
    public static readonly FileKind Excel = new("XLSX", Palette.B("#E6F4EC"), Palette.B("#1D7044"));
    public static readonly FileKind Word = new("DOCX", Palette.B("#E8EFFC"), Palette.B("#2459C4"));
    public static readonly FileKind PowerPoint = new("PPTX", Palette.B("#FCEDE5"), Palette.B("#BC4B1B"));
    public static readonly FileKind Pdf = new("PDF", Palette.B("#FCE9E8"), Palette.B("#BF2B2B"));
    public static readonly FileKind Csv = new("CSV", Palette.B("#EEF0F2"), Palette.B("#4B5563"));
    public static readonly FileKind Image = new("PNG", Palette.B("#F1EAFB"), Palette.B("#7442C8"));
    public static readonly FileKind Mail = new("MSG", Palette.B("#E6F2FA"), Palette.B("#0F6CBD"));
    public static readonly FileKind Folder = new("", Palette.B("#FCF1D8"), Palette.B("#B7791F"));
}

public sealed class RecycleItem : ObservableObject
{
    public required string Name { get; init; }
    public required string Location { get; init; }
    public required Person DeletedBy { get; init; }
    public required DateTime DeletedAt { get; init; }
    public required FileKind Kind { get; init; }
    public long SizeBytes { get; init; }
    public bool IsFolder { get; init; }
    public int FolderItemCount { get; init; }
    public int Stage { get; init; } = 1;
    public bool ViaSync { get; init; }
    public bool IsFromEvent { get; init; }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    public bool IsFile => !IsFolder;
    public bool IsSecondStage => Stage == 2;
    public string? Subtitle => IsFolder ? $"Folder · {FolderItemCount:N0} items" : null;
    public string SizeText => IsFolder ? "—" : Format.Bytes(SizeBytes);
    public string DeletedText => Format.Relative(DeletedAt);
    public string DeletedTooltip => DeletedAt.ToString("dddd, MMMM d, yyyy 'at' h:mm tt");
}

public static class Palette
{
    public static SolidColorBrush B(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}

public static class Format
{
    // Fixed "now" so the mock data reads consistently.
    public static readonly DateTime Now = new(2026, 12, 1, 9, 12, 0);

    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        if (i == 0) return $"{bytes} B";
        return v >= 100 ? $"{v:0} {units[i]}" : $"{v:0.#} {units[i]}";
    }

    public static string Relative(DateTime t)
    {
        var days = (Now.Date - t.Date).Days;
        if (days == 0) return $"Today, {t:h:mm tt}";
        if (days == 1) return $"Yesterday, {t:h:mm tt}";
        if (days < 7) return $"{t:dddd}, {t:h:mm tt}";
        return t.Year == Now.Year ? t.ToString("MMM d") : t.ToString("MMM d, yyyy");
    }
}
