using PdfSharp.Fonts;

namespace MeetScope;

/// <summary>Maps the few fonts the report uses to files in C:\Windows\Fonts.</summary>
sealed class WindowsFontResolver : IFontResolver
{
    static readonly string Dir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);

    static readonly Dictionary<string, string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        ["segoe ui"] = "segoeui.ttf",
        ["segoe ui|b"] = "segoeuib.ttf",
        ["segoe ui|i"] = "segoeuii.ttf",
        ["segoe ui|bi"] = "segoeuiz.ttf",
        ["segoe ui symbol"] = "seguisym.ttf",
        ["nirmala ui"] = "Nirmala.ttc",
    };

    public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
    {
        var key = familyName.ToLowerInvariant();
        var style = (bold ? "b" : "") + (italic ? "i" : "");
        if (style.Length > 0 && Files.ContainsKey($"{key}|{style}")) return new FontResolverInfo($"{key}|{style}");
        if (Files.ContainsKey(key)) return new FontResolverInfo(key, bold, italic);
        return new FontResolverInfo(style.Length > 0 && Files.ContainsKey($"segoe ui|{style}") ? $"segoe ui|{style}" : "segoe ui");
    }

    public byte[]? GetFont(string faceName) =>
        Files.TryGetValue(faceName, out var file) ? File.ReadAllBytes(Path.Combine(Dir, file)) : null;
}
