using System.Diagnostics;
#pragma warning disable CS0618 // classic WASAPI capture classes are fine here
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MeetScope;

/// <summary>
/// Records one WASAPI stream (microphone, or speaker loopback) to WAV.
/// Loopback delivers no data while nothing plays, so silence is padded to keep the track aligned with the session clock.
/// </summary>
sealed class AudioRecorder : IDisposable
{
    readonly IWaveIn _capture;
    readonly WaveFileWriter _writer;
    readonly Stopwatch _clock;
    readonly double _startOffset;
    readonly object _gate = new();
    readonly System.Threading.Timer _padTimer;
    long _bytesWritten;
    bool _stopped;

    public string Path { get; }
    public string Name { get; }

    public AudioRecorder(bool loopback, string path, Stopwatch clock)
    {
        Path = path;
        Name = loopback ? "speaker" : "mic";
        _clock = clock;
        _capture = loopback ? new WasapiLoopbackCapture() : new WasapiCapture { ShareMode = AudioClientShareMode.Shared };
        _writer = new WaveFileWriter(path, _capture.WaveFormat);
        _startOffset = clock.Elapsed.TotalSeconds;
        _capture.DataAvailable += OnData;
        _capture.RecordingStopped += (_, e) => { if (e.Exception != null) Log.Write($"{Name} capture stopped: {e.Exception.Message}"); };
        _padTimer = new System.Threading.Timer(_ => PadToNow(), null, 1000, 1000);
        Log.Write($"{Name}: {_capture.WaveFormat}");
    }

    public void Start() => _capture.StartRecording();

    void OnData(object? sender, WaveInEventArgs e)
    {
        lock (_gate)
        {
            if (_stopped) return;
            PadLocked(e.BytesRecorded);
            _writer.Write(e.Buffer, 0, e.BytesRecorded);
            _bytesWritten += e.BytesRecorded;
        }
    }

    void PadToNow()
    {
        lock (_gate) { if (!_stopped) PadLocked(0); }
    }

    /// <summary>Insert silence when the file is behind the clock by more than 200 ms.</summary>
    void PadLocked(int incoming)
    {
        var fmt = _writer.WaveFormat;
        double expected = (_clock.Elapsed.TotalSeconds - _startOffset) * fmt.AverageBytesPerSecond;
        long missing = (long)expected - _bytesWritten - incoming;
        if (missing < fmt.AverageBytesPerSecond / 5) return;
        missing -= missing % fmt.BlockAlign;
        var zeros = new byte[Math.Min(missing, fmt.AverageBytesPerSecond)];
        while (missing > 0)
        {
            int n = (int)Math.Min(missing, zeros.Length);
            _writer.Write(zeros, 0, n);
            _bytesWritten += n;
            missing -= n;
        }
    }

    public void Stop()
    {
        _capture.StopRecording();
        lock (_gate)
        {
            PadLocked(0);
            _stopped = true;
        }
        _padTimer.Dispose();
    }

    public void Dispose()
    {
        _padTimer.Dispose();
        _capture.Dispose();
        lock (_gate) _writer.Dispose();
    }
}
