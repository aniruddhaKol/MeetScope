using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MeetScope;

/// <summary>What to build from a recording.</summary>
public sealed record BuildOptions(bool Summary, bool Video)
{
    public bool Any => Summary || Video;
}

/// <summary>
/// A meeting lives in its own folder under the output folder, e.g. <c>Meetings\2026-11-30_173923\</c>.
/// Recording writes straight into it (screenshots\, audio\, data\), so nothing is lost on a crash.
/// Building then adds, in the same folder:
/// <list type="bullet">
/// <item>Summary: <c>&lt;name&gt;.pdf</c> and <c>&lt;name&gt;.zip</c> (the raw files move into the ZIP)</item>
/// <item>Video: <c>&lt;name&gt;.mp4</c> made from the screenshots, their times and the audio</item>
/// </list>
/// </summary>
static class MeetingJob
{
    static readonly string[] RawDirs = ["audio", "screenshots", "transcript", "data"];
    const string BuildDir = "_build";

    /// <summary>Build from a meeting folder that still holds the raw recording. Returns the PDF or MP4 path.</summary>
    public static string Build(AppConfig cfg, string folder, BuildOptions o, Action<string> progress)
    {
        var info = ReadInfo(folder) ?? throw new InvalidDataException("Recording details (data\\session.json) are missing.");
        return BuildCore(cfg, folder, folder, FileName(info.Title), o, progress);
    }

    /// <summary>Build from a MeetScope ZIP: unpacks next to it, builds, and replaces the outputs in the same folder.</summary>
    public static string BuildZip(AppConfig cfg, string zip, BuildOptions o, Action<string> progress)
    {
        var outDir = Path.GetDirectoryName(Path.GetFullPath(zip))!;
        var name = Path.GetFileNameWithoutExtension(zip);
        var src = Path.Combine(outDir, BuildDir);
        if (Directory.Exists(src)) Directory.Delete(src, recursive: true);
        progress("unpacking");
        ZipFile.ExtractToDirectory(zip, src);
        try { return BuildCore(cfg, src, outDir, name, o, progress); }
        finally
        {
            Log.SetSession(null);
            try { Directory.Delete(src, recursive: true); } catch (Exception ex) { Log.Write($"Could not remove {src}: {ex.Message}"); }
        }
    }

    /// <summary>(Re)Build from a folder: a raw recording (also after a crash) or a folder holding a MeetScope ZIP.</summary>
    public static string BuildFolder(AppConfig cfg, string folder, BuildOptions o, Action<string> progress)
    {
        if (ReadInfo(folder) != null) return Build(cfg, folder, o, progress);
        var zip = FindZip(folder) ?? throw new FileNotFoundException("No MeetScope meeting was found in this folder.");
        return BuildZip(cfg, zip, o, progress);
    }

    static string BuildCore(AppConfig cfg, string src, string outDir, string name, BuildOptions o, Action<string> progress)
    {
        if (!o.Any) throw new InvalidOperationException("Choose Summary, Video or both.");
        string? result = null;
        if (o.Summary) new SessionProcessor(cfg, src, progress, name + ".pdf").Run();
        if (o.Video)
        {
            Log.SetSession(Path.Combine(src, "data"));
            result = VideoMaker.Make(src, Path.Combine(outDir, name + ".mp4"), progress);
            Log.SetSession(null);
        }
        if (o.Summary) result = Package(src, outDir, name, progress);
        return result!;
    }

