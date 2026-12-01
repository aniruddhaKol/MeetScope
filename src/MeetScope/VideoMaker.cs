using System.Text.Json;
using Windows.Media.Core;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace MeetScope;

/// <summary>
/// Makes an MP4 from the screenshots (each shown from its time until the next one) and the recorded audio,
/// using Windows' built-in media editing and H.264/AAC encoders.
/// </summary>
static class VideoMaker
{
    public static string Make(string folder, string mp4, Action<string> progress) =>
        MakeAsync(folder, mp4, progress).GetAwaiter().GetResult();

    static async Task<string> MakeAsync(string folder, string mp4, Action<string> progress)
    {
        progress("making video");
        var info = JsonSerializer.Deserialize<SessionInfo>(File.ReadAllText(Path.Combine(folder, "data", "session.json")), SessionInfo.Json)!;
        var shots = LoadShots(folder);
        var audio = new[] { "speaker", "mic" }
            .SelectMany(n => new[] { Path.Combine(folder, "audio", n + ".m4a"), Path.Combine(folder, "audio", n + ".wav") })
            .Where(p => File.Exists(p) && new FileInfo(p).Length > 1024)
            .GroupBy(p => Path.GetFileNameWithoutExtension(p)).Select(g => g.First()).ToList();

        double duration = info.DurationSec > 0 ? info.DurationSec : Math.Max(1, shots.LastOrDefault()?.T + 5 ?? 5);
        var comp = new MediaComposition();

        if (shots.Count == 0 || shots[0].T > 0.5)
        {
            double until = shots.Count == 0 ? duration : shots[0].T;
            comp.Clips.Add(MediaClip.CreateFromColor(Windows.UI.Color.FromArgb(255, 16, 16, 16), TimeSpan.FromSeconds(until)));
        }
        for (int i = 0; i < shots.Count; i++)
        {
            double start = i == 0 && shots[0].T <= 0.5 ? 0 : shots[i].T;
            double end = i + 1 < shots.Count ? shots[i + 1].T : duration;
            if (end - start < 0.1) continue;
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(Path.Combine(folder, shots[i].File)));
            comp.Clips.Add(await MediaClip.CreateFromImageFileAsync(file, TimeSpan.FromSeconds(end - start)));
        }
        foreach (var a in audio)
        {
            var f = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(a));
            comp.BackgroundAudioTracks.Add(await BackgroundAudioTrack.CreateFromFileAsync(f));
        }

        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD1080p);
        var first = shots.FirstOrDefault();
        uint w = (uint)(first?.Width > 0 ? first.Width : 1920), h = (uint)(first?.Height > 0 ? first.Height : 1080);
        if (w > 1920) { h = (uint)(h * 1920.0 / w); w = 1920; }
        profile.Video.Width = w - w % 2;
        profile.Video.Height = h - h % 2;
        profile.Video.FrameRate.Numerator = 10;   // still images: a low frame rate keeps the file small
        profile.Video.FrameRate.Denominator = 1;
        profile.Video.Bitrate = 1_500_000;

        Directory.CreateDirectory(Path.GetDirectoryName(mp4)!);
        var outFolder = await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(Path.GetFullPath(mp4)));
        var outFile = await outFolder.CreateFileAsync(Path.GetFileName(mp4), CreationCollisionOption.ReplaceExisting);
        var op = comp.RenderToFileAsync(outFile, MediaTrimmingPreference.Precise, profile);
        op.Progress = (_, p) => progress($"making video {(int)p}%");
        var result = await op;
        if (result != TranscodeFailureReason.None) throw new InvalidOperationException($"Video could not be made ({result}).");
        AudioMeta.Stamp(mp4); // MP4 tags: author / source / website
        Log.Write($"Saved {mp4}");
        return mp4;
    }

    static List<ScreenshotInfo> LoadShots(string folder)
    {
        var path = Path.Combine(folder, "data", "screenshots.jsonl");
        var list = new List<ScreenshotInfo>();
        if (!File.Exists(path)) return list;
        foreach (var line in File.ReadAllLines(path))
        {
            try
            {
                var s = JsonSerializer.Deserialize<ScreenshotInfo>(line, SessionInfo.Json);
                if (s != null && s.File.Length > 0 && File.Exists(Path.Combine(folder, s.File))) list.Add(s);
            }
            catch { }
        }
        return list.OrderBy(s => s.T).ToList();
    }
}
