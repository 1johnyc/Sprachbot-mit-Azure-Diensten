using Azure.AI.Extensions.OpenAI;
using Azure.AI.Projects;
using Azure.Identity;
using Microsoft.Extensions.Options;
using OpenAI.Responses;
using SprachbotJCC.Web.Models.Configuration;
using System.IO;

#pragma warning disable OPENAI001

namespace SprachbotJCC.Web.Services;

/// <summary>
/// SERVICE: AZURE FOUNDRY AI AGENT
/// 
/// Zweck: Kommuniziert mit dem Azure Foundry AI Agent für Konversationen
/// Der Agent verarbeitet Benutzerfragen und führt Registrierungsdialoge durch
/// 
/// Hauptfunktionen:
/// - PoserQuestionAsync: Sendet eine Frage an den Agent und erhält eine Antwort
/// - Lazy-Initialization: Der AI-Client wird erst beim ersten Aufruf erstellt
/// - Thread-safe: Verwendet Lock-Mechanismus für sichere Parallelisierung
/// 
/// Abhängigkeiten:
/// - Azure.AI.Projects für Agent-API
/// - Azure.Identity für AAD-Authentifizierung
/// - Konfiguration: Foundry:Endpoint, Foundry:AgentName
/// </summary>
public sealed class ServiceAzureFoundry
{
    // ============================================
    // PRIVATE FELDER
    // ============================================
    
    // Gespeicherte Konfigurationseinstellungen (Endpoint, Agent-Name, etc.)
    private readonly ConfigurationFoundry _configuration;

    private readonly ILogger<ServiceAzureFoundry> _logger;
    
    // Azure AD Authentifizierungs-Anmeldedaten (DefaultAzureCredential)
    private readonly DefaultAzureCredential _credential;
    
    // Lock-Objekt für Thread-sichere Lazy-Initialization
    private readonly object _verrou = new();
    
    // Lazy-initialisiertier Azure AI Project Client (Null bis erste Verwendung)
    private AIProjectClient? _projectClient;
    
    // Lazy-initialisierter Response Client (Null bis erste Verwendung)
    private ProjectResponsesClient? _responsesClient;

    private const string FallbackMessage = "Der KI-Dienst ist momentan ausgelastet oder nicht erreichbar. Bitte versuche es in wenigen Sekunden erneut.";

    
    // ============================================
    // CONSTRUCTOR
    // ============================================
    
    /// <summary>
    /// Initialisiert den Service mit Konfigurationseinstellungen
    /// Parameter werden via Dependency Injection injiziert
    /// </summary>
    public ServiceAzureFoundry(IOptions<ConfigurationFoundry> configuration, ILogger<ServiceAzureFoundry> logger)
    {
        _configuration = configuration.Value;
        _logger = logger;
        _credential = new DefaultAzureCredential();
    }

    // ============================================
    // PUBLIC METHODEN
    // ============================================

    /// <summary>
    /// Prüft, ob der Azure Foundry Agent konfiguriert ist
    /// 
    /// Rückgabe:
    /// - true: Endpoint und AgentName sind gesetzt
    /// - false: Konfiguration ist unvollständig
    /// </summary>
    public bool EstConfigure()
    {
        return !string.IsNullOrWhiteSpace(ObtenirEndpoint())
            && !string.IsNullOrWhiteSpace(ObtenirNomAgent());
    }

