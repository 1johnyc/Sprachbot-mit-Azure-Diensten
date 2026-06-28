using System.Text.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using SprachbotJCC.Web.Services;

namespace SprachbotJCC.Web.Controllers;

/// <summary>
/// CHAT CONTROLLER
/// Verwaltet alle Chat-Anfragen und kommuniziert mit dem Azure Foundry AI Agent.
/// Dieser Controller akzeptiert Benutzernachrichten und gibt KI-generierte Antworten zurück.
/// 
/// Zuständigkeiten:
/// - POST /chat: Akzeptiert JSON mit Message und Chat-Historik
/// - Validiert die Eingabe (UTF-8 oder Latin-1 Encoding)
/// - Sendet an Azure Foundry Agent für KI-Verarbeitung
/// - Gibt die Antwort zurück oder einen Fehler
/// </summary>
[ApiController]
public sealed class ChatController : ControllerBase
{
    // ============================================
    // ABHÄNGIGKEITEN (Dependency Injection)
    // ============================================
    
    // Service für Kommunikation mit Azure Foundry AI Agent
    private readonly ServiceAzureFoundry _serviceAzureFoundry;
    
    // Logger für Fehlerbehandlung und Debugging
    private readonly ILogger<ChatController> _logger;

    /// <summary>
    /// CONSTRUCTOR - Initialisiert den Controller mit Services
    /// </summary>
    public ChatController(ServiceAzureFoundry serviceAzureFoundry, ILogger<ChatController> logger)
    {
        _serviceAzureFoundry = serviceAzureFoundry;
        _logger = logger;
    }

    /// <summary>
    /// ENDPOINT: POST /chat
    /// Verarbeitet eine Chat-Anfrage und gibt eine KI-generierte Antwort zurück
    /// 
    /// REQUEST (JSON):
    /// {
    ///   "message": "Benutzerfrage oder Statement",
    ///   "history": [
    ///     {"role": "user", "content": "..."},
    ///     {"role": "assistant", "content": "..."}
    ///   ]
    /// }
    /// 
    /// RESPONSE (JSON):
    /// { "reply": "KI-generierte Antwort" }
    /// 
    /// STATUS CODES:
    /// - 200: Erfolg
    /// - 400: Ungültige Anfrage (keine Message, leerer Body)
    /// - 500: Server-Fehler (Azure Foundry nicht erreichbar)
    /// </summary>
    [HttpPost("/chat")]
    public async Task<IActionResult> Chat(CancellationToken annulation)
    {
        // ============================================
        // SCHRITT 1: LESE DEN REQUEST BODY
        // ============================================
        // Konvertiere den HTTP-Request-Body in bytes
        byte[] bytes;
        try
        {
            bytes = await LireCorpsOctetsAsync(annulation).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Fehler: Body ist leer oder nicht lesbar
            return BadRequest(new { reply = "Ungueltiger JSON-Inhalt." });
        }

        // ============================================
        // SCHRITT 2: PARSE DEN JSON PAYLOAD
        // ============================================
        // Versuche zuerst UTF-8 Decoding, fallback auf Latin-1 für ältere Browser
        Dictionary<string, object?>? payload;
        try
        {
            payload = ExtrairePayloadUtf8(bytes);
        }
        catch (Exception)
        {
            try
            {
                // Fallback: Versuche Latin-1 Encoding (Windows-1252)
                payload = ExtrairePayloadLatin1(bytes);
            }
            catch (Exception)
            {
                // Fehler: JSON konnte nicht geparst werden
                return BadRequest(new { reply = "Ungueltiger JSON-Inhalt." });
            }
        }

        // ============================================
        // SCHRITT 3: VALIDIERE DIE NACHRICHT
        // ============================================
        // Extrahiere die "message" Feld aus dem Payload
        var message = (payload["message"] as string)?.Trim();
        if (string.IsNullOrWhiteSpace(message))
        {
            // Fehler: Keine Nachricht vorhanden
            return BadRequest(new { reply = "Bitte gib zuerst eine Nachricht ein oder sprich sie." });
        }

        // Extrahiere die Chat-Historik (bisherige Nachrichten)
        // Falls nicht vorhanden, verwende eine leere Liste
        var historique = payload["history"] as List<Dictionary<string, string>> ?? [];

        // ============================================
        // SCHRITT 4: SENDE AN AZURE FOUNDRY AI AGENT
        // ============================================
        try
        {
            // Rufe den AI Agent auf und erhalte eine Antwort
            var reponse = await _serviceAzureFoundry.PoserQuestionAsync(message, historique, annulation).ConfigureAwait(false);
            
            // Gebe die erfolgreiche Antwort zurück
            return Ok(new { reply = reponse });
        }
        catch (OperationCanceledException) when (annulation.IsCancellationRequested)
        {
            // Client hat die Anfrage abgebrochen (Browser-Tab geschlossen / Timeout im Frontend)
            _logger.LogInformation("/chat request canceled by client.");
            return StatusCode(499, new { reply = "Anfrage wurde vom Client abgebrochen." });
        }
        catch (InvalidOperationException exception)
        {
            // Konfigurations-/Auth-Fehler vom Upstream sauber als Service-Unavailable melden
            _logger.LogWarning(exception, "Foundry /chat request unavailable");
            return StatusCode(503, new { reply = exception.Message });
        }
        catch (Exception exception)
        {
            // Fehler: Azure Foundry konnte nicht erreicht werden
            _logger.LogError(exception, "Foundry /chat request failed");
            return StatusCode(502, new { reply = "Foundry ist momentan nicht erreichbar. Bitte versuche es gleich erneut." });
        }
    }

