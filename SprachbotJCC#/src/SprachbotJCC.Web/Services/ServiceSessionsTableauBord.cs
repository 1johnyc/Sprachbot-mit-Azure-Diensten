using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using SprachbotJCC.Web.Models.Configuration;

namespace SprachbotJCC.Web.Services;

public sealed class ServiceSessionsTableauBord
{
    public const string NomCookie = "dashboard_session";

    private readonly ConcurrentDictionary<string, SessionTableauBord> _sessions = new();
    private readonly TimeSpan _dureeDeVie;
    private readonly object _verrou = new();

    public ServiceSessionsTableauBord(IOptions<ConfigurationApplication> configuration)
    {
        var minutes = configuration.Value.SessionTtlMinutes <= 0 ? 480 : configuration.Value.SessionTtlMinutes;
        _dureeDeVie = TimeSpan.FromMinutes(minutes);
    }

    public string CreerSession(string utilisateur, string motDePasse)
    {
        Nettoyer();
        var jeton = Convert.ToBase64String(Guid.NewGuid().ToByteArray())
            .Replace("+", "-")
            .Replace("/", "_")
            .TrimEnd('=');

        _sessions[jeton] = new SessionTableauBord(utilisateur, motDePasse, DateTimeOffset.UtcNow);
        return jeton;
    }

    public SessionTableauBord? ObtenirSession(string? jeton)
    {
        if (string.IsNullOrWhiteSpace(jeton))
        {
            return null;
        }

        Nettoyer();
        if (!_sessions.TryGetValue(jeton, out var session))
        {
            return null;
        }

        if (DateTimeOffset.UtcNow - session.CreeLe > _dureeDeVie)
        {
            _sessions.TryRemove(jeton, out _);
            return null;
        }

        return session;
    }

    public void SupprimerSession(string? jeton)
    {
        if (string.IsNullOrWhiteSpace(jeton))
        {
            return;
        }

        _sessions.TryRemove(jeton, out _);
    }

    private void Nettoyer()
    {
        lock (_verrou)
        {
            var limite = DateTimeOffset.UtcNow - _dureeDeVie;
            foreach (var entree in _sessions)
            {
                if (entree.Value.CreeLe < limite)
                {
                    _sessions.TryRemove(entree.Key, out _);
                }
            }
        }
    }
}

public sealed record SessionTableauBord(string Utilisateur, string MotDePasse, DateTimeOffset CreeLe);