    /// <summary>
    /// Sendet eine Frage an den Azure Foundry AI Agent und erhält eine Antwort
    /// 
    /// Parameter:
    /// - message: Die Benutzerfrage oder Aussage
    /// - historique: Optional - bisherige Konversation als Liste von {role, content}
    /// - annulation: CancellationToken für Abbruch
    /// 
    /// Rückgabe: KI-generierte Antwort als String
    /// 
    /// Exceptions:
    /// - InvalidOperationException: Wenn nicht konfiguriert oder leere Antwort
    /// </summary>
    public async Task<string> PoserQuestionAsync(string message, IReadOnlyList<Dictionary<string, string>>? historique = null, CancellationToken annulation = default)
    {
        // Prüfe Konfiguration
        if (!EstConfigure())
        {
            throw new InvalidOperationException(
                "Foundry ist nicht konfiguriert. Setze Foundry:Endpoint (oder AZURE_AI_ENDPOINT) und Foundry:AgentName (oder AZURE_EXISTING_AGENT_NAME)."
            );
        }

        // Hole den Response Client (lazy-initialized)
        var client = ObtenirClientResponses();
        
        // Konstruiere den Prompt aus Nachricht + Historik
        var prompt = ConstruirePrompt(message, historique);

        var retryCount = Math.Clamp(_configuration.ChatRetryCount, 0, 5);
        var timeoutSeconds = Math.Clamp(_configuration.ChatTimeoutSeconds, 10, 180);
        Exception? derniereException = null;

        for (var tentative = 0; tentative <= retryCount; tentative++)
        {
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(annulation, timeoutCts.Token);

            try
            {
                // Sende an Azure Foundry und warte auf Antwort
                ResponseResult resultat = await Task.Run(() =>
                    client.CreateResponse(prompt, cancellationToken: linkedCts.Token), linkedCts.Token).ConfigureAwait(false);

                // Extrahiere den Text aus dem Response
                var texte = resultat.GetOutputText()?.Trim();
                if (!string.IsNullOrWhiteSpace(texte))
                {
                    return texte;
                }

                // Leere Antwort wird als temporärer Fehler behandelt, damit Retry greifen kann
                throw new InvalidOperationException("Foundry hat eine leere Antwort zurückgegeben.");
            }
            catch (OperationCanceledException) when (annulation.IsCancellationRequested)
            {
                throw;
            }
            catch (CredentialUnavailableException exception)
            {
                derniereException = exception;
                _logger.LogWarning(exception, "Foundry credential unavailable on attempt {Attempt}/{Total}", tentative + 1, retryCount + 1);
            }
            catch (AuthenticationFailedException exception)
            {
                derniereException = exception;
                _logger.LogWarning(exception, "Foundry authentication failed on attempt {Attempt}/{Total}", tentative + 1, retryCount + 1);
            }
            catch (HttpRequestException exception)
            {
                derniereException = exception;
                _logger.LogWarning(exception, "Foundry network error on attempt {Attempt}/{Total}", tentative + 1, retryCount + 1);
            }
            catch (IOException exception)
            {
                derniereException = exception;
                _logger.LogWarning(exception, "Foundry IO error on attempt {Attempt}/{Total}", tentative + 1, retryCount + 1);
            }
            catch (TaskCanceledException exception)
            {
                derniereException = exception;
                _logger.LogWarning(exception, "Foundry timeout on attempt {Attempt}/{Total}", tentative + 1, retryCount + 1);
            }
            catch (InvalidOperationException exception)
            {
                derniereException = exception;
                _logger.LogWarning(exception, "Foundry empty/invalid response on attempt {Attempt}/{Total}", tentative + 1, retryCount + 1);
            }
            catch (System.ClientModel.ClientResultException exception)
            {
                derniereException = exception;
                _logger.LogWarning(exception, "Foundry service returned HTTP {Status} on attempt {Attempt}/{Total}", exception.Status, tentative + 1, retryCount + 1);
            }

            if (tentative < retryCount)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500 * (tentative + 1)), annulation).ConfigureAwait(false);
            }
        }

        if (_configuration.EnableFallbackResponse)
        {
            _logger.LogWarning(derniereException, "Foundry unavailable after retries; returning fallback response.");
            return FallbackMessage;
        }

        throw new InvalidOperationException("Foundry ist momentan nicht erreichbar. Bitte pruefe Azure-Authentifizierung und Netzwerk.", derniereException);
    }

    
    // ============================================
    // PRIVATE HELPER-METHODEN
    // ============================================

    /// <summary>
    /// Konstruiert einen Text-Prompt aus der Nachricht und Chat-Historik
    /// Format: "role: content\nrole: content\nuser: message"
    /// </summary>
    private static string ConstruirePrompt(string message, IReadOnlyList<Dictionary<string, string>>? historique)
    {
        var lignes = new List<string>();
        
        // Wenn Historik vorhanden, füge alle bisherigen Nachrichten hinzu
        if (historique is not null)
        {
            foreach (var tour in historique)
            {
                // Extrahiere Role und Content
                var role = tour.TryGetValue("role", out var roleValue) ? roleValue?.Trim() : string.Empty;
                var content = tour.TryGetValue("content", out var contentValue) ? contentValue?.Trim() : string.Empty;
                
                // Ignoriere leere Einträge
                if (string.IsNullOrWhiteSpace(role) || string.IsNullOrWhiteSpace(content))
                {
                    continue;
                }

                // Füge "role: content" zur Liste hinzu
                lignes.Add($"{role}: {content}");
            }
        }

        // Füge die aktuelle Benutzermeldung hinzu
        lignes.Add($"user: {message}");
        
        // Verbinde alle Zeilen mit Newlines
        return string.Join("\n", lignes);
    }

    /// <summary>
    /// Lazily initialisiert und gibt den Response Client zurück
    /// 
    /// Lazy-Initialization Pattern:
    /// - Bei erstem Aufruf: Erstelle Client, speichere ihn
    /// - Bei weiteren Aufrufen: Gebe gespeicherten Client zurück
    /// 
    /// Thread-safe durch Lock-Mechanismus (_verrou)
    /// </summary>
    private ProjectResponsesClient ObtenirClientResponses()
    {
        lock (_verrou)  // Thread-sichere Synchronisation
        {
            // Wenn Client bereits initialisiert, gebe ihn zurück
            if (_responsesClient is not null)
            {
                return _responsesClient;
            }

            // Besorge den Azure Foundry Endpoint
            var endpoint = ObtenirEndpoint();
            if (string.IsNullOrWhiteSpace(endpoint))
            {
                throw new InvalidOperationException("Der Foundry-Endpunkt fehlt.");
            }

            // Erstelle den Project Client mit Azure AD Authentifizierung
            _projectClient ??= new AIProjectClient(endpoint: new Uri(endpoint), tokenProvider: _credential);

            // Erstelle eine Referenz zum Agent (mit Name und optionaler Version)
            var agentReference = new Azure.AI.Extensions.OpenAI.AgentReference(
                name: ObtenirNomAgent(),
                version: string.IsNullOrWhiteSpace(ObtenirVersionAgent()) ? null : ObtenirVersionAgent()
            );

            // Hole den Response Client für diesen speziellen Agent
            _responsesClient = _projectClient.OpenAI.GetProjectResponsesClientForAgent(agentReference);
            return _responsesClient;
        }
    }

    /// <summary>
    /// Besorgt den Azure Foundry Endpoint
    /// 
    /// Reihenfolge der Quellen:
    /// 1. Konfiguration: Foundry:Endpoint (appsettings.json)
    /// 2. Umgebungsvariable: AZURE_AI_ENDPOINT
    /// 3. Umgebungsvariable: AZURE_EXISTING_AIPROJECT_ENDPOINT (Fallback)
    /// 4. Leer, wenn nichts gefunden
    /// </summary>
    private string ObtenirEndpoint()
    {
        // Prüfe zuerst die Konfiguration
        if (!string.IsNullOrWhiteSpace(_configuration.Endpoint))
        {
            return _configuration.Endpoint.Trim();
        }

        // Fallback auf Umgebungsvariablen
        var endpoint = Environment.GetEnvironmentVariable("AZURE_AI_ENDPOINT")
            ?? Environment.GetEnvironmentVariable("AZURE_EXISTING_AIPROJECT_ENDPOINT")
            ?? string.Empty;

        return endpoint.Trim();
    }

    /// <summary>
    /// Besorgt den Agent-Namen
    /// 
    /// Reihenfolge der Quellen:
    /// 1. Konfiguration: Foundry:AgentName
    /// 2. Umgebungsvariable: AZURE_EXISTING_AGENT_NAME
    /// 3. Umgebungsvariable: AZURE_EXISTING_AGENT_ID (extrahiere Namen vor ':')
    /// 4. Leer, wenn nichts gefunden
    /// </summary>
    private string ObtenirNomAgent()
    {
        // Prüfe zuerst die Konfiguration
        if (!string.IsNullOrWhiteSpace(_configuration.AgentName))
        {
            return _configuration.AgentName.Trim();
        }

        // Versuche aus Umgebungsvariable
        var agentName = Environment.GetEnvironmentVariable("AZURE_EXISTING_AGENT_NAME") ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(agentName))
        {
            return agentName.Trim();
        }

        // Fallback: Extrahiere Namen aus Agent-ID (z.B. "agentname:version" -> "agentname")
        var agentId = Environment.GetEnvironmentVariable("AZURE_EXISTING_AGENT_ID") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(agentId))
        {
            return string.Empty;
        }

        // Finde den ':' Trennzeichen
        var idx = agentId.IndexOf(':');
        // Wenn ':' gefunden, nimm alles davor; sonst den ganzen agentId
        return (idx > 0 ? agentId[..idx] : agentId).Trim();
    }

    /// <summary>
    /// Besorgt die optionale Agent-Version
    /// 
    /// Reihenfolge der Quellen:
    /// 1. Konfiguration: Foundry:AgentVersion
    /// 2. Umgebungsvariable: AZURE_EXISTING_AGENT_VERSION
    /// 3. Leer, wenn nichts gefunden
    /// </summary>
    private string ObtenirVersionAgent()
    {
        // Prüfe zuerst die Konfiguration
        if (!string.IsNullOrWhiteSpace(_configuration.AgentVersion))
        {
            return _configuration.AgentVersion.Trim();
        }

        // Fallback auf Umgebungsvariable
        return (Environment.GetEnvironmentVariable("AZURE_EXISTING_AGENT_VERSION") ?? string.Empty).Trim();
    }
}
