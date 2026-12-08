using HydrotronicsApi.Garden;
using HydrotronicsApi.Models;
using Microsoft.AspNetCore.Mvc;

namespace HydrotronicsApi.Controllers;

[ApiController]
[Route("garden")]
public sealed class GardenController : ControllerBase
{
    private readonly GardenEngine _garden;

    public GardenController(GardenEngine garden) => _garden = garden;

    [HttpGet]
    public ActionResult<GardenSnapshot> Get() => _garden.Snapshot();

    /// <summary>Kiosk WaterLevel. Starts the pump for one pocket.</summary>
    [HttpPost("levels/{levelId}/water")]
    public ActionResult<GardenSnapshot> Water(string levelId)
    {
        var snapshot = _garden.Water(levelId);
        return snapshot is null ? UnknownPocket(levelId) : snapshot;
    }

    /// <summary>Kiosk StopPump.</summary>
    [HttpPost("pump/stop")]
    public ActionResult<GardenSnapshot> StopPump() => _garden.StopPump();

    /// <summary>Kiosk SetLight.</summary>
    [HttpPost("levels/{levelId}/light")]
    public ActionResult<GardenSnapshot> SetLight(string levelId, [FromBody] LightCommand command)
    {
        var snapshot = _garden.SetLight(levelId, command.On);
        return snapshot is null ? UnknownPocket(levelId) : snapshot;
    }

    private NotFoundObjectResult UnknownPocket(string levelId) =>
        NotFound(new { error = $"Unknown pocket '{levelId}'." });
}

public sealed record LightCommand(bool On);
