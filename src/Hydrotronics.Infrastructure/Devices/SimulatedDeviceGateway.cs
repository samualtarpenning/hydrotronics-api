using Hydrotronics.Application.Devices;
using Hydrotronics.Domain;

namespace Hydrotronics.Infrastructure.Devices;

public sealed class SimulatedDeviceGateway : IDeviceGateway
{
    private readonly object _gate = new();
    private readonly Dictionary<int, RelayMemory> _relays = [];
    private int _tick;
    private long _uptime = 120;

    public void Restore(IEnumerable<(int RelayIndex, bool IsOn)> states)
    {
        lock (_gate)
        {
            foreach (var (index, on) in states)
            {
                _relays[index] = new RelayMemory(on, null);
            }
        }
    }

    public Task<DevicePollResult> PollAsync(DeviceEndpoint endpoint, CancellationToken cancellationToken)
    {
        if (!endpoint.Host.StartsWith("simulated://", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(DevicePollResult.Failed($"Host '{endpoint.Host}' is not a simulated device."));
        }

        lock (_gate)
        {
            Advance();
            _tick++;
            _uptime += 5;
            var rssi = -58 - (_tick % 3);
            if (endpoint.Role == DeviceRole.RelayNode)
            {
                var relays = _relays.OrderBy(pair => pair.Key).Select(pair => new RelayWire(pair.Key, pair.Value.On)).ToList();
                return Task.FromResult(new DevicePollResult(true, "sim-1.0.0", "AA:BB:CC:DD:EE:02", _uptime, rssi, "10.0.0.22", [], relays, null));
            }

            var temp = 22 + (_tick % 5 - 2);
            var humidity = 64 + (_tick % 21 - 10);
            var readings = new List<WireReading>
            {
                new("temperature", temp, "C", null),
                new("humidity", humidity, "%", null)
            };
            return Task.FromResult(new DevicePollResult(true, "sim-1.0.0", "AA:BB:CC:DD:EE:01", _uptime, rssi, "10.0.0.21", readings, [], null));
        }
    }

    public Task<RelayCommandResult> SetRelayAsync(DeviceEndpoint endpoint, int relay, bool on, int? durationSeconds, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            Advance();
            DateTimeOffset? offAt = on && durationSeconds is > 0 ? DateTimeOffset.UtcNow.AddSeconds(durationSeconds.Value) : null;
            _relays[relay] = new RelayMemory(on, offAt);
            var relays = _relays.OrderBy(pair => pair.Key).Select(pair => new RelayWire(pair.Key, pair.Value.On)).ToList();
            return Task.FromResult(new RelayCommandResult(true, on, null, relays));
        }
    }

    private void Advance()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var key in _relays.Keys.ToList())
        {
            var memory = _relays[key];
            if (memory.On && memory.OffAt is DateTimeOffset offAt && offAt <= now)
            {
                _relays[key] = new RelayMemory(false, null);
            }
        }
    }

    private readonly record struct RelayMemory(bool On, DateTimeOffset? OffAt);
}
