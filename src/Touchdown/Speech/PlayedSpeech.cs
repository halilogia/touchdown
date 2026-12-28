using System.Threading.Channels;
using NAudio.Wave;

namespace Touchdown.Speech;

/// <summary>
/// Writes down what the PC itself is saying through its speakers, so that it is not mistaken for the user.
/// Everything stays on this PC and is forgotten after a few seconds.
/// </summary>
internal sealed class PlayedSpeech(SpeechRecognizer recognizer, ChannelReader<float[]> sound, int sampleRate) : IDisposable
{
    /// <summary>The microphone may write the same words down a little earlier or later.</summary>
    private const double Overlap = 3;
    /// <summary>Silence is not delivered by Windows, but the recognizer needs some to write the last words.</summary>
    private const double SilenceNeeded = 2;

    private readonly List<(double End, string Text)> _finished = [];
    private SpeechRecognizer.Utterance? _current;
    private double _now, _lastSound = double.NegativeInfinity;

    /// <summary>Reads what was played since the last call. Called once for every piece from the microphone.</summary>
    public void Advance(double seconds)
    {
        _now += seconds;
        bool any = false;
        while (sound.TryRead(out var piece))
        {
            any = true;
            _lastSound = _now;
            Feed(piece);
        }
        if (!any && _current is not null && _now - _lastSound <= SilenceNeeded) Feed(new float[(int)(seconds * sampleRate)]);
    }

    /// <summary>What was said during the last seconds.</summary>
    public string During(double seconds)
    {
        var from = _now - seconds - Overlap;
        _finished.RemoveAll(part => part.End < from);
        return string.Join(' ', _finished.Select(part => part.Text).Append(_current?.Text ?? ""));
    }

    private void Feed(float[] piece)
    {
        _current ??= recognizer.Begin(duringTask: true, sampleRate);
        _current.Feed(piece);
        if (!_current.End.Reached) return;
        var text = _current.Finish();
        if (text.Length > 0) _finished.Add((_now, text));
        _finished.RemoveAll(part => part.End < _now - 120);
        _current.Dispose();
        _current = null;
    }

    public void Dispose() => _current?.Dispose();

    /// <summary>Starts listening to the speakers. Null when that is not possible; then the task goes on without it.</summary>
    public static WasapiLoopbackCapture? Record(ChannelWriter<float[]> sound)
    {
        WasapiLoopbackCapture? speakers = null;
        try
        {
            speakers = new WasapiLoopbackCapture();
            int channels = speakers.WaveFormat.Channels;
            if (speakers.WaveFormat.BitsPerSample != 32) { speakers.Dispose(); return null; }
            speakers.DataAvailable += (_, e) => { if (e.BytesRecorded > 0) sound.TryWrite(ToMono(e.Buffer, e.BytesRecorded, channels)); };
            speakers.StartRecording();
            return speakers;
        }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException or NotSupportedException)
        {
            speakers?.Dispose();
            return null;
        }
    }

    private static float[] ToMono(byte[] buffer, int bytes, int channels)
    {
        var mono = new float[bytes / 4 / channels];
        for (int i = 0; i < mono.Length; i++)
        {
            for (int c = 0; c < channels; c++) mono[i] += BitConverter.ToSingle(buffer, (i * channels + c) * 4);
            mono[i] /= channels;
        }
        return mono;
    }
}
