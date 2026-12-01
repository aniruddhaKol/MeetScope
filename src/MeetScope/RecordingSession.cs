using System.Diagnostics;
using System.Text.Json;

namespace MeetScope;

public sealed class ScreenshotInfo
{
    public string Id { get; set; } = "";
    public double T { get; set; }
    public double Until { get; set; }
    public string File { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public string? OcrText { get; set; }
}

/// <summary>Written at start (session.json) and appended while recording (screenshots.jsonl), so a crash loses nothing.</summary>
public sealed class SessionInfo
{
    public string Title { get; set; } = "";
    public DateTimeOffset Start { get; set; }
    public double DurationSec { get; set; }
    public string Source { get; set; } = "";
    public string Language { get; set; } = "auto";
    public bool Mic { get; set; }
    public bool Speaker { get; set; }
    public string YourName { get; set; } = "Me";
    public string OthersLabel { get; set; } = "Others";
    /// <summary>Where the PDF and ZIP go, and their file name (without extension).</summary>
    public string OutputFolder { get; set; } = "";
    public string Name { get; set; } = "";
    public string Author { get; set; } = AppInfo.Author;
    public string Generator { get; set; } = AppInfo.Source;
    public string Website { get; set; } = AppInfo.Website;

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

sealed class RecordingSession
{
    readonly AppConfig _cfg;
    readonly StartOptions _opt;
    readonly Stopwatch _clock = new();
    readonly SessionInfo _info;
    ScreenWatcher? _screen;
    AudioRecorder? _mic, _speaker;
    readonly object _gate = new();
    int _shots;

    public string Folder { get; }
    public DateTime StartedAt { get; private set; }
    public int ScreenshotCount => _shots;
    public string Title => _info.Title;
    /// <summary>Problems found while starting (e.g. microphone missing); recording continues without that part.</summary>
    public List<string> StartWarnings { get; } = [];
    /// <summary>(isWarning, message) while recording.</summary>
    public Action<bool, string>? Notice { get; set; }
    public bool HasMic => _mic != null;
    public bool HasSpeaker => _speaker != null;
    string DataDir => Path.Combine(Folder, "data");

    public RecordingSession(AppConfig cfg, StartOptions opt)
    {
        _cfg = cfg;
        _opt = opt;
        StartedAt = DateTime.Now;
        // recorded straight into the meeting's own folder, so everything is there even after a crash
        var root = opt.OutputFolder.Length > 0 ? opt.OutputFolder : cfg.OutputFolder;
        Folder = MeetingJob.UniqueFolder(root, StartedAt.ToString("yyyy-MM-dd_HHmmss"));
        Directory.CreateDirectory(Folder);
        var title = opt.Title.Length > 0 ? opt.Title : $"Meeting {StartedAt:dd MMM yyyy, HH:mm}";
        _info = new SessionInfo
        {
            Title = title,
            OutputFolder = opt.OutputFolder.Length > 0 ? opt.OutputFolder : cfg.OutputFolder,
            Name = MeetingJob.FileName(title),
            Start = DateTimeOffset.Now,
            Source = opt.CaptureWindow ? $"window: {opt.WindowTitle}" : $"screen: {opt.Monitor?.DeviceName}",
            Language = opt.Language,
            Mic = opt.Mic,
            Speaker = opt.Speaker,
            YourName = UserName.Resolve(cfg.YourName),
            OthersLabel = cfg.OthersLabel,
        };
    }

    static string Safe(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(s.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        return clean.Length > 60 ? clean[..60] : clean;
    }

    public void Start()
    {
        Directory.CreateDirectory(DataDir);
        Log.SetSession(DataDir);
        Log.Write(AppInfo.Line);
        Log.Write($"Recording started: {_info.Source}");
        File.WriteAllText(Path.Combine(DataDir, "screenshots.jsonl"),
            JsonSerializer.Serialize(new { type = "generator", author = AppInfo.Author, source = AppInfo.Source, website = AppInfo.Website }) + Environment.NewLine);
        WriteInfo();
        var audioDir = Path.Combine(Folder, "audio");
        Directory.CreateDirectory(audioDir);
        _clock.Start();
        try
        {
            if (_opt.Mic) { _mic = new AudioRecorder(false, Path.Combine(audioDir, "mic.wav"), _clock); _mic.Start(); }
        }
        catch (Exception ex) { Log.Write($"Mic unavailable: {ex.Message}"); _mic = null; StartWarnings.Add("Microphone is not available; your voice is not being recorded."); }
        try
        {
            if (_opt.Speaker) { _speaker = new AudioRecorder(true, Path.Combine(audioDir, "speaker.wav"), _clock); _speaker.Start(); }
        }
        catch (Exception ex) { Log.Write($"Speaker loopback unavailable: {ex.Message}"); _speaker = null; StartWarnings.Add("Speaker sound cannot be captured; other participants are not being recorded."); }

        // record what is really being captured (a device can be missing)
        _info.Mic = _mic != null;
        _info.Speaker = _speaker != null;
        WriteInfo();

        _screen = new ScreenWatcher(_cfg.Capture, _opt, Folder, _clock, _cfg.Debug, OnScreenshot)
        {
            Notice = (warn, msg) => Notice?.Invoke(warn, msg),
        };
        _screen.Start();
    }

    void OnScreenshot(ScreenshotInfo s)
    {
        lock (_gate)
        {
            _shots++;
            File.AppendAllText(Path.Combine(DataDir, "screenshots.jsonl"),
                JsonSerializer.Serialize(s, SessionInfo.Json).ReplaceLineEndings("") + Environment.NewLine);
        }
    }

    public void Stop()
    {
        _screen?.Stop();
        foreach (var r in new[] { _mic, _speaker })
        {
            if (r == null) continue;
            try { r.Stop(); } catch (Exception ex) { Log.Write($"{r.Name} stop: {ex.Message}"); }
            r.Dispose();
            AudioMeta.Stamp(r.Path); // the raw WAV carries author / source / website too
        }
        _clock.Stop();
        _info.DurationSec = Math.Round(_clock.Elapsed.TotalSeconds, 1);
        WriteInfo();
        Log.Write($"Recording stopped after {_info.DurationSec}s, {_shots} screenshots");
        Log.SetSession(null);
    }

    void WriteInfo() =>
        File.WriteAllText(Path.Combine(DataDir, "session.json"), JsonSerializer.Serialize(_info, SessionInfo.Json));
}
