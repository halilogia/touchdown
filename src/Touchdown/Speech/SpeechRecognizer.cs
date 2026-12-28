using SherpaOnnx;

namespace Touchdown.Speech;

/// <summary>Turns 16 kHz mono sound into text while it is spoken. Everything runs on this PC.</summary>
internal sealed class SpeechRecognizer : IDisposable
{
    public const int SampleRate = 16_000;
    private readonly OnlineRecognizer _recognizer;

    public SpeechRecognizer(SpeechModel model)
    {
        string Part(string name) => Path.Combine(model.Folder, name + model.Ending);
        var config = new OnlineRecognizerConfig();
        config.FeatConfig.SampleRate = SampleRate;
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Transducer.Encoder = Part("encoder");
        config.ModelConfig.Transducer.Decoder = Part("decoder");
        config.ModelConfig.Transducer.Joiner = Part("joiner");
        config.ModelConfig.Tokens = Path.Combine(model.Folder, "tokens.txt");
        config.ModelConfig.NumThreads = 1;
        config.ModelConfig.Provider = "cpu";
        config.DecodingMethod = "modified_beam_search";
        config.MaxActivePaths = 4;
        config.EnableEndpoint = 0;
        _recognizer = new OnlineRecognizer(config);
    }

    /// <param name="duringTask">Short remarks end sooner, and long silence is normal.</param>
    public Utterance Begin(bool duringTask = false, int sampleRate = SampleRate) => new(_recognizer, duringTask, sampleRate);
    public void Dispose() => _recognizer.Dispose();

    /// <summary>One spoken task.</summary>
    internal sealed class Utterance(OnlineRecognizer recognizer, bool duringTask, int sampleRate) : IDisposable
    {
        private const float TargetPeak = 0.5f, MaxGain = 8f;
        private readonly OnlineStream _stream = recognizer.CreateStream();
        private float _peak = 0.15f;

        public SpeechEnd End { get; } = new(duringTask);
        public string Text { get; private set; } = "";
        /// <summary>How loud the last piece was, from 0 to 1.</summary>
        public float Level { get; private set; }

        internal static bool IsSpeechLevel(float loudest, float peak) => loudest > Math.Max(peak * 0.25f, 0.03f);

        public void Feed(float[] samples)
        {
            float loudest = 0;
            foreach (var s in samples) loudest = Math.Max(loudest, Math.Abs(s));
            // Quiet microphones lose words, so speech is raised toward one level using the recent peak.
            _peak = Math.Max(Math.Max(loudest, _peak * MathF.Pow(0.97f, (float)samples.Length / sampleRate)), 0.02f);
            float gain = Math.Min(MaxGain, TargetPeak / _peak);
            Level = Math.Min(1, loudest * gain / TargetPeak);
            _stream.AcceptWaveform(sampleRate, Array.ConvertAll(samples, s => s * gain));
            bool newText = Decode();
            End.Add((double)samples.Length / sampleRate, IsSpeechLevel(loudest, _peak), newText, Text.Length > 0);
        }

        public string Finish()
        {
            // The model hears ahead before it writes; without silence at the end the last word is lost.
            _stream.AcceptWaveform(sampleRate, new float[2 * sampleRate]);
            _stream.InputFinished();
            Decode();
            return Text;
        }

        private bool Decode()
        {
            while (recognizer.IsReady(_stream)) recognizer.Decode(_stream);
            var text = (recognizer.GetResult(_stream).Text ?? "").Trim();
            if (text == Text) return false;
            Text = text;
            return true;
        }

        public void Dispose() => _stream.Dispose();
    }
}

/// <summary>Decides when the user has finished speaking.</summary>
internal sealed class SpeechEnd(bool duringTask = false)
{
    // Long tasks are said with pauses for thought, so a short breath must not start the task.
    private readonly double _quietAfterSpeech = duringTask ? 0.9 : 1.8;
    private readonly double _unchangedText = duringTask ? 0.5 : 0.8;
    private readonly double _noisyRoom = duringTask ? 2.0 : 3.5;
    private const double NothingSaid = 8, Longest = 60;
    private double _time, _lastLoud, _lastText;
    private bool _hasText;

    public bool Reached => _time >= Longest || (_hasText
        ? (_time - _lastLoud >= _quietAfterSpeech && _time - _lastText >= _unchangedText) || _time - _lastText >= _noisyRoom
        // During a task the round starts over here, which must not cut into words that just began.
        : _time >= NothingSaid && (!duringTask || _time - _lastLoud >= 1));

    /// <summary>The model writes in pieces ("dur" + "umu"), so a word counts only after it stood for a moment.</summary>
    public bool TextSettled => _hasText && _time - _lastText >= 0.4;

    public void Add(double seconds, bool loud, bool newText, bool hasText)
    {
        _time += seconds;
        if (loud) _lastLoud = _time;
        if (newText) _lastText = _time;
        _hasText = hasText;
    }
}
