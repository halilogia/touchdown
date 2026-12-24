using System.Net.Http;
using Touchdown.Speech;

namespace Touchdown.Tests;

public class SpeechTests
{
    private static SpeechEnd Say(params (double Seconds, bool Loud, bool Text)[] parts)
    {
        var end = new SpeechEnd();
        bool any = false;
        foreach (var (seconds, loud, text) in parts)
            for (double t = 0; t < seconds; t += 0.1) end.Add(0.1, loud, text, any |= text);
        return end;
    }

    [Test]
    public void AShortBreath_DoesNotEndTheTask() => Assert.That(Say((2, true, true), (1.2, false, false)).Reached, Is.False);

    [Test]
    public void Quiet_EndsTheTask() => Assert.That(Say((2, true, true), (2, false, false)).Reached);

    [Test]
    public void NoisyRoom_StillEnds() => Assert.That(Say((2, true, true), (3.7, true, false)).Reached);

    [Test]
    public void ThinkingBeforeSpeaking_IsAllowed()
    {
        Assert.That(Say((6, false, false)).Reached, Is.False);
        Assert.That(Say((8.2, false, false)).Reached);
    }

    [TestCase("Dur.", true)]
    [TestCase("dur artık", true)]
    [TestCase("Müziği durdur", false)]
    [TestCase("durumu göster", false)]
    public void OnlyAPlainStop_StopsAtOnce(string text, bool stops) => Assert.That(SpokenWords.IsStop(text), Is.EqualTo(stops));

    /// <summary>Several remarks one after another through one microphone stream, as during a task.</summary>
    [Test]
    public async Task RealRecordings_AreSplitIntoRemarks()
    {
        var folder = Environment.GetEnvironmentVariable("TOUCHDOWN_RECORDINGS");
        if (string.IsNullOrEmpty(folder) || !SpeechModel.IsInstalled(SpeechModel.DefaultFolder)) Assert.Ignore("no recordings or no model");
        using var recognizer = new TurkishRecognizer(SpeechModel.DefaultFolder);
        var sound = System.Threading.Channels.Channel.CreateUnbounded<float[]>();
        var files = Directory.GetFiles(folder!, "*.wav").Order().Where((_, i) => i is 5 or 6 or 7 or 13).ToArray();
        void Quiet(double seconds) { for (double t = 0; t < seconds; t += 0.06) sound.Writer.TryWrite(new float[960]); }
        Quiet(9);
        foreach (var file in files)
        {
            var pcm = File.ReadAllBytes(file)[44..];
            foreach (var piece in VoiceInput.ToSamples(pcm, pcm.Length).Chunk(960)) sound.Writer.TryWrite(piece);
            Quiet(2);
        }
        sound.Writer.Complete();
        var heard = new List<string>();
        await VoiceInput.SplitAsync(recognizer, sound.Reader, heard.Add, default);
        TestContext.Out.WriteLine("REMARKS " + string.Join(" | ", heard));
        Assert.That(heard, Has.Count.EqualTo(files.Length));
    }

    /// <summary>
    /// Runs only when TOUCHDOWN_RECORDINGS names a folder with 16 kHz recordings. Downloads the model from its
    /// publisher if needed and feeds the recordings in the same small pieces as the microphone.
    /// </summary>
    [Test]
    public async Task RealRecordings()
    {
        var folder = Environment.GetEnvironmentVariable("TOUCHDOWN_RECORDINGS");
        if (string.IsNullOrEmpty(folder)) Assert.Ignore("TOUCHDOWN_RECORDINGS is not set");
        using var http = new HttpClient();
        if (!SpeechModel.IsInstalled(SpeechModel.DefaultFolder))
            await SpeechModel.InstallAsync(http, SpeechModel.DefaultFolder, _ => { }, default);
        using var recognizer = new TurkishRecognizer(SpeechModel.DefaultFolder);
        foreach (var file in Directory.GetFiles(folder!, "*.wav").Order())
        {
            var pcm = File.ReadAllBytes(file)[44..];
            var samples = VoiceInput.ToSamples(pcm, pcm.Length);
            using var utterance = recognizer.Begin();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            bool early = false;
            foreach (var piece in samples.Chunk(960)) { utterance.Feed(piece); early |= utterance.End.Reached; }
            var text = utterance.Finish();
            TestContext.Out.WriteLine($"{Path.GetFileName(file)} {clock.ElapsedMilliseconds} ms{(early ? " EARLY" : "")}: {text}");
            Assert.That(text, Is.Not.Empty);
        }
    }
}
