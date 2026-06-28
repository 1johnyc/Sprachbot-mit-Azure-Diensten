using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SprachbotJCC.Web.Models.Configuration;
using SprachbotJCC.Web.Services;

namespace SprachbotJCC.Web.Controllers;

public abstract class ControleurBaseTableauBord : Controller
{
    protected ControleurBaseTableauBord(
        ServiceSessionsTableauBord sessionsTableauBord,
        ServiceSQLUtilisateurs serviceSqlUtilisateurs,
        IOptions<ConfigurationApplication> configurationApplication)
    {
        SessionsTableauBord = sessionsTableauBord;
        ServiceSqlUtilisateurs = serviceSqlUtilisateurs;
        ConfigurationApplication = configurationApplication;
    }

    protected ServiceSessionsTableauBord SessionsTableauBord { get; }

    protected ServiceSQLUtilisateurs ServiceSqlUtilisateurs { get; }

    protected IOptions<ConfigurationApplication> ConfigurationApplication { get; }

    protected SessionTableauBord? ObtenirSession()
    {
        return SessionsTableauBord.ObtenirSession(Request.Cookies[ServiceSessionsTableauBord.NomCookie]);
    }

    protected void EcrireCookieSession(HttpResponse response, string jeton)
    {
        var cookieSecure = ConfigurationApplication.Value.CookieSecure;

        // Prefer neutral app variable, keep Flask name as compatibility fallback.
        var viaEnv = Environment.GetEnvironmentVariable("APP_COOKIE_SECURE")?.Trim().ToLowerInvariant()
            ?? Environment.GetEnvironmentVariable("COOKIE_SECURE")?.Trim().ToLowerInvariant()
            ?? Environment.GetEnvironmentVariable("FLASK_COOKIE_SECURE")?.Trim().ToLowerInvariant();
        if (viaEnv is "1" or "true" or "yes")
        {
            cookieSecure = true;
        }
        else if (viaEnv is "0" or "false" or "no")
        {
            cookieSecure = false;
        }

        var ttl = ConfigurationApplication.Value.SessionTtlMinutes <= 0 ? 480 : ConfigurationApplication.Value.SessionTtlMinutes;

        response.Cookies.Append(
            ServiceSessionsTableauBord.NomCookie,
            jeton,
            new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = cookieSecure || Request.IsHttps,
                Path = "/",
                MaxAge = TimeSpan.FromMinutes(ttl)
            });
    }

    protected void SupprimerCookieSession(HttpResponse response)
    {
        response.Cookies.Delete(ServiceSessionsTableauBord.NomCookie, new CookieOptions { Path = "/" });
    }

    protected ActionResult ReponseNonAutorisee() => Unauthorized(new { error = "Unauthorized" });
}
