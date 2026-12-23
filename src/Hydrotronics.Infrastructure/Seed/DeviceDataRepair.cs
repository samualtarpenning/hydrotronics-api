using System.Text.Json;
using Hydrotronics.Application.Devices;
using Hydrotronics.Domain;
using Hydrotronics.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hydrotronics.Infrastructure.Seed;

public static class DeviceDataRepair
{
    public static async Task RepairAsync(HydrotronicsDbContext db, ILogger logger, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var devices = await db.Devices.Include(device => device.Actuators).ToListAsync(cancellationToken);
        var hostRepairs = 0;
        foreach (var device in devices)
        {
            if (DeviceHost.TryNormalize(device.Host, out var normalized, out var error))
            {
                if (!string.Equals(device.Host, normalized, StringComparison.Ordinal))
                {
                    logger.LogInformation(
                        "Repaired device {DeviceId} ({Name}) host from '{OldHost}' to '{NewHost}'.",
                        device.Id,
                        device.Name,
                        device.Host,
                        normalized);
                    device.Host = normalized;
                    device.UpdatedAt = now;
                    hostRepairs++;
                }
            }
            else
            {
                logger.LogWarning(
                    "Device {DeviceId} ({Name}) host '{Host}' is invalid and was left unchanged: {Error}",
                    device.Id,
                    device.Name,
                    device.Host,
                    error);
            }
        }

        if (hostRepairs > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        foreach (var device in devices.Where(item => item.Role is DeviceRole.RelayNode or DeviceRole.Combined))
        {
            await RepairRelayBoardAsync(db, device, logger, now, cancellationToken);
        }
    }

    private static async Task RepairRelayBoardAsync(
        HydrotronicsDbContext db,
        Device device,
        ILogger logger,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var capabilities = ReadCapabilities(device.CapabilitiesJson);
        var standard = device.Actuators
            .Where(actuator => actuator.Kind is ActuatorKind.Light or ActuatorKind.Pump or ActuatorKind.Fan or ActuatorKind.Exhaust)
            .ToList();
        if (!ActuatorCapabilities.IncludesRelayCapability(capabilities) && standard.Count == 0)
        {
            return;
        }

        var actuators = device.Actuators.DistinctBy(actuator => actuator.Id).ToList();
        var originals = actuators.ToDictionary(actuator => actuator.Id, actuator => actuator.RelayIndex);
        var needsRemap = standard.Any(actuator => actuator.RelayIndex != ActuatorCapabilities.RelayIndex(actuator.Kind));
        if (needsRemap)
        {
            var temp = 100;
            foreach (var actuator in actuators)
            {
                actuator.RelayIndex = temp++;
            }

            await db.SaveChangesAsync(cancellationToken);

            foreach (var actuator in actuators)
            {
                var next = actuator.Kind is ActuatorKind.Light or ActuatorKind.Pump or ActuatorKind.Fan or ActuatorKind.Exhaust
                    ? ActuatorCapabilities.RelayIndex(actuator.Kind)
                    : originals[actuator.Id];
                if (originals[actuator.Id] != next)
                {
                    logger.LogInformation(
                        "Repaired actuator {ActuatorId} ({Name}, {Kind}) on device {DeviceId} RelayIndex {OldIndex} -> {NewIndex}.",
                        actuator.Id,
                        actuator.Name,
                        actuator.Kind,
                        device.Id,
                        originals[actuator.Id],
                        next);
                }

                actuator.RelayIndex = next;
            }

            device.UpdatedAt = now;
            await db.SaveChangesAsync(cancellationToken);
        }

        var hasLight = device.Actuators.Any(actuator => actuator.Kind == ActuatorKind.Light);
        if (hasLight || !ActuatorCapabilities.IncludesLight(capabilities))
        {
            return;
        }

        if (device.Actuators.Any(actuator => actuator.RelayIndex == ActuatorCapabilities.RelayIndex(ActuatorKind.Light)))
        {
            logger.LogWarning(
                "Device {DeviceId} ({Name}) is missing a Light actuator, but relay index 0 is already in use. Light was not inserted.",
                device.Id,
                device.Name);
            return;
        }

        var light = new Actuator
        {
            Id = Guid.NewGuid(),
            DeviceId = device.Id,
            Kind = ActuatorKind.Light,
            Name = ActuatorCapabilities.DefaultName(ActuatorKind.Light),
            RelayIndex = ActuatorCapabilities.RelayIndex(ActuatorKind.Light),
            IsOn = false
        };
        db.Actuators.Add(light);
        device.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation(
            "Inserted missing Light actuator {ActuatorId} at relay index 0 on device {DeviceId} ({Name}).",
            light.Id,
            device.Id,
            device.Name);
    }

    private static List<string> ReadCapabilities(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