    /// <summary>Moves the raw files into &lt;name&gt;.zip and report.pdf to &lt;name&gt;.pdf.</summary>
    static string Package(string src, string outDir, string name, Action<string> progress)
    {
        progress("packing files");
        var pdf = Path.Combine(outDir, name + ".pdf");
        var zip = Path.Combine(outDir, name + ".zip");
        var report = Path.Combine(src, "report.pdf");
        var meetingJson = Path.Combine(src, "meeting.json");

        var tmp = zip + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        Log.SetSession(null);
        using (var archive = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            var session = Path.Combine(src, "data", "session.json");
            if (File.Exists(session))
                archive.Comment = ArchiveSeal.Create(File.ReadAllBytes(session))
                    + $"\nAuthor: {AppInfo.Author}\nSource: {AppInfo.Source}\nWebsite: {AppInfo.Website}";
            if (File.Exists(meetingJson)) archive.CreateEntryFromFile(meetingJson, "meeting.json", CompressionLevel.Optimal);
            foreach (var dir in RawDirs)
            {
                var d = Path.Combine(src, dir);
                if (!Directory.Exists(d)) continue;
                foreach (var file in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(src, file).Replace('\\', '/');
                    var ext = Path.GetExtension(file).ToLowerInvariant();
                    var level = ext is ".png" or ".jpg" or ".m4a" or ".mp3" ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                    archive.CreateEntryFromFile(file, rel, level);
                }
            }
        }
        File.Move(tmp, zip, overwrite: true);
        if (File.Exists(report)) File.Move(report, pdf, overwrite: true);

        // the raw files now live in the ZIP: the folder keeps only the outputs
        foreach (var dir in RawDirs)
            try { if (Directory.Exists(Path.Combine(src, dir))) Directory.Delete(Path.Combine(src, dir), recursive: true); }
            catch (Exception ex) { Log.Write($"Could not remove {dir}: {ex.Message}"); }
        try { if (File.Exists(meetingJson)) File.Delete(meetingJson); } catch { }

        Log.Write($"Saved {pdf} and {zip}");
        return File.Exists(pdf) ? pdf : zip;
    }

    /// <summary>What (Re)Build would use in a folder: "recording", a ZIP path, or null.</summary>
    public static string? Describe(string folder) =>
        ReadInfo(folder) != null ? "recording" : FindZip(folder);

    /// <summary>Newest MeetScope ZIP in the folder that passes validation.</summary>
    public static string? FindZip(string folder) =>
        Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*.zip").OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault(z => ArchiveSeal.Validate(z) == null)
            : null;

    /// <summary>The PDF next to a meeting ZIP.</summary>
    public static string PdfFor(string zip) => Path.ChangeExtension(zip, ".pdf");

    /// <summary>True when the file can be replaced (not open in a viewer that locks it).</summary>
    public static bool IsWritable(string path)
    {
        if (!File.Exists(path)) return true;
        try { using var f = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>"2026-11-30_173923", or "..._2" when that folder already has files.</summary>
    public static string UniqueFolder(string root, string stamp)
    {
        var dir = Path.Combine(root, stamp);
        for (int n = 2; Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any(); n++)
            dir = Path.Combine(root, $"{stamp}_{n}");
        return dir;
    }

    static SessionInfo? ReadInfo(string folder)
    {
        foreach (var p in new[] { Path.Combine(folder, "data", "session.json"), Path.Combine(folder, "session.json") })
            if (File.Exists(p))
                return JsonSerializer.Deserialize<SessionInfo>(File.ReadAllText(p), SessionInfo.Json);
        return null;
    }

    /// <summary>
    /// Title → file name without spaces or dots (the dot is only for the extension):
    /// "Afternoon meeting - Mon 30 Nov 2026, 14:05" → "Afternoon_meeting-Mon_30_Nov_2026_14-05".
    /// </summary>
    public static string FileName(string title)
    {
        var sb = new StringBuilder();
        foreach (var c in title.Trim())
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_') sb.Append(c);
            else if (c is ':' or '.' or '/' or '\\') sb.Append('-');
            else if (char.IsWhiteSpace(c)) sb.Append('_');
        }
        var s = Regex.Replace(sb.ToString(), "_*-[-_]*", "-");
        s = Regex.Replace(s, "_{2,}", "_").Trim('_', '-');
        if (s.Length > 80) s = s[..80].Trim('_', '-');
        return s.Length == 0 ? "Meeting_" + DateTime.Now.ToString("yyyy-MM-dd_HHmm") : s;
    }
}
