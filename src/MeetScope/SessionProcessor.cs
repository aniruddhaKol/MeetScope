using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MeetScope;

/// <summary>
/// After Stop (or with --process): OCR, transcript, audio encoding, meeting.json timeline, transcript files and report.pdf.
/// Safe to run again on the same folder.
/// </summary>
sealed class SessionProcessor(AppConfig cfg, string folder, Action<string> progress, string reportName)
{
    string DataDir => Path.Combine(folder, "data");
    string TranscriptDir => Path.Combine(folder, "transcript");

    /// <summary>Session files live in data/; older sessions kept them in the root.</summary>
    string DataFile(string name)
    {
        var p = Path.Combine(DataDir, name);
        return File.Exists(p) || !File.Exists(Path.Combine(folder, name)) ? p : Path.Combine(folder, name);
    }

    public void Run()
    {
        Directory.CreateDirectory(DataDir);
        Log.SetSession(DataDir);
        try { RunCore(); }
        finally { Log.SetSession(null); }
    }

    void RunCore()
    {
        var info = JsonSerializer.Deserialize<SessionInfo>(File.ReadAllText(DataFile("session.json")), SessionInfo.Json)
                   ?? throw new InvalidDataException("session.json is empty");
        var shots = LoadShots();
        info.YourName = UserName.Resolve(info.YourName); // older recordings said "Me"
        if (info.DurationSec <= 0) info.DurationSec = Math.Max(shots.LastOrDefault()?.T ?? 0, AudioDuration());

        // screenshot ids + the time each stayed on screen
        for (int i = 0; i < shots.Count; i++)
        {
            shots[i].Id = $"img{i + 1}";
            shots[i].Until = i + 1 < shots.Count ? shots[i + 1].T : Math.Round(info.DurationSec, 2);
        }

        if (cfg.Report.Ocr)
            for (int i = 0; i < shots.Count; i++)
            {
                progress($"reading text {i + 1}/{shots.Count}");
                shots[i].OcrText = OcrReader.Read(Path.Combine(folder, shots[i].File));
            }

        var segments = new List<Segment>();
        string? sttModel = null;
        var audioDir = Path.Combine(folder, "audio");
        var mic = FindAudio(audioDir, "mic");
        var speaker = FindAudio(audioDir, "speaker");
        if (cfg.Transcript.Enabled && (mic != null || speaker != null))
        {
            try
            {
                progress("loading speech model");
                using var stt = new Transcriber(cfg.Transcript);
                sttModel = $"{stt.ModelName} ({stt.Runtime})";
                List<Segment> me = [], others = [];
                if (speaker != null) others = stt.Transcribe(speaker, info.OthersLabel, info.Language, progress);
                if (mic != null) me = stt.Transcribe(mic, info.YourName, info.Language, progress);
                segments.AddRange(others);
                segments.AddRange(RemoveEcho(me, others));
                segments.Sort((a, b) => a.T.CompareTo(b.T));
            }
            catch (Exception ex) { Log.Write($"Transcription skipped: {ex}"); }
        }

        // link each segment to the screenshot on screen at its midpoint
        foreach (var s in segments)
        {
            double mid = (s.T + s.End) / 2;
            s.Screenshot = shots.LastOrDefault(x => x.T <= mid && mid < x.Until)?.Id;
        }

        progress("encoding audio");
        foreach (var wav in new[] { mic, speaker }.Where(p => p != null && p.EndsWith(".wav")))
        {
            var m4a = AudioTools.EncodeAac(wav!, cfg.Audio.AacBitrate);
            if (m4a != null && !cfg.Audio.KeepWav) try { File.Delete(wav!); } catch { }
            if (File.Exists(wav!)) AudioMeta.Stamp(wav!);
        }

        progress("writing files");
        WriteMeetingJson(info, shots, segments, sttModel);
        WriteTranscripts(info, segments);
        if (cfg.Report.Pdf)
        {
            progress("building PDF");
            new PdfReport(cfg.Report, folder, info, shots, segments).Save(Path.Combine(folder, "report.pdf"));
        }
        TidyRoot();
        Log.Write($"Processed: {shots.Count} screenshots, {segments.Count} segments");
    }

    /// <summary>Root keeps only report.pdf and meeting.json; move anything an older version left there.</summary>
    void TidyRoot()
    {
        foreach (var (name, dir) in new[]
        {
            ("session.json", DataDir), ("screenshots.jsonl", DataDir), ("meetscope.log", DataDir),
            ("transcript.json", TranscriptDir), ("transcript.vtt", TranscriptDir), ("transcript.md", TranscriptDir),
        })
        {
            var src = Path.Combine(folder, name);
            if (!File.Exists(src)) continue;
            try
            {
                Directory.CreateDirectory(dir);
                var dst = Path.Combine(dir, name);
                if (File.Exists(dst)) File.Delete(src); else File.Move(src, dst);
            }
            catch (Exception ex) { Log.Write($"Tidy {name}: {ex.Message}"); }
        }
        var debug = Path.Combine(folder, "debug");
        if (Directory.Exists(debug) && !Directory.Exists(Path.Combine(DataDir, "debug")))
            try { Directory.Move(debug, Path.Combine(DataDir, "debug")); } catch { }
    }

