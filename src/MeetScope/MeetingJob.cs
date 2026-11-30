using System.IO.Compression;
using System.Text.Json;

namespace MeetScope;

/// <summary>
/// Processes a recorded meeting and packages it into the output folder as two files:
/// "&lt;name&gt;.pdf" (the report) and "&lt;name&gt;.zip" (meeting.json, screenshots, audio, transcript, data).
/// Input can be a work folder (after Stop) or an existing .zip (re-process: both files are replaced).
/// </summary>
static class MeetingJob
{
    public static readonly string WorkRoot = Path.Combine(Log.AppLogDir, "work");

    /// <summary>Returns the PDF path (or the folder, for an old unpackaged session folder).</summary>
    public static string Run(AppConfig cfg, string input, Action<string> progress)
    {
        if (File.Exists(input) && input.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return ReprocessZip(cfg, input, progress);

        var info = ReadInfo(input);
        bool packaged = info != null && info.OutputFolder.Length > 0 && IsUnder(input, WorkRoot);
        if (!packaged)
        {
            // older session folder: process in place
            new SessionProcessor(cfg, input, progress, "report.pdf").Run();
            return input;
        }
        var name = UniqueName(info!.OutputFolder, info.Name);
        new SessionProcessor(cfg, input, progress, name + ".pdf").Run();
        return Package(input, info.OutputFolder, name, progress);
    }

    /// <summary>Rebuild: re-transcribes a MeetScope ZIP and replaces its PDF and ZIP.</summary>
    public static string ReprocessZip(AppConfig cfg, string zip, Action<string> progress)
    {
        var outDir = Path.GetDirectoryName(Path.GetFullPath(zip))!;
        var name = Path.GetFileNameWithoutExtension(zip);
        var work = Path.Combine(WorkRoot, "reprocess_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        progress("unpacking");
        ZipFile.ExtractToDirectory(zip, work);
        new SessionProcessor(cfg, work, progress, name + ".pdf").Run();
        return Package(work, outDir, name, progress);
    }

    static string Package(string work, string outDir, string name, Action<string> progress)
    {
        progress("packing files");
        Directory.CreateDirectory(outDir);
        var pdf = Path.Combine(outDir, name + ".pdf");
        var zip = Path.Combine(outDir, name + ".zip");
        var report = Path.Combine(work, "report.pdf");

        var tmp = zip + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        using (var archive = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            var session = Path.Combine(work, "data", "session.json");
            if (File.Exists(session)) archive.Comment = ArchiveSeal.Create(File.ReadAllBytes(session));
            foreach (var file in Directory.EnumerateFiles(work, "*", SearchOption.AllDirectories))
            {
                if (string.Equals(file, report, StringComparison.OrdinalIgnoreCase)) continue;
                var rel = Path.GetRelativePath(work, file).Replace('\\', '/');
                var ext = Path.GetExtension(file).ToLowerInvariant();
                var level = ext is ".png" or ".jpg" or ".m4a" or ".mp3" ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                archive.CreateEntryFromFile(file, rel, level);
            }
        }
        File.Move(tmp, zip, overwrite: true);
        if (File.Exists(report)) File.Move(report, pdf, overwrite: true);

        Log.SetSession(null);
        try { Directory.Delete(work, recursive: true); }
        catch (Exception ex) { Log.Write($"Work folder not removed ({work}): {ex.Message}"); }
        Log.Write($"Saved {pdf} and {zip}");
        return File.Exists(pdf) ? pdf : zip;
    }

    /// <summary>The PDF next to a meeting ZIP, if it exists.</summary>
    public static string PdfFor(string zip) => Path.ChangeExtension(zip, ".pdf");

    /// <summary>True when the file can be replaced (not open in a viewer that locks it).</summary>
    public static bool IsWritable(string path)
    {
        if (!File.Exists(path)) return true;
        try { using var f = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>"name", or "name (2)" etc. when a PDF or ZIP with that name already exists.</summary>
    static string UniqueName(string dir, string name)
    {
        string candidate = name;
        for (int n = 2; File.Exists(Path.Combine(dir, candidate + ".pdf")) || File.Exists(Path.Combine(dir, candidate + ".zip")); n++)
            candidate = $"{name} ({n})";
        return candidate;
    }

    static SessionInfo? ReadInfo(string folder)
    {
        foreach (var p in new[] { Path.Combine(folder, "data", "session.json"), Path.Combine(folder, "session.json") })
            if (File.Exists(p))
                return JsonSerializer.Deserialize<SessionInfo>(File.ReadAllText(p), SessionInfo.Json);
        return null;
    }

    static bool IsUnder(string path, string root) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(root).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Title → safe file name ("17:42" becomes "17.42").</summary>
    public static string FileName(string title)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string(title.Replace(':', '.').Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (s.Length > 100) s = s[..100].TrimEnd();
        return s.Length == 0 ? "Meeting " + DateTime.Now.ToString("yyyy-MM-dd HH.mm") : s;
    }
}
