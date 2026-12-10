namespace Recyclr.Models;

/// <summary>Deterministic mock recycle bin: one mass-deletion event plus ~90 days of normal churn.</summary>
public static class SampleData
{
    public static readonly Person Jamie = new("Jamie Chen", "JC", Palette.B("#E2E9FD"), Palette.B("#2F4FB3"));
    public static readonly DateTime EventStart = new(2026, 11, 30, 14, 2, 0);
    public const string EventFolderName = "Q4 Close";

    private static readonly Person[] People =
    [
        Jamie,
        new("Priya Natarajan", "PN", Palette.B("#F3E6F6"), Palette.B("#874196")),
        new("Marcus Webb", "MW", Palette.B("#E3F2EA"), Palette.B("#23704A")),
        new("Sofia Alvarez", "SA", Palette.B("#FCEBDF"), Palette.B("#A94F14")),
        new("Dan O'Connor", "DO", Palette.B("#E5EEF3"), Palette.B("#2D6177")),
        new("Lena Fischer", "LF", Palette.B("#F6E8E8"), Palette.B("#9B3434")),
    ];

    private const string Root = "/Shared Documents";
    private static readonly string[] EventFolders =
    [
        $"{Root}/Q4 Close",
        $"{Root}/Q4 Close/Reconciliations",
        $"{Root}/Q4 Close/Accruals",
        $"{Root}/Q4 Close/Intercompany",
        $"{Root}/Q4 Close/Journal Entries",
        $"{Root}/Q4 Close/Fixed Assets",
        $"{Root}/Q4 Close/Support/Bank Statements",
    ];

    private static readonly string[] OtherFolders =
    [
        $"{Root}/Budget 2027",
        $"{Root}/Budget 2027/Department Submissions",
        $"{Root}/Audit/FY26",
        $"{Root}/Audit/FY26/PBC Requests",
        $"{Root}/Vendors/Contracts",
        $"{Root}/Board Decks",
        $"{Root}/Payroll/Archive",
        $"{Root}/Treasury/Cash Forecasts",
        $"{Root}/Tax/Sales Tax Filings",
    ];

    private static readonly string[] Entities =
        ["AP", "AR", "GL", "Intercompany", "Fixed Assets", "Prepaid", "Treasury", "Payroll", "Tax", "Capex", "Revenue", "Deferred Rev"];
    private static readonly string[] Docs =
        ["Reconciliation", "Accrual Schedule", "Variance Analysis", "Journal Entries", "Rollforward", "Detail", "Summary", "Forecast", "Aging Report", "Tie-out"];
    private static readonly string[] Periods =
        ["Nov 2026", "Oct 2026", "Sep 2026", "Q3 FY26", "Q4 FY26", "FY26", "Dec 2026"];
    private static readonly string[] Suffixes =
        ["", "", "", "", " v2", " v3", " (final)", " - reviewed", " - draft", " copy"];
    private static readonly string[] Banks = ["Chase", "SVB", "Wells Fargo", "BofA", "HSBC"];
    private static readonly string[] Subjects =
        ["Q4 close timeline", "Accrual question", "Audit PBC list", "Vendor W-9 request", "Intercompany true-up", "Payroll variance"];

