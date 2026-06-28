using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Azure;
using Azure.AI.VoiceLive;
using Azure.Identity;
using Microsoft.Extensions.Options;
using SprachbotJCC.Web.Models;
using SprachbotJCC.Web.Models.Configuration;

namespace SprachbotJCC.Web.Services;

/// <summary>
/// SERVICE: AZURE VOICELIVE
/// 
/// Zweck: Verwaltet Echtzeit-Sprach-Chat über WebSocket-Verbindungen
/// - Akzeptiert eingehende WebSocket-Anfragen (/voice/ws/{clientId})
/// - Konvertiert Sprachaudio in Text
/// - Sendet Text an den Azure Foundry Agent
/// - Streamt Audio-Antworten zurück an den Client
/// 
/// Architektur:
/// - Session-Verwaltung: Concurrent Dictionary für aktive WebSocket-Sessions
/// - Bidirektionale Kommunikation: Text und Audio in beide Richtungen
/// - Error Recovery: Automatische Behandlung von WebSocket-Fehlern
/// 
/// Protokoll:
/// - Client -> Server: JSON mit Audio-Daten und Befehlen
/// - Server -> Client: JSON mit Status-Updates, Text-Antworten, Audio-Stream
/// </summary>
public sealed class ServiceAzureVoiceLive
{
    // ============================================
    // PRIVATE FELDER
    // ============================================
    
    // Konfiguration: Endpoint, Project, Agent Name, Stimme
    private readonly ConfigurationVoiceLive _configuration;
    
    // Azure AD Authentifizierungs-Anmeldedaten
    private readonly DefaultAzureCredential _defaultAzureCredential = new();
    
    // Aktive WebSocket-Sessions: ClientId -> Session Info
    private readonly ConcurrentDictionary<string, SessionVoixActive> _sessions = new();
    
    // Lazy-initialisierter VoiceLive Client (null bis erste Verwendung)
    private VoiceLiveClient? _client;
    
    // Lock-Objekt für Thread-sichere Lazy-Initialization
    private readonly object _verrou = new();

    // ============================================
    // CONSTRUCTOR
    // ============================================
    
    /// <summary>
    /// Initialisiert den Voice Live Service mit Konfigurationseinstellungen
    /// </summary>
    public ServiceAzureVoiceLive(IOptions<ConfigurationVoiceLive> configuration)
    {
        _configuration = configuration.Value;
    }

    // ============================================
    // PUBLIC METHODEN
    // ============================================

    /// <summary>
    /// Prüft, ob der Azure Voice Live Agent konfiguriert ist
    /// 
    /// Rückgabe:
    /// - true: Endpoint, Project, und AgentName sind gesetzt
    /// - false: Konfiguration ist unvollständig
    /// </summary>
    public bool EstConfigure()
    {
        return !string.IsNullOrWhiteSpace(ObtenirEndpoint())
            && !string.IsNullOrWhiteSpace(ObtenirNomAgent())
            && !string.IsNullOrWhiteSpace(ObtenirNomProjet());
    }

    /// <summary>
    /// Gibt die öffentliche Voice-Konfiguration für den Frontend zurück
    /// 
    /// Rückgabe:
    /// - ConfigurationVoixPublique: Voice-Einstellungen (Agent, Projekt, Stimme)
    /// 
    /// Diese Konfiguration wird an den Frontend gesendet, damit er
    /// die Voice-API mit den korrekten Parametern konfigurieren kann
    /// </summary>
    public ConfigurationVoixPublique ObtenirConfigurationPublique()
    {
        var voixForcee = ObtenirVoixOptionnelle();

        return new ConfigurationVoixPublique
        {
            VoiceConfigured = EstConfigure(),
            Mode = "agent",
            AgentName = ObtenirNomAgent(),
            Project = ObtenirNomProjet(),
            AgentVersion = ObtenirVersionAgent(),
            Voice = voixForcee ?? "agent"
        };
    }

