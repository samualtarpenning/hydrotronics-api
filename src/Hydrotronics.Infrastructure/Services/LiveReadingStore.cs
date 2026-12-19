using Hydrotronics.Application.Alerts;
using Hydrotronics.Domain;

namespace Hydrotronics.Infrastructure.Services;

/// <summary>
/// Latest polled and pushed readings, kept in memory so the dashboard and
/// automation see a new sample immediately. SQLite is written from this store
/// on the hourly persist, not on every poll or push.
/// </summary>
public sealed class LiveReadingStore
{
    private static readonly TimeSpan SampleRetention = TimeSpan.FromHours(48);
    private readonly object _gate = new();
    private readonly Dictionary<Guid, SensorReading> _latestBySensor = [];
    private readonly Dictionary<(Guid DeviceId, SensorMetric Metric), SensorReading> _latestByDeviceMetric = [];
    private readonly Dictionary<Guid, SensorReading> _vpdByDevice = [];
    private readonly Dictionary<Guid, string> _errors = [];
    private readonly Dictionary<Guid, List<SensorReading>> _samplesBySensor = [];
    private readonly List<SensorReading> _samples = [];

    public void Hydrate(IEnumerable<SensorReading> readings)
    {
        lock (_gate)
        {
            foreach (var reading in readings.OrderBy(item => item.RecordedAt))
            {
                RememberUnlocked(Clone(reading), trackSample: true, replaceLatest: true);
            }
        }
    }

    public bool Record(SensorReading reading)
    {
        lock (_gate)
        {
            var previous = LatestUnlocked(reading);
            var errorChanged = reading.SensorId is Guid sensorId && _errors.Remove(sensorId);
            var changed = previous is null
                || previous.Value != reading.Value
                || previous.Quality != reading.Quality
                || errorChanged;
            RememberUnlocked(Clone(reading), trackSample: true, replaceLatest: true);
            return changed;
        }
    }

    public bool NoteError(Guid sensorId, string error)
    {
        lock (_gate)
        {
            if (_errors.TryGetValue(sensorId, out var previous) && previous == error)
            {
                return false;
            }

            _errors[sensorId] = error;
            return true;
        }
    }

    public string? ErrorFor(Guid sensorId)
    {
        lock (_gate)
        {
            return _errors.TryGetValue(sensorId, out var error) ? error : null;
        }
    }

    public SensorReading? LatestForSensor(Guid sensorId)
    {
        lock (_gate)
        {
            return _latestBySensor.TryGetValue(sensorId, out var reading) ? Clone(reading) : null;
        }
    }

    public SensorReading? LatestVpd()
    {
        lock (_gate)
        {
            return _vpdByDevice.Values.OrderByDescending(item => item.RecordedAt).Select(Clone).FirstOrDefault();
        }
    }

    public SensorReading? Latest(Guid deviceId, SensorMetric metric)
    {
        lock (_gate)
        {
            if (metric == SensorMetric.Vpd && _vpdByDevice.TryGetValue(deviceId, out var vpd))
            {
                return Clone(vpd);
            }

            return _latestByDeviceMetric.TryGetValue((deviceId, metric), out var reading) ? Clone(reading) : null;
        }
    }

    public SensorReading? LatestMetric(SensorMetric metric)
    {
        lock (_gate)
        {
            return _latestByDeviceMetric.Values
                .Where(item => item.Metric == metric)
                .Concat(metric == SensorMetric.Vpd ? _vpdByDevice.Values : [])
                .OrderByDescending(item => item.RecordedAt)
                .Select(Clone)
                .FirstOrDefault();
        }
    }

    public IReadOnlyList<SensorReading> LatestSnapshot()
    {
        lock (_gate)
        {
            return _latestBySensor.Values.Concat(_vpdByDevice.Values).Select(Clone).ToList();
        }
    }

    public IReadOnlyList<SensorReading> SamplesSince(DateTimeOffset since)
    {
        lock (_gate)
        {
            return _samples.Where(item => item.RecordedAt >= since).Select(Clone).ToList();
        }
    }