    public static List<RecycleItem> Create()
    {
        var r = new Random(7);
        var items = new List<RecycleItem>(9700);

        // Mass deletion: a sync client wiping Q4 Close over ~8 minutes.
        const int eventTotal = 4213;
        for (int f = 1; f < EventFolders.Length; f++)
        {
            var path = EventFolders[f];
            var lastSlash = path.LastIndexOf('/');
            items.Add(new RecycleItem
            {
                Name = path[(lastSlash + 1)..],
                Location = path[..lastSlash],
                DeletedBy = Jamie,
                DeletedAt = EventStart.AddSeconds(r.Next(0, 30)),
                Kind = FileKind.Folder,
                IsFolder = true,
                FolderItemCount = r.Next(180, 900),
                ViaSync = true,
                IsFromEvent = true,
            });
        }
        while (items.Count < eventTotal)
        {
            var kind = PickKind(r);
            items.Add(new RecycleItem
            {
                Name = MakeName(r, kind),
                Location = EventFolders[r.Next(EventFolders.Length)],
                DeletedBy = Jamie,
                DeletedAt = EventStart.AddSeconds(r.Next(20, 7 * 60 + 40)),
                Kind = kind,
                SizeBytes = MakeSize(r, kind),
                ViaSync = true,
                IsFromEvent = true,
            });
        }

        // Normal day-to-day deletions over the retention window.
        const int otherTotal = 5399;
        for (int i = 0; i < otherTotal; i++)
        {
            var person = People[r.Next(People.Length)];
            var deletedAt = Format.Now
                .AddDays(-Math.Pow(r.NextDouble(), 1.4) * 88)
                .AddMinutes(-r.Next(0, 600));
            var ageDays = (Format.Now - deletedAt).TotalDays;
            bool isFolder = r.NextDouble() < 0.02;
            var kind = isFolder ? FileKind.Folder : PickKind(r);
            var folder = OtherFolders[r.Next(OtherFolders.Length)];
            items.Add(new RecycleItem
            {
                Name = isFolder ? $"{Pick(r, Entities)} {Pick(r, Periods)}" : MakeName(r, kind),
                Location = folder,
                DeletedBy = person,
                DeletedAt = deletedAt,
                Kind = kind,
                IsFolder = isFolder,
                FolderItemCount = isFolder ? r.Next(3, 120) : 0,
                SizeBytes = isFolder ? 0 : MakeSize(r, kind),
                Stage = ageDays > 30 && r.NextDouble() < 0.22 ? 2 : 1,
            });
        }

        items.Sort((a, b) => b.DeletedAt.CompareTo(a.DeletedAt));
        return items;
    }

    private static T Pick<T>(Random r, T[] arr) => arr[r.Next(arr.Length)];

    private static FileKind PickKind(Random r)
    {
        var x = r.NextDouble();
        return x switch
        {
            < 0.45 => FileKind.Excel,
            < 0.65 => FileKind.Pdf,
            < 0.80 => FileKind.Word,
            < 0.85 => FileKind.PowerPoint,
            < 0.93 => FileKind.Csv,
            < 0.97 => FileKind.Image,
            _ => FileKind.Mail,
        };
    }

    private static string MakeName(Random r, FileKind kind)
    {
        if (kind == FileKind.Excel)
            return $"{Pick(r, Entities)} {Pick(r, Docs)} {Pick(r, Periods)}{Pick(r, Suffixes)}.xlsx";
        if (kind == FileKind.Pdf)
            return r.Next(3) switch
            {
                0 => $"Bank Statement - {Pick(r, Banks)} {Pick(r, Periods)}.pdf",
                1 => $"INV-{r.Next(10000, 99999)}.pdf",
                _ => $"{Pick(r, Entities)} Support {Pick(r, Periods)}.pdf",
            };
        if (kind == FileKind.Word)
            return r.Next(2) == 0
                ? $"{Pick(r, Entities)} Memo {Pick(r, Periods)}{Pick(r, Suffixes)}.docx"
                : $"Close Checklist {Pick(r, Periods)}{Pick(r, Suffixes)}.docx";
        if (kind == FileKind.PowerPoint)
            return $"{(r.Next(2) == 0 ? "Board Deck" : $"{Pick(r, Entities)} Review")} {Pick(r, Periods)}{Pick(r, Suffixes)}.pptx";
        if (kind == FileKind.Csv)
            return $"{Pick(r, Entities).ToLowerInvariant().Replace(' ', '_')}_export_2026{r.Next(1, 12):00}{r.Next(1, 28):00}.csv";
        if (kind == FileKind.Image)
            return $"Screenshot 2026-{r.Next(9, 12):00}-{r.Next(1, 28):00} {r.Next(8, 18):00}{r.Next(0, 60):00}{r.Next(0, 60):00}.png";
        return $"RE {Pick(r, Subjects)}.msg";
    }

    private static long MakeSize(Random r, FileKind kind)
    {
        (long min, long max) = kind switch
        {
            _ when kind == FileKind.Excel => (38_000L, 4_200_000L),
            _ when kind == FileKind.Pdf => (90_000L, 12_000_000L),
            _ when kind == FileKind.Word => (24_000L, 1_800_000L),
            _ when kind == FileKind.PowerPoint => (1_600_000L, 42_000_000L),
            _ when kind == FileKind.Csv => (4_000L, 9_000_000L),
            _ when kind == FileKind.Image => (180_000L, 5_200_000L),
            _ => (30_000L, 2_400_000L),
        };
        return (long)(min + Math.Pow(r.NextDouble(), 2.2) * (max - min));
    }
}
