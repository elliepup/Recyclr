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

    private static readonly Dictionary<string, FileKind> ByLabel = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Picks a kind from the file extension; unknown types get a neutral badge.</summary>
    public static FileKind FromName(string name)
    {
        var dot = name.LastIndexOf('.');
        var ext = dot >= 0 && dot < name.Length - 1 ? name[(dot + 1)..].ToLowerInvariant() : "";
        return ext switch
        {
            "xlsx" => Excel,
            "xls" or "xlsm" or "xlsb" => Tinted(ext, Excel),
            "docx" => Word,
            "doc" or "docm" or "rtf" => Tinted(ext, Word),
            "pptx" => PowerPoint,
            "ppt" or "pptm" => Tinted(ext, PowerPoint),
            "pdf" => Pdf,
            "csv" => Csv,
            "png" => Image,
            "jpg" or "jpeg" or "gif" or "bmp" or "heic" or "webp" or "tif" or "tiff" or "svg" => Tinted(ext, Image),
            "msg" => Mail,
            "eml" => Tinted(ext, Mail),
            "" => Other("FILE"),
            _ => Other(ext),
        };
    }

    /// <summary>A neutral badge with a short label, e.g. "ZIP", "ITEM".</summary>
    public static FileKind Other(string label) => Tinted(label, Csv);

    private static FileKind Tinted(string label, FileKind like)
    {
        label = label.ToUpperInvariant();
        if (label.Length > 4) label = label[..4];
        lock (ByLabel)
        {
            if (!ByLabel.TryGetValue(label, out var kind))
                ByLabel[label] = kind = new FileKind(label, like.Background, like.Foreground);
            return kind;
        }
    }
}

public sealed class RecycleItem : ObservableObject
{
    /// <summary>SharePoint recycle bin item id (a GUID).</summary>
    public string Id { get; init; } = "";
    public required string Name { get; init; }
    public required string Location { get; init; }
    public required Person DeletedBy { get; init; }
    /// <summary>Empty for sample data and when SharePoint doesn't report it.</summary>
    public string DeletedByEmail { get; init; } = "";
    public required DateTime DeletedAt { get; init; }
    public required FileKind Kind { get; init; }
    public long SizeBytes { get; init; }
    public bool IsFolder { get; init; }
    /// <summary>Known for sample data only; SharePoint doesn't report it for recycled folders.</summary>
    public int? FolderItemCount { get; init; }
    public int Stage { get; init; } = 1;
    public bool ViaSync { get; init; }
    public bool IsFromEvent { get; set; }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    public bool IsFile => !IsFolder;
    public bool IsSecondStage => Stage == 2;
    public string? Subtitle => !IsFolder ? null
        : FolderItemCount is int n ? $"Folder · {n:N0} items" : "Folder";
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
    /// <summary>Replaceable so sample data can pin "now" to a fixed moment.</summary>
    public static Func<DateTime> Clock { get; set; } = () => DateTime.Now;
    public static DateTime Now => Clock();

    /// <summary>"1 item", "2 items", "1,234 items".</summary>
    public static string Count(int n, string singular, string? plural = null) =>
        $"{n:N0} {(n == 1 ? singular : plural ?? singular + "s")}";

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
        var now = Now;
        var days = (now.Date - t.Date).Days;
        if (days == 0) return $"Today, {t:h:mm tt}";
        if (days == 1) return $"Yesterday, {t:h:mm tt}";
        if (days < 7) return $"{t:dddd}, {t:h:mm tt}";
        return t.Year == now.Year ? t.ToString("MMM d") : t.ToString("MMM d, yyyy");
    }
}
