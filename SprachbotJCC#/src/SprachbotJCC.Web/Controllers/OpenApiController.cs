using Microsoft.AspNetCore.Mvc;
using SprachbotJCC.Web.Services;

namespace SprachbotJCC.Web.Controllers;

[ApiController]
public sealed class OpenApiController : ControllerBase
{
    private readonly ServiceOpenApiInscription _serviceOpenApiInscription;

    public OpenApiController(ServiceOpenApiInscription serviceOpenApiInscription)
    {
        _serviceOpenApiInscription = serviceOpenApiInscription;
    }

    [HttpGet("/openapi/register-user.json")]
    public IActionResult SpecJson()
    {
        return Content(_serviceOpenApiInscription.ChargerSpecJson(), "application/json");
    }

    [HttpGet("/openapi/register-user.yaml")]
    public IActionResult SpecYaml()
    {
        return Content(_serviceOpenApiInscription.ChargerSpecYaml(), "application/yaml");
    }
}
