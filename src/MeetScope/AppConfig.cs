using System.Text.Json;
using System.Text.Json.Serialization;

namespace MeetScope;

/// <summary>MeetScope.json next to the exe: settings + last used start options.</summary>
public sealed class AppConfig
{
    /// <summary>Written at the top of MeetScope.json (ignored when reading).</summary>
    [JsonPropertyOrder(-1)] public object Generator => AppInfo.Generator;

    public string OutputFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "MeetScope");
    /// <summary>Your name in transcripts; empty = Windows first name.</summary>
    public string YourName { get; set; } = "";
    public string OthersLabel { get; set; } = "Others";

    public CaptureConfig Capture { get; set; } = new();
    public AudioConfig Audio { get; set; } = new();
    public TranscriptConfig Transcript { get; set; } = new();
    public ReportConfig Report { get; set; } = new();
    public bool Debug { get; set; }

    /// <summary>Remembered from the last Start dialog.</summary>
    public LastStart Last { get; set; } = new();

    [JsonIgnore] public string FilePath { get; private set; } = "";

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static AppConfig Load()
    {
        var path = Path.Combine(AppPaths.ExeDir, "MeetScope.json");
        AppConfig cfg;
        try
        {
            cfg = File.Exists(path)
                ? JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), Json) ?? new AppConfig()
                : new AppConfig();
        }
        catch (Exception ex)
        {
            Log.Write($"Config unreadable, using defaults: {ex.Message}");
            cfg = new AppConfig();
        }
        cfg.FilePath = path;
        if (!File.Exists(path)) cfg.Save();
        return cfg;
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json)); }
        catch (Exception ex) { Log.Write($"Config save failed: {ex.Message}"); }
    }
}

public sealed class CaptureConfig
{
    /// <summary>How often the screen is sampled.</summary>
    public int SampleIntervalMs { get; set; } = 500;
    /// <summary>Screen must stay unchanged this long before a screenshot is saved.</summary>
    public double StableSeconds { get; set; } = 2.0;
    /// <summary>Minimum share of the (non-busy) screen that must differ from the last saved image.</summary>
    public double MinChangeFraction { get; set; } = 0.04;
    /// <summary>Grayscale level difference for a pixel to count as changed (0-255).</summary>
    public int PixelThreshold { get; set; } = 28;
    /// <summary>A grid cell changing in more than this share of recent samples is treated as video / webcam and ignored.</summary>
    public double BusyCellFraction { get; set; } = 0.5;
    /// <summary>Screenshots wider than this are scaled down.</summary>
    public int MaxImageWidth { get; set; } = 1920;
    /// <summary>Skip a frame whose perceptual hash is this close to one of the recent saved images.</summary>
    public int DuplicateHashDistance { get; set; } = 5;
}

public sealed class AudioConfig
{
    /// <summary>Keep the raw WAV files after encoding to AAC (.m4a).</summary>
    public bool KeepWav { get; set; }
    public int AacBitrate { get; set; } = 64000;
}

public sealed class TranscriptConfig
{
    public bool Enabled { get; set; } = true;
    public string ModelFolder { get; set; } = "models";
    public string CpuModel { get; set; } = "ggml-base.bin";
    public string GpuModel { get; set; } = "ggml-medium.bin";
    /// <summary>auto | gpu | cpu</summary>
    public string Device { get; set; } = "auto";
}

public sealed class ReportConfig
{
    public bool Pdf { get; set; } = true;
    public bool Ocr { get; set; } = true;
    /// <summary>flate (sharp, lossless) | jpeg (smaller)</summary>
    public string PdfImages { get; set; } = "jpeg";
    public int JpegQuality { get; set; } = 85;
}

public sealed class LastStart
{
    public string Title { get; set; } = "";
    /// <summary>screen | window</summary>
    public string Source { get; set; } = "screen";
    public string Monitor { get; set; } = "";
    public string WindowTitle { get; set; } = "";
    public bool Mic { get; set; } = true;
    public bool Speaker { get; set; } = true;
    public string Language { get; set; } = "auto";
    public bool Summary { get; set; } = true;
    public bool Video { get; set; }
}