    // ============================================
    // HELPER-METHODEN (Private)
    // ============================================

    /// <summary>
    /// Liest den gesamten HTTP-Request-Body als Bytes
    /// Wirft eine Exception, wenn der Body leer ist
    /// </summary>
    private async Task<byte[]> LireCorpsOctetsAsync(CancellationToken annulation)
    {
        using var buffer = new MemoryStream();
        // Kopiere den Request-Body in ein Speicher-Buffer
        await Request.Body.CopyToAsync(buffer, annulation).ConfigureAwait(false);
        var bytes = buffer.ToArray();

        if (bytes.Length == 0)
        {
            throw new JsonException("Empty body");
        }

        return bytes;
    }

    /// <summary>
    /// Parst JSON aus UTF-8-codierten Bytes
    /// </summary>
    private static Dictionary<string, object?> ExtrairePayloadUtf8(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        return ExtrairePayload(document.RootElement);
    }

    /// <summary>
    /// Parst JSON aus Latin-1 (Windows-1252) codierten Bytes
    /// Fallback für ältere Browser, die nicht UTF-8 senden
    /// </summary>
    private static Dictionary<string, object?> ExtrairePayloadLatin1(byte[] bytes)
    {
        var texte = Encoding.Latin1.GetString(bytes);
        using var document = JsonDocument.Parse(texte);
        return ExtrairePayload(document.RootElement);
    }

    /// <summary>
    /// Extrahiert "message" und "history" aus dem JSON-Root-Element
    /// Normalisiert Feldnamen (case-insensitive)
    /// </summary>
    private static Dictionary<string, object?> ExtrairePayload(JsonElement corps)
    {
        // Initialisiere das Ergebnis-Dictionary mit Standardwerten
        var resultat = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["message"] = null,  // Die Benutzernachricht
            ["history"] = new List<Dictionary<string, string>>()  // Chat-Historik
        };

        // ============================================
        // EXTRAHIERE DIE MESSAGE
        // ============================================
        if (corps.TryGetProperty("message", out var messageElement) && messageElement.ValueKind == JsonValueKind.String)
        {
            resultat["message"] = messageElement.GetString();
        }

        // ============================================
        // EXTRAHIERE DIE CHAT-HISTORIK
        // ============================================
        var historique = (List<Dictionary<string, string>>)resultat["history"]!;
        
        // Prüfe, ob ein "history" Array existiert
        if (corps.TryGetProperty("history", out var historiqueElement) && historiqueElement.ValueKind == JsonValueKind.Array)
        {
            // Iteriere durch jedes Element im History-Array
            foreach (var element in historiqueElement.EnumerateArray())
            {
                // Nur Objekte verarbeiten (nicht Strings oder andere Typen)
                if (element.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                // Erstelle einen neuen Eintrag für diese Nachricht
                var tour = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                
                // Extrahiere die "role" (z.B. "user", "assistant")
                if (element.TryGetProperty("role", out var roleElement) && roleElement.ValueKind == JsonValueKind.String)
                {
                    tour["role"] = roleElement.GetString() ?? string.Empty;
                }

                // Extrahiere den "content" (der Nachrichtentext)
                if (element.TryGetProperty("content", out var contentElement) && contentElement.ValueKind == JsonValueKind.String)
                {
                    tour["content"] = contentElement.GetString() ?? string.Empty;
                }

                // Nur hinzufügen, wenn mindestens ein Feld vorhanden ist
                if (tour.Count > 0)
                {
                    historique.Add(tour);
                }
            }
        }

        // Gebe das normalisierte Dictionary zurück
        return resultat;
    }
}
