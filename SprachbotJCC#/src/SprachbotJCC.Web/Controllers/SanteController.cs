using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SprachbotJCC.Web.Models.Configuration;
using SprachbotJCC.Web.Services;

namespace SprachbotJCC.Web.Controllers;

[ApiController]
public sealed class SanteController : ControllerBase
{
    private readonly ServiceAzureFoundry _serviceAzureFoundry;
    private readonly ServiceAzureVoiceLive _serviceAzureVoiceLive;
    private readonly ServiceSQLUtilisateurs _serviceSqlUtilisateurs;
    private readonly ServiceOpenApiInscription _serviceOpenApiInscription;

    public SanteController(
        ServiceAzureFoundry serviceAzureFoundry,
        ServiceAzureVoiceLive serviceAzureVoiceLive,
        ServiceSQLUtilisateurs serviceSqlUtilisateurs,
        ServiceOpenApiInscription serviceOpenApiInscription)
    {
        _serviceAzureFoundry = serviceAzureFoundry;
        _serviceAzureVoiceLive = serviceAzureVoiceLive;
        _serviceSqlUtilisateurs = serviceSqlUtilisateurs;
        _serviceOpenApiInscription = serviceOpenApiInscription;
    }

    [HttpGet("/health")]
    public IActionResult Health()
    {
        return Ok(new
        {
            status = "ok",
            message = "ASP.NET Core server is running",
            foundryConfigured = _serviceAzureFoundry.EstConfigure(),
            voiceConfigured = _serviceAzureVoiceLive.EstConfigure(),
            sqlConfigured = _serviceSqlUtilisateurs.EstConfigure(),
            dashboardBuilt = true,
            backendPublicUrl = string.IsNullOrWhiteSpace(_serviceOpenApiInscription.ObtenirUrlPublique()) ? null : _serviceOpenApiInscription.ObtenirUrlPublique(),
            registrationOpenApi = "/openapi/register-user.json",
            routes = new
            {
                chat = "/",
                dashboard = "/dashboard/",
                health = "/health"
            }
        });
    }
}
