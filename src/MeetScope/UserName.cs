using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace MeetScope;

/// <summary>First name of the signed-in Windows user, used instead of "Me" in transcripts.</summary>
static class UserName
{
    [DllImport("secur32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetUserNameEx(int format, StringBuilder name, ref uint size);
    const int NameDisplay = 3;

    static string? _first;

    public static string First()
    {
        if (_first != null) return _first;
        string? full = null;
        try
        {
            uint size = 256;
            var sb = new StringBuilder((int)size);
            if (GetUserNameEx(NameDisplay, sb, ref size)) full = sb.ToString();
        }
        catch { }
        string first = "";
        if (!string.IsNullOrWhiteSpace(full))
        {
            // "Aniruddha DuttaChowdhury" or "DuttaChowdhury, Aniruddha"
            var parts = full.Contains(',') ? full.Split(',').Reverse() : full.Split(' ');
            first = parts.Select(p => p.Trim()).FirstOrDefault(p => p.Length > 0) ?? "";
        }
        if (first.Length == 0)
        {
            // account name such as "AniruddhaDuttaChowdh" or "aniruddha.dc": take the first word
            var m = Regex.Match(Environment.UserName, @"^[A-Z]?[a-z]+");
            first = m.Success ? char.ToUpper(m.Value[0]) + m.Value[1..] : Environment.UserName;
        }
        return _first = first;
    }

    /// <summary>The configured name, or the Windows first name when it is empty or the old default "Me".</summary>
    public static string Resolve(string configured) =>
        string.IsNullOrWhiteSpace(configured) || configured.Equals("Me", StringComparison.OrdinalIgnoreCase) ? First() : configured;
}
