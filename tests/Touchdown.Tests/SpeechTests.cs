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

    [Test]
    public void DuringTask_EndsQuicklyAfterSpeech_AndIgnoresQuietFanNoise()
    {
        var end = new SpeechEnd(duringTask: true);
        for (double t = 0; t < 1.0; t += 0.1) end.Add(0.1, true, true, true);
        for (double t = 0; t < 1.0; t += 0.1) end.Add(0.1, false, false, true);
        Assert.That(end.Reached, Is.True);

        var noisy = new SpeechEnd(duringTask: true);
        for (double t = 0; t < 1.0; t += 0.1) noisy.Add(0.1, true, true, true);
        for (double t = 0; t < 2.1; t += 0.1) noisy.Add(0.1, true, false, true);
        Assert.That(noisy.Reached, Is.True);

        Assert.That(SpeechRecognizer.Utterance.IsSpeechLevel(0.015f, 0.02f), Is.False, "quiet room/fan hiss must not count as speech");
        Assert.That(SpeechRecognizer.Utterance.IsSpeechLevel(0.05f, 0.02f), Is.True);
    }

    [TestCase("bekle", true)]
    [TestCase("kaydır", true)]
    [TestCase("kapat", true)]
    [TestCase("eh", false)]
    [TestCase("a", false)]
    public void SingleWordSteering_AcceptsMeaningfulWords_AndDropsNoiseBlips(string text, bool accepted) =>
        Assert.That(SpokenWords.IsSteering(text), Is.EqualTo(accepted));

    [TestCase("Dur.", true)]
    [TestCase("dur artık", true)]
    [TestCase("Müziği durdur", false)]
    [TestCase("Stop.", true)]
    [TestCase("Never mind.", true)]
    [TestCase("Stop the music", false)]
    [TestCase("durumu göster", false)]
    public void OnlyAPlainStop_StopsAtOnce(string text, bool stops) => Assert.That(SpokenWords.IsStop(text), Is.EqualTo(stops));

    [TestCase("Evet.", true)]
    [TestCase("Go ahead.", true)]
    [TestCase("Tamam", false)]
    [TestCase("Evet ama önce tarihi düzelt", false)]
    public void OnlyAPlainYes_Allows(string text, bool allows) => Assert.That(SpokenWords.IsApproval(text), Is.EqualTo(allows));

    [TestCase("Bu hamle becerinizi tehlikeye atıyor.", "", TestName = "Only the PC spoke, partly misheard")]
    [TestCase("Bu hamle vezirinizi tehlikeye atıyor. Maçı analiz et artık", "Maçı analiz et artık", TestName = "The user spoke right after the PC")]
    [TestCase("Bu hamle becerinizi tehlikeye atıyor. Vezirini korumayı unutma.", "korumayı unutma.", TestName = "A word both said may be lost, the rest stays")]
    [TestCase("Vezirini korumayı unutma", "Vezirini korumayı unutma", TestName = "Only the user spoke")]
    public void TheVoiceOfThePc_IsTakenOut(string heard, string own) =>
        Assert.That(EchoText.Without(heard, "Bu hamle vezirinizi tehlikeye atıyor."), Is.EqualTo(own));

    /// <summary>Several remarks one after another through one microphone stream, as during a task.</summary>
    [Test]
    public async Task RealRecordings_AreSplitIntoRemarks()
    {
        var folder = Environment.GetEnvironmentVariable("TOUCHDOWN_RECORDINGS");
        if (string.IsNullOrEmpty(folder) || !SpeechModel.Turkish.IsInstalled) Assert.Ignore("no recordings or no model");
        using var recognizer = new SpeechRecognizer(SpeechModel.Turkish);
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
    [TestCase(Texts.Turkish, "TOUCHDOWN_RECORDINGS")]
    [TestCase(Texts.English, "TOUCHDOWN_RECORDINGS_EN")]
    public async Task RealRecordings(string language, string variable)
    {
        var folder = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrEmpty(folder)) Assert.Ignore(variable + " is not set");
        var model = SpeechModel.For(language);
        using var http = new HttpClient();
        if (!model.IsInstalled) await model.InstallAsync(http, _ => { }, default);
        using var recognizer = new SpeechRecognizer(model);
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
