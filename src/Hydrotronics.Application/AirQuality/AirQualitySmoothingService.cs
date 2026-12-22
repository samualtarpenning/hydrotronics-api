namespace Hydrotronics.Application.AirQuality;

public sealed record AirQualityAdvisory(
    double? SmoothedValue,
    double? Baseline24h,
    double? PercentOfBaseline,
    string? AdvisoryState);

/// <summary>
/// Rolling-median advisory for MQ135 counts. Raw samples stay unchanged in SQLite.
/// Elevated uses hysteresis (+10% enter, +7% exit) and a 3-minute hold so labels do not flicker.
/// </summary>
public sealed class AirQualitySmoothingService
{
    public static readonly TimeSpan SmoothWindow = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan BaselineWindow = TimeSpan.FromHours(24);
    public static readonly TimeSpan BaselineReadyAfter = TimeSpan.FromHours(6);
    public static readonly TimeSpan HoldTime = TimeSpan.FromMinutes(3);
    public const double EnterElevatedPercent = 110;
    public const double ExitElevatedPercent = 107;
    public const string Calibrating = "Calibrating";
    public const string Normal = "Normal";
    public const string Elevated = "Elevated";

    private readonly object _gate = new();
    private readonly Dictionary<Guid, SensorWindow> _sensors = [];

    public void Hydrate(IEnumerable<(Guid SensorId, DateTimeOffset At, double Value)> samples, DateTimeOffset now)
    {
        lock (_gate)
        {
            _sensors.Clear();
            foreach (var sample in samples.OrderBy(item => item.At))
            {
                Window(sample.SensorId).Add(sample.At, sample.Value);
            }

            foreach (var window in _sensors.Values)
            {
                window.Trim(now);
                window.Evaluate(now, applyHold: false);
            }
        }
    }

    public bool Record(Guid sensorId, DateTimeOffset at, double value)
    {
        lock (_gate)
        {
            var window = Window(sensorId);
            var previous = window.State;
            window.Add(at, value);
            window.Trim(at);
            window.Evaluate(at, applyHold: true);
            return previous != window.State;
        }
    }

    public AirQualityAdvisory Snapshot(Guid sensorId, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_sensors.TryGetValue(sensorId, out var window))
            {
                return new AirQualityAdvisory(null, null, null, Calibrating);
            }

            window.Trim(now);
            window.Evaluate(now, applyHold: true);
            return window.ToAdvisory();
        }
    }

    public static double Median(IReadOnlyList<double> values)
    {
        if (values.Count == 0)
        {
            throw new ArgumentException("Median requires at least one value.", nameof(values));
        }

        var sorted = values.OrderBy(item => item).ToArray();
        var mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    private SensorWindow Window(Guid sensorId)
    {
        if (!_sensors.TryGetValue(sensorId, out var window))
        {
            window = new SensorWindow();
            _sensors[sensorId] = window;
        }

        return window;
    }

    private sealed class SensorWindow
    {
        private readonly List<(DateTimeOffset At, double Value)> _samples = [];
        public string State { get; private set; } = Calibrating;
        public DateTimeOffset? LastAt { get; private set; }
        private string? _pending;
        private DateTimeOffset? _pendingSince;
        private double? _smoothed;
        private double? _baseline;
        private double? _percent;

        public void Add(DateTimeOffset at, double value)
        {
            _samples.Add((at, value));
            LastAt = at;
        }

        public void Trim(DateTimeOffset now)
        {
            var cutoff = now - BaselineWindow;
            _samples.RemoveAll(item => item.At < cutoff);
        }

        public void Evaluate(DateTimeOffset now, bool applyHold)
        {
            var smooth = _samples.Where(item => item.At >= now - SmoothWindow && item.At <= now).Select(item => item.Value).ToList();
            _smoothed = smooth.Count == 0 ? null : Median(smooth);

            var baselineSamples = _samples.Where(item => item.At >= now - BaselineWindow && item.At <= now).ToList();
            var oldest = baselineSamples.Count == 0 ? (DateTimeOffset?)null : baselineSamples.Min(item => item.At);
            var ready = oldest is DateTimeOffset start && now - start >= BaselineReadyAfter;
            _baseline = ready && baselineSamples.Count > 0 ? Median(baselineSamples.Select(item => item.Value).ToList()) : null;
            _percent = _smoothed is double smoothed && _baseline is double baseline && baseline != 0
                ? smoothed / baseline * 100.0
                : null;

            var desired = DesiredState();
            if (!applyHold || State == Calibrating || desired == Calibrating)
            {
                State = desired;
                _pending = null;
                _pendingSince = null;
                return;
            }

            if (desired == State)
            {
                _pending = null;
                _pendingSince = null;
                return;
            }

            if (_pending != desired)
            {
                _pending = desired;
                _pendingSince = now;
                return;
            }

            if (_pendingSince is DateTimeOffset since && now - since >= HoldTime)
            {
                State = desired;
                _pending = null;
                _pendingSince = null;
            }
        }

        public AirQualityAdvisory ToAdvisory() => new(_smoothed, _baseline, _percent, State);

        private string DesiredState()
        {
            if (_baseline is null || _percent is null)
            {
                return Calibrating;
            }

            if (State == Elevated)
            {
                return _percent < ExitElevatedPercent ? Normal : Elevated;
            }

            return _percent >= EnterElevatedPercent ? Elevated : Normal;
        }
    }
}
