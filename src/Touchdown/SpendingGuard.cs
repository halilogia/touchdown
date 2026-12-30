using System.Globalization;
using System.Text.Json;

namespace Touchdown;

/// <summary>
/// Persists daily API spending in JSON and checks the daily budget limit.
/// </summary>
public sealed class SpendingGuard
{
    public const double DefaultDailyLimitUsd = 5.0;
    private const int RetentionDays = 90;
    private const string DayFormat = "yyyy-MM-dd";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly object _lock = new();
    private readonly string _filePath;
    private readonly Func<DateOnly> _today;
    private readonly Dictionary<string, double> _daily = new(StringComparer.Ordinal);

    public SpendingGuard() : this(Path.Combine(KeyStore.Folder, "spend.json"), null) { }

    public SpendingGuard(string filePath, Func<DateOnly>? today = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
        _today = today ?? (() => DateOnly.FromDateTime(DateTime.Now));
        Load();
    }

    public void Record(double usd)
    {
        if (!double.IsFinite(usd) || usd <= 0) return;

        lock (_lock)
        {
            var today = _today();
            var key = FormatDay(today);
            _daily[key] = _daily.GetValueOrDefault(key, 0.0) + usd;
            PruneOlderThan(today.AddDays(-RetentionDays));
            Save();
        }
    }

    public double TodaySpend()
    {
        lock (_lock)
        {
            return _daily.GetValueOrDefault(FormatDay(_today()), 0.0);
        }
    }

    public double TotalSpend(int days = 30)
    {
        if (days <= 0) return 0.0;

        lock (_lock)
        {
            var today = _today();
            var cutoff = today.AddDays(-(days - 1));
            double sum = 0.0;
            foreach (var (key, value) in _daily)
            {
                if (TryParseDay(key, out var day) && day >= cutoff && day <= today && double.IsFinite(value) && value > 0)
                    sum += value;
            }
            return sum;
        }
    }

    public bool IsDailyLimitReached(double dailyLimitUsd, double extraAllowedToday = 0)
    {
        if (!double.IsFinite(dailyLimitUsd) || dailyLimitUsd <= 0) return false;
        double extra = double.IsFinite(extraAllowedToday) && extraAllowedToday > 0 ? extraAllowedToday : 0.0;
        return TodaySpend() >= dailyLimitUsd + extra;
    }

    public static string DailyLimitMessage(double todaySpendUsd, double dailyLimitUsd)
    {
        var spent = FormatUsd(todaySpendUsd);
        var limit = FormatUsd(dailyLimitUsd);
        return T(
            $"Günlük harcama sınırına ulaşıldı ({spent} / {limit}).",
            $"Daily spending limit reached ({spent} / {limit}).");
    }

    private void Load()
    {
        lock (_lock)
        {
            _daily.Clear();
            try
            {
                if (!File.Exists(_filePath)) return;
                var json = File.ReadAllText(_filePath);
                if (string.IsNullOrWhiteSpace(json)) return;
                var parsed = JsonSerializer.Deserialize<Dictionary<string, double>>(json);
                if (parsed is null) return;
                foreach (var (key, value) in parsed)
                {
                    if (TryParseDay(key, out _) && double.IsFinite(value) && value > 0)
                        _daily[key] = value;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                _daily.Clear();
            }
        }
    }

    private void PruneOlderThan(DateOnly cutoff)
    {
        List<string>? expired = null;
        foreach (var key in _daily.Keys)
        {
            if (!TryParseDay(key, out var day) || day < cutoff)
            {
                expired ??= [];
                expired.Add(key);
            }
        }

        if (expired is null) return;
        foreach (var key in expired) _daily.Remove(key);
    }

    private void Save()
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tmp = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(_daily, JsonOptions);
            File.WriteAllText(tmp, json);
            File.Move(tmp, _filePath, true);
        }
        catch
        {
            try
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
            catch (IOException) { }
            throw;
        }
    }

    private static string FormatDay(DateOnly day) => day.ToString(DayFormat, CultureInfo.InvariantCulture);

    private static bool TryParseDay(string key, out DateOnly day) =>
        DateOnly.TryParseExact(key, DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out day);

    private static string FormatUsd(double usd)
    {
        double value = double.IsFinite(usd) && usd > 0 ? usd : 0.0;
        return string.Format(CultureInfo.InvariantCulture, "${0:F2}", value);
    }
}
