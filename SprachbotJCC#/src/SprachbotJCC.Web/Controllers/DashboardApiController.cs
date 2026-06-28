using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SprachbotJCC.Web.Models;
using SprachbotJCC.Web.Models.Configuration;
using SprachbotJCC.Web.Services;

namespace SprachbotJCC.Web.Controllers;

[ApiController]
public sealed class DashboardApiController : ControleurBaseTableauBord
{
    public DashboardApiController(
        ServiceSessionsTableauBord sessionsTableauBord,
        ServiceSQLUtilisateurs serviceSqlUtilisateurs,
        IOptions<ConfigurationApplication> configurationApplication)
        : base(sessionsTableauBord, serviceSqlUtilisateurs, configurationApplication)
    {
    }

    [HttpPost("/api/dashboard/login")]
    public async Task<IActionResult> SeConnecter([FromBody] JsonElement corps, CancellationToken annulation)
    {
        if (!ServiceSqlUtilisateurs.EstConfigurePourTableauBord())
        {
            return StatusCode(503, new { error = "Database server is not configured on the server." });
        }

        var username = corps.TryGetProperty("username", out var utilisateurElement) ? utilisateurElement.GetString()?.Trim() : string.Empty;
        var password = corps.TryGetProperty("password", out var motDePasseElement) ? motDePasseElement.GetString() : string.Empty;

        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        {
            return BadRequest(new { error = "Username and password are required." });
        }

        try
        {
            await ServiceSqlUtilisateurs.VerifierConnexionAsync(username!, password!, annulation).ConfigureAwait(false);
        }
        catch (ExceptionInscriptionUtilisateur exception)
        {
            return StatusCode(exception.StatusCode, new { error = exception.MessageLisible });
        }

        var jeton = SessionsTableauBord.CreerSession(username!, password!);
        EcrireCookieSession(Response, jeton);
        return Ok(new { authenticated = true, username });
    }

    [HttpPost("/api/dashboard/logout")]
    public IActionResult SeDeconnecter()
    {
        SessionsTableauBord.SupprimerSession(Request.Cookies[ServiceSessionsTableauBord.NomCookie]);
        SupprimerCookieSession(Response);
        return Ok(new { authenticated = false });
    }

    [HttpGet("/api/dashboard/session")]
    public IActionResult Session()
    {
        var session = ObtenirSession();
        return Ok(new
        {
            authenticated = session is not null,
            username = session?.Utilisateur,
            databaseConfigured = ServiceSqlUtilisateurs.EstConfigurePourTableauBord()
        });
    }
}
