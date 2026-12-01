using NAudio.Wave;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace MeetScope;

public sealed class Segment
{
    public double T { get; set; }
    public double End { get; set; }
    public string Speaker { get; set; } = "";
    public string Text { get; set; } = "";
    public string? Screenshot { get; set; }
}

/// <summary>Offline speech-to-text with Whisper. Medium model on GPU (CUDA/Vulkan), base model on CPU.</summary>
sealed class Transcriber : IDisposable
{
    readonly WhisperFactory _factory;
    public string ModelName { get; }
    public string Runtime { get; }

    public Transcriber(TranscriptConfig cfg)
    {
        var dir = ResolveFolder(cfg.ModelFolder);
        string cpuModel = Path.Combine(dir, cfg.CpuModel), gpuModel = Path.Combine(dir, cfg.GpuModel);

        if (cfg.Device.Equals("cpu", StringComparison.OrdinalIgnoreCase))
            RuntimeOptions.RuntimeLibraryOrder = [RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx];

        // load the small model first: this also loads the native runtime, which tells us if a GPU is in use
        var first = File.Exists(cpuModel) ? cpuModel : gpuModel;
        if (!File.Exists(first)) throw new FileNotFoundException($"No Whisper model found in {dir}");
        var factory = WhisperFactory.FromPath(first);
        Runtime = RuntimeOptions.LoadedLibrary?.ToString() ?? "unknown";
        bool gpu = Runtime.StartsWith("Cuda", StringComparison.OrdinalIgnoreCase) || Runtime.Equals("Vulkan", StringComparison.OrdinalIgnoreCase);
        bool wantGpuModel = cfg.Device.Equals("gpu", StringComparison.OrdinalIgnoreCase) || (gpu && !cfg.Device.Equals("cpu", StringComparison.OrdinalIgnoreCase));
        if (wantGpuModel && File.Exists(gpuModel) && first != gpuModel)
        {
            factory.Dispose();
            factory = WhisperFactory.FromPath(gpuModel);
            first = gpuModel;
        }
        _factory = factory;
        ModelName = Path.GetFileName(first);
        Log.Write($"Whisper runtime {Runtime}, model {ModelName}");
    }

    /// <summary>Model folder: absolute, or relative to the exe or any parent folder of it.</summary>
    public static string ResolveFolder(string folder)
    {
        if (Path.IsPathRooted(folder)) return folder;
        for (var d = new DirectoryInfo(AppPaths.ExeDir); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, folder);
            if (Directory.Exists(p)) return p;
        }
        return Path.Combine(AppPaths.ExeDir, folder);
    }

    public List<Segment> Transcribe(string audioPath, string speaker, string language, Action<string> progress)
    {
        var samples = AudioTools.LoadMono16k(audioPath);
        if (samples.Length < 16000) return [];
        var chunks = SpeechChunks(samples);
        var builder = _factory.CreateBuilder();
        builder = language == "auto" ? builder.WithLanguageDetection() : builder.WithLanguage(language);
        using var processor = builder.Build();
        var list = new List<Segment>();
        double total = chunks.Sum(c => c.Length);
        double done = 0;
        foreach (var (start, length) in chunks)
        {
            progress($"transcribing {speaker} {(int)(100 * done / Math.Max(1, total))}%");
            double offset = start / 16000.0;
            var mem = new ReadOnlyMemory<float>(samples, start, length);
            Task.Run(async () =>
            {
                await foreach (var s in processor.ProcessAsync(mem))
                {
                    var text = s.Text.Replace('\uFFFD', '…').Trim();
                    if (text.Length == 0 || IsNoise(text)) continue;
                    list.Add(new Segment
                    {
                        T = Math.Round(offset + s.Start.TotalSeconds, 2),
                        End = Math.Round(offset + Math.Min(s.End.TotalSeconds, length / 16000.0), 2),
                        Speaker = speaker,
                        Text = text,
                    });
                }
            }).GetAwaiter().GetResult();
            done += length;
        }
        return list;
    }

    /// <summary>
    /// Simple energy VAD: finds speech regions (padded, short gaps merged, max ~28 s each) so silence is skipped
    /// and Whisper's timestamps start at the real speech start.
    /// </summary>
    static List<(int Start, int Length)> SpeechChunks(float[] s)
    {
        const int rate = 16000, frame = 480; // 30 ms
        int frames = s.Length / frame;
        var rms = new double[frames];
        for (int f = 0; f < frames; f++)
        {
            double sum = 0;
            for (int i = f * frame; i < (f + 1) * frame; i++) sum += s[i] * s[i];
            rms[f] = Math.Sqrt(sum / frame);
        }
        var sorted = rms.OrderBy(v => v).ToArray();
        double noise = sorted.Length > 0 ? sorted[(int)(sorted.Length * 0.2)] : 0;
        double threshold = Math.Max(0.008, noise * 3);

        var regions = new List<(int A, int B)>();
        int startF = -1, lastSpeech = -1;
        const int gapFrames = 27;      // merge gaps < 0.8 s
        const int maxFrames = 28 * rate / frame;
        for (int f = 0; f < frames; f++)
        {
            bool speech = rms[f] > threshold;
            if (speech)
            {
                if (startF < 0) startF = f;
                lastSpeech = f;
                if (f - startF >= maxFrames) { regions.Add((startF, f)); startF = -1; }
            }
            else if (startF >= 0 && f - lastSpeech > gapFrames)
            {
                regions.Add((startF, lastSpeech));
                startF = -1;
            }
        }
        if (startF >= 0) regions.Add((startF, lastSpeech));

        const int pad = 10; // 0.3 s
        var chunks = new List<(int, int)>();
        foreach (var (a, b) in regions)
        {
            if (b - a < 8) continue; // < 0.25 s blip
            int sa = Math.Max(0, (a - pad) * frame), sb = Math.Min(s.Length, (b + pad + 1) * frame);
            if (chunks.Count > 0 && sa <= chunks[^1].Item1 + chunks[^1].Item2) // overlap after padding
            {
                var (pa, pl) = chunks[^1];
                if (sb - pa <= 30 * rate) { chunks[^1] = (pa, sb - pa); continue; }
                sa = pa + pl;
            }
            if (sb - sa >= rate / 4) chunks.Add((sa, sb - sa));
        }
        return chunks;
    }

    /// <summary>Whisper's typical hallucinations on silence / music.</summary>
    static bool IsNoise(string t)
    {
        var x = t.Trim();
        // whole line is a sound description: "(clicks tongue)", "[MUSIC]", "*coughs*"
        if (x.Length > 1 && ((x[0] == '(' && x[^1] == ')') || (x[0] == '[' && x[^1] == ']') || (x[0] == '*' && x[^1] == '*')))
            return true;
        var s = x.Trim('[', ']', '(', ')', ' ', '.', '*').ToLowerInvariant();
        return s is "" or "blank_audio" or "music" or "silence" or "inaudible" or "applause" or "laughter"
            or "no speech" or "sound" or "noise";
    }

    public void Dispose() => _factory.Dispose();
}

