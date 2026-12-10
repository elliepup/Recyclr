namespace Recyclr.Models;

/// <summary>Builds <see cref="Person"/> avatars for real users: initials and a stable tint per person.</summary>
public static class People
{
    private static readonly (string Bg, string Fg)[] Tones =
    [
        ("#E2E9FD", "#2F4FB3"),
        ("#F3E6F6", "#874196"),
        ("#E3F2EA", "#23704A"),
        ("#FCEBDF", "#A94F14"),
        ("#E5EEF3", "#2D6177"),
        ("#F6E8E8", "#9B3434"),
        ("#E9E3DA", "#6B5A43"),
    ];

    private static readonly Dictionary<string, Person> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One instance per person, so items can be grouped by reference.</summary>
    public static Person Get(string? name, string? email)
    {
        var display = string.IsNullOrWhiteSpace(name) ? (string.IsNullOrWhiteSpace(email) ? "Unknown" : email!) : name!;
        var key = string.IsNullOrWhiteSpace(email) ? display : email!;
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var person)) return person;
            var (bg, fg) = Tones[StableHash(key) % (uint)Tones.Length];
            return Cache[key] = new Person(display, Initials(display), Palette.B(bg), Palette.B(fg));
        }
    }

    public static string Initials(string name)
    {
        var local = name.Contains(' ') ? name : name.Split('@')[0]; // email: use the part before @
        var parts = local.Split([' ', '.', '_', '-'], StringSplitOptions.RemoveEmptyEntries)
                        .Where(p => char.IsLetterOrDigit(p[0])).ToArray();
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..1].ToUpperInvariant(),
            _ => (parts[0][..1] + parts[^1][..1]).ToUpperInvariant(),
        };
    }

    // string.GetHashCode is randomized per process; tints should not change between launches.
    private static uint StableHash(string s)
    {
        uint h = 2166136261;
        foreach (var c in s.ToLowerInvariant()) h = (h ^ c) * 16777619;
        return h;
    }
}
