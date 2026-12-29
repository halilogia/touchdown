using System.Threading.Channels;
using NAudio;
using NAudio.Wave;

namespace Touchdown.Speech;

/// <summary>Listens to the default microphone for one task. Sound is never saved and never leaves this PC.</summary>
internal sealed class VoiceInput : IDisposable
{
    private readonly object _lock = new();
    private Task<SpeechRecognizer>? _recognizer;
    private SpeechModel? _loaded;

    /// <summary>Returns what was said, empty if nothing was. <paramref name="done"/> ends listening early and keeps the text.</summary>
    public async Task<string> ListenAsync(SpeechModel model, Action<string, float> heard, CancellationToken done, CancellationToken cancel)
    {
        // Recording starts before the model is loaded, so the first words are kept.
        var sound = Channel.CreateUnbounded<float[]>();
        using var microphone = Record(sound.Writer);

        try
        {
            var recognizer = await LoadAsync(model).WaitAsync(cancel);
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

    /// <summary>Keeps listening while a task runs and hands over every remark. Ends only when cancelled.</summary>
    public async Task FollowAsync(SpeechModel model, Action<string> said, CancellationToken cancel, Action<string>? partial = null)
    {
        var sound = Channel.CreateUnbounded<float[]>();
        var played = Channel.CreateUnbounded<float[]>();
        using var microphone = Record(sound.Writer);
        using var speakers = PlayedSpeech.Record(played.Writer);
        try
        {
            var recognizer = await LoadAsync(model).WaitAsync(cancel);
            using var own = speakers is null ? null : new PlayedSpeech(recognizer, played.Reader, speakers.WaveFormat.SampleRate);
            await Task.Run(() => SplitAsync(recognizer, sound.Reader, said, cancel, own, partial), CancellationToken.None);
        }
        catch (OperationCanceledException) { }
        catch (MmException error) { throw new InvalidOperationException(T("Mikrofon bağlantısı kesildi.", "The microphone was disconnected."), error); }
        finally { microphone.StopRecording(); }
    }

    internal static async Task SplitAsync(SpeechRecognizer recognizer, ChannelReader<float[]> sound, Action<string> said, CancellationToken cancel, PlayedSpeech? played = null, Action<string>? partial = null)
    {
        var remark = recognizer.Begin(duringTask: true);
        double length = 0;
        string lastPartial = "";
        try
        {
            await foreach (var piece in sound.ReadAllAsync(cancel))
            {
                double seconds = (double)piece.Length / SpeechRecognizer.SampleRate;
                length += seconds;
                played?.Advance(seconds);
                remark.Feed(piece);
                if (remark.Text.Length > 0 && remark.Text != lastPartial)
                {
                    lastPartial = remark.Text;
                    partial?.Invoke(lastPartial);
                }
                // A plain stop always counts, even if the PC said it.
                if (remark.End.TextSettled && SpokenWords.IsStop(remark.Text)) said(remark.Text);
                else if (!remark.End.Reached) continue;
                else if (remark.Text.Length > 0 && EchoText.Without(remark.Finish(), played?.During(length) ?? "") is { Length: > 0 } own) said(own);
                length = 0;
                lastPartial = "";
                remark.Dispose();
                remark = recognizer.Begin(duringTask: true);
            }
        }
        finally { remark.Dispose(); }
    }

    private static WaveInEvent Record(ChannelWriter<float[]> sound)
    {
        var microphone = new WaveInEvent { WaveFormat = new WaveFormat(SpeechRecognizer.SampleRate, 16, 1), BufferMilliseconds = 60 };
        microphone.DataAvailable += (_, e) => sound.TryWrite(ToSamples(e.Buffer, e.BytesRecorded));
        microphone.RecordingStopped += (_, e) => sound.TryComplete(e.Exception);
        try { microphone.StartRecording(); }
        catch (MmException error)
        {
            microphone.Dispose();
            throw new InvalidOperationException(T("Mikrofon açılamadı. Bağlı olduğunu ve Windows gizlilik ayarında masaüstü uygulamalarına izin verildiğini kontrol et.", "The microphone could not be opened. Check that it is connected and that Windows privacy settings allow desktop apps to use it."), error);
        }
        return microphone;
    }

    /// <summary>Verifies and loads the model in the background, because that takes some seconds. Downloads nothing.</summary>
    public void Prepare(SpeechModel model)
    {
        if (!model.IsInstalled) return;
        _ = Task.Run(async () =>
        {
            if (await model.IsHealthyAsync(CancellationToken.None))
                await LoadAsync(model);
        });
    }

    private Task<SpeechRecognizer> LoadAsync(SpeechModel model)
    {
        lock (_lock)
        {
            if (_loaded == model && _recognizer is { IsFaulted: false }) return _recognizer;
            // Only one language stays in memory. The bar never listens twice at once, so the old one is not in use.
            _recognizer?.ContinueWith(old => old.Result.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
            _loaded = model;
            return _recognizer = Task.Run(() =>
            {
                try { return new SpeechRecognizer(model); }
                catch { model.InvalidateVerification(); throw; }
            });
        }
    }

    internal static float[] ToSamples(byte[] pcm, int bytes)
    {
        var samples = new float[bytes / 2];
        for (int i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(pcm, i * 2) / 32768f;
        return samples;
    }

    public void Dispose()
    {
        Task<SpeechRecognizer>? task;
        lock (_lock)
        {
            task = _recognizer;
            _recognizer = null;
            _loaded = null;
        }
        if (task is null) return;
        if (task.IsCompletedSuccessfully) task.Result.Dispose();
        else task.ContinueWith(t => t.Result.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
    }
}
