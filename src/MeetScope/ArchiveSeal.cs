using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace MeetScope;

/// <summary>
/// Marks a meeting ZIP as created by MeetScope (like Java's ZipOutputStream comment / setExtra):
/// the archive comment holds "MeetScope-Archive/1 &lt;signature&gt;", an HMAC of data/session.json.
/// </summary>
static class ArchiveSeal
{
    const string Marker = "MeetScope-Archive/1 ";
    const string SessionEntry = "data/session.json";
    static readonly byte[] Key = SHA256.HashData(Encoding.UTF8.GetBytes("Quadrafort.MeetScope.archive-seal.v1"));

    public static string Create(byte[] sessionJson) => Marker + Sign(sessionJson);

    static string Sign(byte[] data) => Convert.ToBase64String(HMACSHA256.HashData(Key, data));

    /// <summary>Checks the file is a readable ZIP made by MeetScope and not altered. Returns null when OK, else the reason.</summary>
    public static string? Validate(string path)
    {
        if (!File.Exists(path)) return "The file does not exist.";
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var comment = (zip.Comment ?? "").Split('\n')[0].TrimEnd('\r');
            if (!comment.StartsWith(Marker, StringComparison.Ordinal))
                return "This ZIP was not created by MeetScope.";
            var entry = zip.GetEntry(SessionEntry);
            if (entry == null) return "The MeetScope archive is incomplete (session details missing).";
            using var s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            var expected = comment[Marker.Length..].Trim();
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Sign(ms.ToArray())), Encoding.ASCII.GetBytes(expected)))
                return "The MeetScope archive has been modified or is damaged.";
            if (zip.GetEntry("audio/mic.m4a") == null && zip.GetEntry("audio/speaker.m4a") == null
                && !zip.Entries.Any(e => e.FullName.StartsWith("screenshots/", StringComparison.Ordinal)))
                return "The archive has no audio or screenshots to rebuild from.";
            return null;
        }
        catch (InvalidDataException) { return "This is not a valid ZIP file."; }
        catch (IOException ex) { return $"The file cannot be read: {ex.Message}"; }
        catch (UnauthorizedAccessException) { return "Access to the file was denied."; }
    }
}