    public IReadOnlyList<SamplePoint> ValidSamples(Guid sensorId, DateTimeOffset? from = null, DateTimeOffset? to = null)
    {
        lock (_gate)
        {
            if (!_samplesBySensor.TryGetValue(sensorId, out var samples))
            {
                return [];
            }

            return samples
                .Where(item => item.Quality == ReadingQuality.Valid
                    && (from is null || item.RecordedAt >= from)
                    && (to is null || item.RecordedAt <= to))
                .Select(item => new SamplePoint(item.RecordedAt, item.Value))
                .ToList();
        }
    }

    public IReadOnlyList<SamplePoint> RateBaseline(Guid sensorId, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_samplesBySensor.TryGetValue(sensorId, out var samples))
            {
                return [];
            }

            var valid = samples.Where(item => item.Quality == ReadingQuality.Valid && item.RecordedAt < now).OrderBy(item => item.RecordedAt).ToList();
            if (valid.Count == 0)
            {
                return [];
            }

            var windowStart = now - SensorFaultDetector.MinimumRateWindow;
            var baseline = valid.LastOrDefault(item => item.RecordedAt <= windowStart) ?? valid[0];
            return [new SamplePoint(baseline.RecordedAt, baseline.Value)];
        }
    }

    public DateTimeOffset? LastValidUtc()
    {
        lock (_gate)
        {
            return _latestBySensor.Values
                .Where(item => item.Quality != ReadingQuality.SensorFault)
                .Select(item => (DateTimeOffset?)item.RecordedAt)
                .Concat(_vpdByDevice.Values.Select(item => (DateTimeOffset?)item.RecordedAt))
                .DefaultIfEmpty()
                .Max();
        }
    }

    public void Trim(DateTimeOffset now)
    {
        lock (_gate)
        {
            var cutoff = now - SampleRetention;
            _samples.RemoveAll(item => item.RecordedAt < cutoff);
            foreach (var sensorId in _samplesBySensor.Keys.ToList())
            {
                _samplesBySensor[sensorId].RemoveAll(item => item.RecordedAt < cutoff);
                if (_samplesBySensor[sensorId].Count == 0)
                {
                    _samplesBySensor.Remove(sensorId);
                }
            }
        }
    }

    private SensorReading? LatestUnlocked(SensorReading reading)
    {
        if (reading.Metric == SensorMetric.Vpd)
        {
            return _vpdByDevice.TryGetValue(reading.DeviceId, out var vpd) ? vpd : null;
        }

        if (reading.SensorId is Guid sensorId && _latestBySensor.TryGetValue(sensorId, out var bySensor))
        {
            return bySensor;
        }

        return _latestByDeviceMetric.TryGetValue((reading.DeviceId, reading.Metric), out var byMetric) ? byMetric : null;
    }

    private void RememberUnlocked(SensorReading reading, bool trackSample, bool replaceLatest)
    {
        if (replaceLatest)
        {
            if (reading.Metric == SensorMetric.Vpd)
            {
                _vpdByDevice[reading.DeviceId] = reading;
            }
            else
            {
                _latestByDeviceMetric[(reading.DeviceId, reading.Metric)] = reading;
                if (reading.SensorId is Guid sensorId)
                {
                    _latestBySensor[sensorId] = reading;
                }
            }
        }

        if (!trackSample)
        {
            return;
        }

        _samples.Add(reading);
        if (reading.SensorId is Guid id)
        {
            if (!_samplesBySensor.TryGetValue(id, out var list))
            {
                list = [];
                _samplesBySensor[id] = list;
            }

            list.Add(reading);
        }
    }

    private static SensorReading Clone(SensorReading reading) => new()
    {
        Id = reading.Id,
        DeviceId = reading.DeviceId,
        SensorId = reading.SensorId,
        Metric = reading.Metric,
        Value = reading.Value,
        Unit = reading.Unit,
        RecordedAt = reading.RecordedAt,
        Source = reading.Source,
        Quality = reading.Quality
    };
}