    /// <summary>
    /// HAUPTMETHODE: Verwalte eine WebSocket-Verbindung für Sprach-Chat
    /// 
    /// Parameter:
    /// - socket: WebSocket-Verbindung vom Client
    /// - clientId: Eindeutige Client-ID
    /// - annulation: CancellationToken
    /// 
    /// Workflow:
    /// 1. Empfange Audio-Frames vom Client
    /// 2. Konvertiere Audio in Text (Speech-to-Text)
    /// 3. Sende Text an Azure Foundry Agent
    /// 4. Empfange Agent-Antwort (Text)
    /// 5. Konvertiere Antwort in Audio (Text-to-Speech)
    /// 6. Streame Audio zurück an Client
    /// 
    /// Diese Methode läuft bis die WebSocket-Verbindung geschlossen wird
    /// </summary>
    public async Task GererWebSocketAsync(WebSocket socket, string clientId, CancellationToken annulation)
    {
        // Bereinige die Client-ID (entferne Sonderzeichen)
        clientId = NettoyerClientId(clientId);
        
        // Semaphore für thread-sicheres Senden von JSON-Nachrichten
        using var canalSortie = new SemaphoreSlim(1, 1);

        // ============================================
        // HELPER-FUNKTION: Sende JSON an Client
        // ============================================
        async Task EnvoyerJsonAsync(object message)
        {
            var json = JsonSerializer.Serialize(message);
            var bytes = Encoding.UTF8.GetBytes(json);
            await canalSortie.WaitAsync(annulation).ConfigureAwait(false);
            try
            {
                // Sende JSON über WebSocket
                await socket.SendAsync(bytes, WebSocketMessageType.Text, true, annulation).ConfigureAwait(false);
            }
            finally
            {
                canalSortie.Release();
            }
        }

        SessionVoixActive? sessionActive = null;

        try
        {
            // ============================================
            // HAUPTSCHLEIFE: Verarbeite WebSocket-Nachrichten
            // ============================================
            while (socket.State == WebSocketState.Open && !annulation.IsCancellationRequested)
            {
                // Empfange die nächste Nachricht vom Client (JSON mit Audio oder Befehlen)
                var message = await RecevoirMessageAsync(socket, annulation).ConfigureAwait(false);
                if (message is null)
                {
                    break;
                }

                using var document = JsonDocument.Parse(message);
                var racine = document.RootElement;
                var type = racine.TryGetProperty("type", out var typeElement)
                    ? typeElement.GetString()
                    : string.Empty;

                switch (type)
                {
                    case "start_session":
                        if (sessionActive is not null)
                        {
                            await sessionActive.ArreterAsync().ConfigureAwait(false);
                            _sessions.TryRemove(clientId, out _);
                        }

                        sessionActive = await DemarrerSessionAsync(clientId, racine, EnvoyerJsonAsync, annulation).ConfigureAwait(false);
                        _sessions[clientId] = sessionActive;
                        break;
                    case "stop_session":
                        if (sessionActive is not null)
                        {
                            await sessionActive.ArreterAsync().ConfigureAwait(false);
                            _sessions.TryRemove(clientId, out _);
                            sessionActive = null;
                        }

                        await EnvoyerJsonAsync(new { type = "session_stopped" }).ConfigureAwait(false);
                        break;
                    case "audio_chunk":
                        if (sessionActive is not null && racine.TryGetProperty("data", out var audioElement))
                        {
                            await sessionActive.EnvoyerAudioAsync(audioElement.GetString() ?? string.Empty).ConfigureAwait(false);
                        }
                        break;
                    case "send_text":
                        if (sessionActive is not null)
                        {
                            var texte = racine.TryGetProperty("text", out var textElement) ? textElement.GetString() : string.Empty;
                            if (!string.IsNullOrWhiteSpace(texte))
                            {
                                await sessionActive.EnvoyerTexteAsync(texte!).ConfigureAwait(false);
                            }
                        }
                        break;
                    case "interrupt":
                        if (sessionActive is not null)
                        {
                            await sessionActive.InterrompreAsync().ConfigureAwait(false);
                        }
                        break;
                    default:
                        await EnvoyerJsonAsync(new { type = "error", message = $"Type de message inconnu: {type}" }).ConfigureAwait(false);
                        break;
                }
            }
        }
        catch (Exception exception)
        {
            if (socket.State == WebSocketState.Open)
            {
                await EnvoyerJsonAsync(new { type = "error", message = exception.Message }).ConfigureAwait(false);
            }
        }
        finally
        {
            if (sessionActive is not null)
            {
                await sessionActive.ArreterAsync().ConfigureAwait(false);
                _sessions.TryRemove(clientId, out _);
            }

            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Terminé", CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private async Task<SessionVoixActive> DemarrerSessionAsync(
        string clientId,
        JsonElement racine,
        Func<object, Task> envoyerJsonAsync,
        CancellationToken annulation)
    {
        var endpoint = ObtenirEndpoint();
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            throw new InvalidOperationException("VoiceLive n'est pas configuré. Renseigne VoiceLive:Endpoint ou VoiceLive:FoundryResourceOverride.");
        }

        var client = ObtenirClient();
        var agentConfig = new AgentSessionConfig(ObtenirNomAgent(), ObtenirNomProjet())
        {
            AgentVersion = string.IsNullOrWhiteSpace(ObtenirVersionAgent()) ? null : ObtenirVersionAgent(),
            FoundryResourceOverride = string.IsNullOrWhiteSpace(_configuration.FoundryResourceOverride) ? null : _configuration.FoundryResourceOverride,
            AuthenticationIdentityClientId = string.IsNullOrWhiteSpace(_configuration.AuthIdentityClientId) ? null : _configuration.AuthIdentityClientId
        };

        var voixForcee = ObtenirVoixOptionnelle();

        var options = new VoiceLiveSessionOptions
        {
            TurnDetection = ConstruireDetectionVocale(),
            InputAudioFormat = InputAudioFormat.Pcm16,
            OutputAudioFormat = OutputAudioFormat.Pcm16,
            Instructions = string.Empty
        };

        if (!string.IsNullOrWhiteSpace(voixForcee))
        {
            options.Voice = new AzureStandardVoice(voixForcee);
        }

        options.Modalities.Clear();
        options.Modalities.Add(InteractionModality.Text);
        options.Modalities.Add(InteractionModality.Audio);

        var session = await client.StartSessionAsync(SessionTarget.FromAgent(agentConfig), options, annulation).ConfigureAwait(false);
        var sessionActive = new SessionVoixActive(clientId, session, envoyerJsonAsync);
        sessionActive.LancerBoucleLecture(annulation);

        await envoyerJsonAsync(new
        {
            type = "session_started",
            clientId,
            voice = voixForcee ?? "agent",
            agentName = ObtenirNomAgent(),
            project = ObtenirNomProjet()
        }).ConfigureAwait(false);

        return sessionActive;
    }

