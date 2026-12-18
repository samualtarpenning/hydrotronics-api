using Hydrotronics.Application.Contracts;

namespace Hydrotronics.Infrastructure.Devices;

public sealed class DiscoveryInbox
{
    private readonly object _gate = new();
    private readonly List<DiscoverySightingDto> _sightings = [];

    public DiscoveryInbox(bool enabled)
    {
        Enabled = enabled;
    }

    public bool Enabled { get; }

    public void Note(string source, string payload)
    {
        lock (_gate)
        {
            _sightings.Insert(0, new DiscoverySightingDto
            {
                Source = source,
                Payload = payload.Length > 300 ? payload[..300] : payload,
                SeenAt = DateTimeOffset.UtcNow
            });
            if (_sightings.Count > 20)
            {
                _sightings.RemoveAt(_sightings.Count - 1);
            }
        }
    }

    public DiscoveryDto Snapshot()
    {
        lock (_gate)
        {
            return new DiscoveryDto
            {
                Enabled = Enabled,
                Status = "stub",
                Message = Enabled
                    ? "UDP listener is a stub. Sightings are not turned into devices."
                    : "Discovery is disabled. Set Hydrotronics:DiscoveryEnabled to listen for a future mDNS/UDP beacon. Hydroponics:DiscoveryEnabled is still accepted.",
                Sightings = _sightings.ToList()
            };
        }
    }
}