    List<ScreenshotInfo> LoadShots()
    {
        var path = DataFile("screenshots.jsonl");
        if (!File.Exists(path)) return [];
        var list = new List<ScreenshotInfo>();
        foreach (var line in File.ReadAllLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var s = JsonSerializer.Deserialize<ScreenshotInfo>(line, SessionInfo.Json);
                if (s != null && File.Exists(Path.Combine(folder, s.File))) list.Add(s);
            }
            catch { /* half-written last line after a crash */ }
        }
        return list.OrderBy(s => s.T).ToList();
    }

    static string? FindAudio(string dir, string name)
    {
        foreach (var ext in new[] { ".wav", ".m4a" })
        {
            var p = Path.Combine(dir, name + ext);
            if (File.Exists(p) && new FileInfo(p).Length > 1024) return p;
        }
        return null;
    }

    double AudioDuration()
    {
        foreach (var name in new[] { "speaker", "mic" })
        {
            var p = FindAudio(Path.Combine(folder, "audio"), name);
            if (p == null) continue;
            try
            {
                using NAudio.Wave.WaveStream r = p.EndsWith(".wav") ? new NAudio.Wave.WaveFileReader(p) : new NAudio.Wave.MediaFoundationReader(p);
                return r.TotalTime.TotalSeconds;
            }
            catch { }
        }
        return 0;
    }

    /// <summary>
    /// Without headphones the mic also hears the other side. Drop mic segments that repeat an overlapping speaker segment.
    /// </summary>
    static IEnumerable<Segment> RemoveEcho(List<Segment> me, List<Segment> others)
    {
        foreach (var m in me)
        {
            var mw = Words(m.Text);
            bool echo = others.Any(o => o.T < m.End + 1 && m.T < o.End + 1 && Similar(mw, Words(o.Text)));
            if (!echo) yield return m;
        }
    }

    static HashSet<string> Words(string t) =>
        t.ToLowerInvariant().Split([' ', ',', '.', '?', '!', ';', ':', '"', '\''], StringSplitOptions.RemoveEmptyEntries).ToHashSet();

    static bool Similar(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return false;
        int common = a.Count(b.Contains);
        return common / (double)Math.Min(a.Count, b.Count) >= 0.6;
    }

    void WriteMeetingJson(SessionInfo info, List<ScreenshotInfo> shots, List<Segment> segments, string? sttModel)
    {
        var participants = segments.Select(s => s.Speaker).Distinct().Select(n => new
        {
            name = n,
            speakingSec = Math.Round(segments.Where(s => s.Speaker == n).Sum(s => s.End - s.T), 1),
        });
        var doc = new
        {
            format = "meetscope.timeline/1",
            generator = AppInfo.Generator,
            note = "All times (t, until, end) are seconds from meeting.start.",
            meeting = new
            {
                title = info.Title,
                start = info.Start,
                durationSec = info.DurationSec,
                source = info.Source,
                language = info.Language,
                transcriptModel = sttModel,
            },
            participants,
            files = new
            {
                report = cfg.Report.Pdf ? reportName : null,
                transcript = "transcript/transcript.json",
                vtt = "transcript/transcript.vtt",
                markdown = "transcript/transcript.md",
                session = "data/session.json",
                log = "data/meetscope.log",
                audio = Directory.Exists(Path.Combine(folder, "audio"))
                    ? Directory.GetFiles(Path.Combine(folder, "audio")).Select(f => "audio/" + Path.GetFileName(f)).ToArray()
                    : [],
            },
            screenshots = shots,
            segments,
        };
        File.WriteAllText(Path.Combine(folder, "meeting.json"), JsonSerializer.Serialize(doc, SessionInfo.Json));
    }

    void WriteTranscripts(SessionInfo info, List<Segment> segments)
    {
        Directory.CreateDirectory(TranscriptDir);
        File.WriteAllText(Path.Combine(TranscriptDir, "transcript.json"), JsonSerializer.Serialize(new { generator = AppInfo.Generator, segments }, SessionInfo.Json));

        var vtt = new StringBuilder("WEBVTT\n\nNOTE\n" + AppInfo.Line + "\n\n");
        foreach (var s in segments)
            vtt.Append(Vtt(s.T)).Append(" --> ").Append(Vtt(s.End)).Append('\n')
               .Append("<v ").Append(s.Speaker).Append('>').Append(s.Text).Append("\n\n");
        File.WriteAllText(Path.Combine(TranscriptDir, "transcript.vtt"), vtt.ToString());

        var md = new StringBuilder();
        md.Append("---\nauthor: ").Append(AppInfo.Author).Append("\nsource: ").Append(AppInfo.Source)
          .Append("\nwebsite: ").Append(AppInfo.Website).Append("\n---\n\n");
        md.Append("# ").Append(info.Title).Append("\n\n");
        md.Append(info.Start.LocalDateTime.ToString("dddd, dd MMMM yyyy, HH:mm", CultureInfo.InvariantCulture))
          .Append(" - duration ").Append(ScreenWatcher.Offset(info.DurationSec)).Append("\n\n");
        if (segments.Count == 0) md.Append("_No speech was transcribed._\n");
        foreach (var s in segments)
            md.Append("**[").Append(ScreenWatcher.Offset(s.T)).Append("] ").Append(s.Speaker).Append(":** ").Append(s.Text).Append("  \n");
        File.WriteAllText(Path.Combine(TranscriptDir, "transcript.md"), md.ToString());
    }

    static string Vtt(double s)
    {
        var t = TimeSpan.FromSeconds(s);
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds:000}";
    }
}