    private VoiceLiveClient ObtenirClient()
    {
        lock (_verrou)
        {
            if (_client is not null)
            {
                return _client;
            }

            var endpoint = ObtenirEndpoint();
            if (string.IsNullOrWhiteSpace(endpoint))
            {
                throw new InvalidOperationException("VoiceLive endpoint non configuré.");
            }

            var cleApi = ObtenirCleApi();
            if (!string.IsNullOrWhiteSpace(cleApi))
            {
                _client = new VoiceLiveClient(new Uri(endpoint), new AzureKeyCredential(cleApi));
            }
            else
            {
                _client = new VoiceLiveClient(new Uri(endpoint), _defaultAzureCredential);
            }

            return _client;
        }
    }

    private string ObtenirEndpoint()
    {
        if (!string.IsNullOrWhiteSpace(_configuration.Endpoint))
        {
            return _configuration.Endpoint.TrimEnd('/');
        }

        var explicite = Environment.GetEnvironmentVariable("AZURE_VOICELIVE_ENDPOINT")
            ?? Environment.GetEnvironmentVariable("VOICELIVE_ENDPOINT")
            ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(explicite))
        {
            return explicite.Trim().TrimEnd('/');
        }

        var resource = Environment.GetEnvironmentVariable("AZURE_AI_RESOURCE_NAME") ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(resource))
        {
            return $"https://{resource.Trim()}.services.ai.azure.com";
        }

        var projectEndpoint = Environment.GetEnvironmentVariable("AZURE_AI_ENDPOINT")
            ?? Environment.GetEnvironmentVariable("AZURE_EXISTING_AIPROJECT_ENDPOINT")
            ?? string.Empty;
        if (Uri.TryCreate(projectEndpoint, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
        {
            return $"https://{uri.Host}";
        }

        return string.Empty;
    }

    private string ObtenirNomAgent()
    {
        if (!string.IsNullOrWhiteSpace(_configuration.AgentName))
        {
            return _configuration.AgentName.Trim();
        }

        var depuisEnv = Environment.GetEnvironmentVariable("AZURE_VOICELIVE_AGENT_NAME")
            ?? Environment.GetEnvironmentVariable("AZURE_EXISTING_AGENT_NAME")
            ?? string.Empty;
        return depuisEnv.Trim();
    }

    private string ObtenirNomProjet()
    {
        if (!string.IsNullOrWhiteSpace(_configuration.Project))
        {
            return _configuration.Project.Trim();
        }

        var explicite = Environment.GetEnvironmentVariable("AZURE_VOICELIVE_PROJECT")
            ?? Environment.GetEnvironmentVariable("PROJECT_NAME")
            ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(explicite))
        {
            return explicite.Trim();
        }

        var projectEndpoint = Environment.GetEnvironmentVariable("AZURE_AI_ENDPOINT")
            ?? Environment.GetEnvironmentVariable("AZURE_EXISTING_AIPROJECT_ENDPOINT")
            ?? string.Empty;
        if (Uri.TryCreate(projectEndpoint, UriKind.Absolute, out var uri))
        {
            var path = uri.AbsolutePath.Trim('/');
            if (!string.IsNullOrWhiteSpace(path))
            {
                var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (segments.Length > 0)
                {
                    return segments[^1];
                }
            }
        }

        return (Environment.GetEnvironmentVariable("AZURE_PROJECT_NAME") ?? string.Empty).Trim();
    }

    private string ObtenirVersionAgent()
    {
        if (!string.IsNullOrWhiteSpace(_configuration.AgentVersion))
        {
            return _configuration.AgentVersion.Trim();
        }

        var viaEnv = Environment.GetEnvironmentVariable("AZURE_VOICELIVE_AGENT_VERSION")
            ?? Environment.GetEnvironmentVariable("AZURE_EXISTING_AGENT_VERSION")
            ?? string.Empty;
        return viaEnv.Trim();
    }

    private TurnDetection ConstruireDetectionVocale()
    {
        return ObtenirTypeVad() switch
        {
            "azure_semantic_en" => new AzureSemanticVadTurnDetection(),
            "azure_semantic_multilingual" => new AzureSemanticVadTurnDetection(),
            "server" => new ServerVadTurnDetection(),
            _ => new AzureSemanticVadTurnDetection()
        };
    }

    private string? ObtenirVoixOptionnelle()
    {
        var viaEnv = Environment.GetEnvironmentVariable("VOICELIVE_VOICE") ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(viaEnv))
        {
            var valeur = viaEnv.Trim();
            if (EstVoixAgentParDefaut(valeur))
            {
                return null;
            }

            return valeur;
        }

        if (!string.IsNullOrWhiteSpace(_configuration.Voice))
        {
            var valeur = _configuration.Voice.Trim();
            if (EstVoixAgentParDefaut(valeur))
            {
                return null;
            }

            return valeur;
        }

        return null;
    }

    private static bool EstVoixAgentParDefaut(string valeur)
    {
        return valeur.Equals("agent", StringComparison.OrdinalIgnoreCase)
            || valeur.Equals("agent_default", StringComparison.OrdinalIgnoreCase)
            || valeur.Equals("agent-default", StringComparison.OrdinalIgnoreCase);
    }

    private string ObtenirTypeVad()
    {
        var viaEnv = Environment.GetEnvironmentVariable("VOICELIVE_VAD_TYPE") ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(viaEnv))
        {
            return viaEnv.Trim().ToLowerInvariant();
        }

        if (!string.IsNullOrWhiteSpace(_configuration.VadType))
        {
            return _configuration.VadType.Trim().ToLowerInvariant();
        }

        return "azure_semantic";
    }

    private string ObtenirCleApi()
    {
        if (!string.IsNullOrWhiteSpace(_configuration.ApiKey))
        {
            return _configuration.ApiKey.Trim();
        }

        return (Environment.GetEnvironmentVariable("AZURE_VOICELIVE_API_KEY") ?? string.Empty).Trim();
    }

    private static string NettoyerClientId(string clientId)
    {
        return clientId.Replace("\n", string.Empty)
            .Replace("\r", string.Empty)
            .Replace("\t", string.Empty)
            .Trim();
    }

    private static async Task<string?> RecevoirMessageAsync(WebSocket socket, CancellationToken annulation)
    {
        var buffer = new byte[16 * 1024];
        using var stream = new MemoryStream();

        while (true)
        {
            var resultat = await socket.ReceiveAsync(buffer, annulation).ConfigureAwait(false);
            if (resultat.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            stream.Write(buffer, 0, resultat.Count);
            if (resultat.EndOfMessage)
            {
                break;
            }
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private sealed class SessionVoixActive
    {
        private readonly Func<object, Task> _envoyerJsonAsync;
        private readonly SemaphoreSlim _verrou = new(1, 1);
        private readonly CancellationTokenSource _annulation = new();
        private Task? _boucleLecture;
        private readonly StringBuilder _transcriptionAssistant = new();

        public SessionVoixActive(string clientId, VoiceLiveSession session, Func<object, Task> envoyerJsonAsync)
        {
            ClientId = clientId;
            Session = session;
            _envoyerJsonAsync = envoyerJsonAsync;
        }

        public string ClientId { get; }

        public VoiceLiveSession Session { get; }

        public void LancerBoucleLecture(CancellationToken annulationExterne)
        {
            _boucleLecture = Task.Run(async () =>
            {
                try
                {
                    await foreach (var evenement in Session.GetUpdatesAsync(annulationExterne).ConfigureAwait(false))
                    {
                        await GererEvenementAsync(evenement).ConfigureAwait(false);
                    }
                }
                catch (Exception exception)
                {
                    await _envoyerJsonAsync(new { type = "error", message = exception.Message }).ConfigureAwait(false);
                }
            }, _annulation.Token);
        }

        private async Task GererEvenementAsync(object evenement)
        {
            var nom = evenement.GetType().Name;

            if (nom.Contains("SessionUpdated", StringComparison.OrdinalIgnoreCase))
            {
                await _envoyerJsonAsync(new { type = "status", state = "listening" }).ConfigureAwait(false);
                return;
            }

            if (nom.Contains("InputAudioBufferSpeechStarted", StringComparison.OrdinalIgnoreCase))
            {
                await _envoyerJsonAsync(new { type = "status", state = "listening" }).ConfigureAwait(false);
                await _envoyerJsonAsync(new { type = "stop_playback" }).ConfigureAwait(false);
                try
                {
                    await InterrompreAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Ignore si aucune réponse active n'est en cours.
                }

                return;
            }

            if (nom.Contains("InputAudioBufferSpeechStopped", StringComparison.OrdinalIgnoreCase))
            {
                await _envoyerJsonAsync(new { type = "status", state = "thinking" }).ConfigureAwait(false);
                return;
            }

            if (nom.Contains("ResponseCreated", StringComparison.OrdinalIgnoreCase))
            {
                await _envoyerJsonAsync(new { type = "status", state = "speaking" }).ConfigureAwait(false);
                return;
            }

            if (nom.Contains("ResponseAudioDelta", StringComparison.OrdinalIgnoreCase))
            {
                var delta = LireOctets(evenement, "Delta");
                if (delta is { Length: > 0 })
                {
                    await _envoyerJsonAsync(new
                    {
                        type = "audio_data",
                        data = Convert.ToBase64String(delta),
                        format = "pcm16",
                        sampleRate = 24000,
                        channels = 1
                    }).ConfigureAwait(false);
                }

                return;
            }

            if (nom.Contains("ResponseAudioTranscriptDelta", StringComparison.OrdinalIgnoreCase))
            {
                var deltaTexte = LireTexte(evenement, "Delta");
                if (!string.IsNullOrWhiteSpace(deltaTexte))
                {
                    _transcriptionAssistant.Append(deltaTexte);
                    await _envoyerJsonAsync(new
                    {
                        type = "transcript",
                        role = "assistant",
                        text = _transcriptionAssistant.ToString(),
                        isFinal = false
                    }).ConfigureAwait(false);
                }

                return;
            }

            if (nom.Contains("ConversationItemInputAudioTranscriptionCompleted", StringComparison.OrdinalIgnoreCase))
            {
                var transcript = LireTexte(evenement, "Transcript");
                if (!string.IsNullOrWhiteSpace(transcript))
                {
                    await _envoyerJsonAsync(new
                    {
                        type = "transcript",
                        role = "user",
                        text = transcript,
                        isFinal = true
                    }).ConfigureAwait(false);
                }

                return;
            }

            if (nom.Contains("ResponseDone", StringComparison.OrdinalIgnoreCase))
            {
                if (_transcriptionAssistant.Length > 0)
                {
                    await _envoyerJsonAsync(new
                    {
                        type = "transcript",
                        role = "assistant",
                        text = _transcriptionAssistant.ToString(),
                        isFinal = true
                    }).ConfigureAwait(false);
                    _transcriptionAssistant.Clear();
                }

                await _envoyerJsonAsync(new { type = "status", state = "listening" }).ConfigureAwait(false);
                return;
            }

            if (nom.Contains("Error", StringComparison.OrdinalIgnoreCase))
            {
                var message = LireTexteDepuisErreur(evenement) ?? evenement.ToString() ?? "Voice event error.";
                if (!string.IsNullOrWhiteSpace(message))
                {
                    await _envoyerJsonAsync(new { type = "error", message }).ConfigureAwait(false);
                }

                return;
            }

            await _envoyerJsonAsync(new
            {
                type = "voice_event",
                eventType = nom,
                payload = evenement.ToString()
            }).ConfigureAwait(false);
        }

        private static byte[]? LireOctets(object source, string nomPropriete)
        {
            var prop = source.GetType().GetProperty(nomPropriete, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (prop is null)
            {
                return null;
            }

            var valeur = prop.GetValue(source);
            return valeur switch
            {
                null => null,
                byte[] b => b,
                BinaryData binaryData => binaryData.ToArray(),
                ReadOnlyMemory<byte> mem => mem.ToArray(),
                Memory<byte> mem => mem.ToArray(),
                _ => null
            };
        }

        private static string? LireTexte(object source, string nomPropriete)
        {
            var prop = source.GetType().GetProperty(nomPropriete, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            return prop?.GetValue(source)?.ToString();
        }

        private static string? LireTexteDepuisErreur(object source)
        {
            var propErreur = source.GetType().GetProperty("Error", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            var erreur = propErreur?.GetValue(source);
            if (erreur is null)
            {
                return null;
            }

            var propMessage = erreur.GetType().GetProperty("Message", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            return propMessage?.GetValue(erreur)?.ToString() ?? erreur.ToString();
        }

        public async Task EnvoyerAudioAsync(string audioBase64)
        {
            if (string.IsNullOrWhiteSpace(audioBase64))
            {
                return;
            }

            var bytes = Convert.FromBase64String(audioBase64);
            await _verrou.WaitAsync().ConfigureAwait(false);
            try
            {
                await using var flux = new MemoryStream(bytes, writable: false);
                await Session.SendInputAudioAsync(flux, _annulation.Token).ConfigureAwait(false);
            }
            finally
            {
                _verrou.Release();
            }
        }

        public async Task EnvoyerTexteAsync(string texte)
        {
            var commande = JsonSerializer.SerializeToUtf8Bytes(new
            {
                type = "send_text",
                text = texte
            });

            await Session.SendCommandAsync(new BinaryData(commande), _annulation.Token).ConfigureAwait(false);
        }

        public async Task InterrompreAsync()
        {
            await Session.SendCommandAsync(BinaryData.FromString("{\"type\":\"interrupt\"}"), _annulation.Token).ConfigureAwait(false);
        }

        public async Task ArreterAsync()
        {
            _annulation.Cancel();
            if (_boucleLecture is not null)
            {
                try
                {
                    await _boucleLecture.ConfigureAwait(false);
                }
                catch
                {
                    // Ignore les erreurs lors de l'arrêt.
                }
            }

            await Session.CloseAsync(CancellationToken.None).ConfigureAwait(false);
            await Session.DisposeAsync().ConfigureAwait(false);
        }
    }
}
