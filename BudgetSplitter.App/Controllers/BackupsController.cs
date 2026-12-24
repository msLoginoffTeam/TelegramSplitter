using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BudgetSplitter.App.Controllers;

[ApiController]
[Route("api/backups")]
[Authorize(Policy = "ManualBackup")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class BackupsController(IConfiguration configuration) : ControllerBase
{
    private readonly string? _queue = configuration["Backup:Queue"];

    [HttpPost]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public IActionResult Start()
    {
        if (!Directory.Exists(_queue)) return StatusCode(503);
        var pending = Path.Combine(_queue, "pending");
        try
        {
            using var request = new FileStream(pending, FileMode.CreateNew, FileAccess.Write);
            return Accepted();
        }
        catch (IOException) when (System.IO.File.Exists(pending))
        {
            return Conflict();
        }
    }

    [HttpGet]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK)]
    public ActionResult<string> Status()
    {
        if (!Directory.Exists(_queue)) return StatusCode(503);
        if (System.IO.File.Exists(Path.Combine(_queue, "pending"))) return new JsonResult("pending");
        return new JsonResult(System.IO.File.Exists(Path.Combine(_queue, "done")) ? "done" : "failed");
    }
}
