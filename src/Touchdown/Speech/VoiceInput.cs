using System.Threading.Channels;
using NAudio;
using NAudio.Wave;

namespace Touchdown.Speech;

/// <summary>Listens to the default microphone for one task. Sound is never saved and never leaves this PC.</summary>
internal sealed class VoiceInput : IDisposable
{
    private readonly object _lock = new();
    private Task<TurkishRecognizer>? _recognizer;

    /// <summary>Returns what was said, empty if nothing was. <paramref name="done"/> ends listening early and keeps the text.</summary>
    public async Task<string> ListenAsync(string modelFolder, Action<string, float> heard, CancellationToken done, CancellationToken cancel)
    {
        var sound = Channel.CreateUnbounded<float[]>();
        using var microphone = new WaveInEvent { WaveFormat = new WaveFormat(TurkishRecognizer.SampleRate, 16, 1), BufferMilliseconds = 60 };
        microphone.DataAvailable += (_, e) => sound.Writer.TryWrite(ToSamples(e.Buffer, e.BytesRecorded));
        microphone.RecordingStopped += (_, e) => sound.Writer.TryComplete(e.Exception);
        // Recording starts before the model is loaded, so the first words are kept.
        try { microphone.StartRecording(); }
        catch (MmException error) { throw new InvalidOperationException(T("Mikrofon açılamadı. Bağlı olduğunu ve Windows gizlilik ayarında masaüstü uygulamalarına izin verildiğini kontrol et.", "The microphone could not be opened. Check that it is connected and that Windows privacy settings allow desktop apps to use it."), error); }

        try
        {
            var recognizer = await LoadAsync(modelFolder).WaitAsync(cancel);
            return await Task.Run(async () =>
            {
                using var utterance = recognizer.Begin();
                using var either = CancellationTokenSource.CreateLinkedTokenSource(done, cancel);
                try
                {
                    await foreach (var piece in sound.Reader.ReadAllAsync(either.Token))
                    {
                        utterance.Feed(piece);
                        heard(utterance.Text, utterance.Level);
                        if (utterance.End.Reached) break;
                    }
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { }
                while (sound.Reader.TryRead(out var rest)) utterance.Feed(rest);
                return utterance.Finish();
            }, cancel);
        }
        catch (MmException error) { throw new InvalidOperationException(T("Mikrofon bağlantısı kesildi.", "The microphone was disconnected."), error); }
        finally { microphone.StopRecording(); }
    }

    private Task<TurkishRecognizer> LoadAsync(string folder)
    {
        lock (_lock)
            return _recognizer is { IsFaulted: false } ? _recognizer : _recognizer = Task.Run(() => new TurkishRecognizer(folder));
    }

    internal static float[] ToSamples(byte[] pcm, int bytes)
    {
        var samples = new float[bytes / 2];
        for (int i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(pcm, i * 2) / 32768f;
        return samples;
    }

    public void Dispose()
    {
        if (_recognizer is { IsCompletedSuccessfully: true }) _recognizer.Result.Dispose();
    }
}
