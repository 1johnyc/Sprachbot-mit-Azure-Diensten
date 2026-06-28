using Microsoft.AspNetCore.Mvc;
using SprachbotJCC.Web.Services;

namespace SprachbotJCC.Web.Controllers;

[ApiController]
public sealed class VoixController : ControllerBase
{
    private readonly ServiceAzureVoiceLive _serviceAzureVoiceLive;

    public VoixController(ServiceAzureVoiceLive serviceAzureVoiceLive)
    {
        _serviceAzureVoiceLive = serviceAzureVoiceLive;
    }

    [HttpGet("/voice/config")]
    public IActionResult Config()
    {
        return Ok(_serviceAzureVoiceLive.ObtenirConfigurationPublique());
    }
}
