using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MeetScope;

/// <summary>
/// Saves a recorded meeting into its own folder under the output folder, e.g.
/// <c>Meetings\2026-11-30_173923\Afternoon_meeting-Mon_30_Nov_2026_14-05.pdf / .zip</c>.
/// "Build now" makes the transcript and PDF; "Later" only packs the recording into a sealed ZIP,
/// which (Re)Build turns into minutes afterwards.
/// </summary>
static class MeetingJob
{
    public static readonly string WorkRoot = Path.Combine(Log.AppLogDir, "work");

    /// <summary>After Stop: pack the work folder into the meeting folder, building the minutes if asked. Returns the PDF (or ZIP) path.</summary>
    public static string Save(AppConfig cfg, string work, bool build, Action<string> progress)
    {
        var info = ReadInfo(work) ?? throw new InvalidDataException("Recording details (session.json) are missing.");
        var outDir = UniqueFolder(info.OutputFolder.Length > 0 ? info.OutputFolder : cfg.OutputFolder,
                                  info.Start.LocalDateTime.ToString("yyyy-MM-dd_HHmmss"));
        var name = FileName(info.Title);
        if (build) new SessionProcessor(cfg, work, progress, name + ".pdf").Run();
        else EncodeAudio(cfg, work, progress);
        return Package(work, outDir, name, progress);
    }

    /// <summary>(Re)Build from a MeetScope ZIP: builds the minutes and replaces the PDF and ZIP in the same folder.</summary>
    public static string BuildZip(AppConfig cfg, string zip, Action<string> progress)
    {
        var outDir = Path.GetDirectoryName(Path.GetFullPath(zip))!;
        var name = Path.GetFileNameWithoutExtension(zip);
        var work = NewWork("build");
        progress("unpacking");
        ZipFile.ExtractToDirectory(zip, work);
        new SessionProcessor(cfg, work, progress, name + ".pdf").Run();
        return Package(work, outDir, name, progress);
    }

    /// <summary>(Re)Build from a folder: a meeting folder holding a MeetScope ZIP, or an unsaved recording folder.</summary>
    public static string BuildFolder(AppConfig cfg, string folder, Action<string> progress)
    {
        if (ReadInfo(folder) != null)
        {
            // unsaved recording (e.g. after a crash): work on a copy unless it already is a work folder
            var work = folder;
            if (!IsUnder(folder, WorkRoot))
            {
                work = NewWork("build");
                progress("copying recording");
                CopyDir(folder, work);
            }
            return Save(cfg, work, build: true, progress);
        }
        var zip = FindZip(folder) ?? throw new FileNotFoundException("No MeetScope meeting was found in this folder.");
        return BuildZip(cfg, zip, progress);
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

    static void EncodeAudio(AppConfig cfg, string work, Action<string> progress)
    {
        progress("encoding audio");
        var dir = Path.Combine(work, "audio");
        if (!Directory.Exists(dir)) return;
        foreach (var wav in Directory.GetFiles(dir, "*.wav"))
        {
            if (new FileInfo(wav).Length <= 1024) { File.Delete(wav); continue; }
            var m4a = AudioTools.EncodeAac(wav, cfg.Audio.AacBitrate);
            if (m4a != null && !cfg.Audio.KeepWav) try { File.Delete(wav); } catch { }
            if (File.Exists(wav)) AudioMeta.Stamp(wav);
        }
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
            if (File.Exists(session)) archive.Comment = ArchiveSeal.Create(File.ReadAllBytes(session))
                + $"\nAuthor: {AppInfo.Author}\nSource: {AppInfo.Source}\nWebsite: {AppInfo.Website}";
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
        Log.Write($"Saved {(File.Exists(pdf) ? pdf + " and " : "")}{zip}");
        return File.Exists(pdf) ? pdf : zip;
    }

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
    static string UniqueFolder(string root, string stamp)
    {
        var dir = Path.Combine(root, stamp);
        for (int n = 2; Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any(); n++)
            dir = Path.Combine(root, $"{stamp}_{n}");
        return dir;
    }

    static string NewWork(string prefix)
    {
        var dir = Path.Combine(WorkRoot, $"{prefix}_{DateTime.Now:yyyyMMdd_HHmmss_fff}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    static void CopyDir(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var dst = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(file, dst, overwrite: true);
        }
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
            // anything else (commas, brackets, quotes...) is dropped
        }
        var s = Regex.Replace(sb.ToString(), "_*-[-_]*", "-");
        s = Regex.Replace(s, "_{2,}", "_").Trim('_', '-');
        if (s.Length > 80) s = s[..80].Trim('_', '-');
        return s.Length == 0 ? "Meeting_" + DateTime.Now.ToString("yyyy-MM-dd_HHmm") : s;
    }
}