static class AudioTools
{
    /// <summary>Reads WAV or M4A, mixes to mono and resamples to 16 kHz float for Whisper.</summary>
    public static float[] LoadMono16k(string path)
    {
        using WaveStream reader = path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
            ? new WaveFileReader(path)
            : new MediaFoundationReader(path);
        var sp = reader.ToSampleProvider();
        int ch = sp.WaveFormat.Channels, rate = sp.WaveFormat.SampleRate;
        var mono = new List<float>((int)Math.Min(int.MaxValue, reader.Length / Math.Max(1, reader.WaveFormat.BlockAlign)));
        var buf = new float[rate * ch];
        int n;
        while ((n = sp.Read(buf.AsSpan())) > 0)
        {
            for (int i = 0; i + ch <= n; i += ch)
            {
                float sum = 0;
                for (int c = 0; c < ch; c++) sum += buf[i + c];
                mono.Add(sum / ch);
            }
        }
        return Resample(mono, rate, 16000);
    }

    /// <summary>Box-filtered linear resampling (good enough for speech).</summary>
    static float[] Resample(List<float> src, int from, int to)
    {
        if (from == to) return src.ToArray();
        double ratio = (double)from / to;
        int outLen = (int)(src.Count / ratio);
        var dst = new float[outLen];
        int half = Math.Max(0, (int)Math.Floor(ratio / 2));
        for (int i = 0; i < outLen; i++)
        {
            double pos = i * ratio;
            int c = (int)pos;
            if (half == 0)
            {
                float a = src[Math.Min(c, src.Count - 1)], b = src[Math.Min(c + 1, src.Count - 1)];
                dst[i] = (float)(a + (b - a) * (pos - c));
                continue;
            }
            int lo = Math.Max(0, c - half), hi = Math.Min(src.Count - 1, c + half);
            float sum = 0;
            for (int k = lo; k <= hi; k++) sum += src[k];
            dst[i] = sum / (hi - lo + 1);
        }
        return dst;
    }

    /// <summary>Encodes a WAV to AAC (.m4a). Returns the new path, or null if the encoder refused it.</summary>
    public static string? EncodeAac(string wavPath, int bitrate)
    {
        var outPath = Path.ChangeExtension(wavPath, ".m4a");
        try
        {
            NAudio.MediaFoundation.MediaFoundationApi.Startup();
            using var reader = new WaveFileReader(wavPath);
            if (reader.Length == 0) return null;
            ISampleProvider sp = reader.ToSampleProvider();
            if (sp.WaveFormat.Channels > 2) sp = new DownmixToStereo(sp);
            MediaFoundationEncoder.EncodeToAac(sp.ToWaveProvider16(), outPath, bitrate);
            AudioMeta.Stamp(outPath);
            return outPath;
        }
        catch (Exception ex)
        {
            Log.Write($"AAC encode failed for {Path.GetFileName(wavPath)}: {ex.Message}");
            try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
            return null;
        }
    }

    sealed class DownmixToStereo(ISampleProvider src) : ISampleProvider
    {
        readonly int _ch = src.WaveFormat.Channels;
        float[] _buf = [];
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(src.WaveFormat.SampleRate, 2);

        public int Read(Span<float> buffer)
        {
            int frames = buffer.Length / 2;
            if (_buf.Length < frames * _ch) _buf = new float[frames * _ch];
            int n = src.Read(_buf.AsSpan(0, frames * _ch)) / _ch;
            for (int f = 0; f < n; f++)
            {
                float l = 0, r = 0;
                for (int c = 0; c < _ch; c++) { if (c % 2 == 0) l += _buf[f * _ch + c]; else r += _buf[f * _ch + c]; }
                buffer[f * 2] = l / ((_ch + 1) / 2);
                buffer[f * 2 + 1] = r / Math.Max(1, _ch / 2);
            }
            return n * 2;
        }
    }
}
