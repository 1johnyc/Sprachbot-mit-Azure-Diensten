using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using QuestPDF.Helpers;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using SprachbotJCC.Web.Models;
using SprachbotJCC.Web.Models.Configuration;
using SprachbotJCC.Web.Services;

namespace SprachbotJCC.Web.Controllers;

/// <summary>
/// UTILISATEURS CONTROLLER - User Management und Registration API
/// 
/// Zweck: REST API für Benutzer-Verwaltung
/// - /api/users/register: Öffentliche Registration (mit API-Key)
/// - /api/users: CRUD Operationen (mit Session-Auth)
/// - /api/users/{id}: Get, Update, Delete (Dashboard)
/// - /api/users/export/*: JSON, CSV, PDF Export
/// 
/// Sicherheit:
/// - POST /api/users/register: Benötigt X-API-Key Header
/// - Alle anderen Endpoints: Benötigen Dashboard-Session
/// 
/// Basis-Klasse: ControleurBaseTableauBord (Session Management)
/// </summary>
[ApiController]
public sealed class UtilisateursController : ControleurBaseTableauBord
{
    // ============================================
    // ABHÄNGIGKEITEN
    // ============================================
    
    // Foundry-Konfiguration (für API-Key)
    private readonly ConfigurationFoundry _configurationFoundry;

    /// <summary>
    /// CONSTRUCTOR - Dependency Injection
    /// 
    /// Parameter:
    /// - sessionsTableauBord: Session-Verwaltung
    /// - serviceSqlUtilisateurs: Database-Operationen (geerbt)
    /// - configurationApplication: App-Einstellungen (geerbt)
    /// - configurationFoundry: Foundry-Konfiguration (API-Key)
    /// </summary>
    public UtilisateursController(
        ServiceSessionsTableauBord sessionsTableauBord,
        ServiceSQLUtilisateurs serviceSqlUtilisateurs,
        IOptions<ConfigurationApplication> configurationApplication,
        IOptions<ConfigurationFoundry> configurationFoundry)
        : base(sessionsTableauBord, serviceSqlUtilisateurs, configurationApplication)
    {
        _configurationFoundry = configurationFoundry.Value;
    }

    
    // ============================================
    // PUBLIC API ENDPOINTS
    // ============================================

    /// <summary>
    /// ENDPOINT: POST /api/users/register
    /// Öffentliche User-Registration von externen Systemen (z.B. Azure Foundry Agent)
    /// 
    /// Sicherheit: Benötigt gültigen API-Key im X-API-Key Header
    /// 
    /// REQUEST (JSON):
    /// {
    ///   "firstName": "Max",
    ///   "lastName": "Mustermann",
    ///   "email": "max@example.com",
    ///   "birthDate": "1990-01-01",
    ///   "phone": "+49123456789",
    ///   "street": "Hauptstraße 1",
    ///   "zip": "10115",
    ///   "city": "Berlin",
    ///   "country": "Germany"
    /// }
    /// 
    /// RESPONSE:
    /// - 201: { "userId": 123, "email": "max@example.com", "createdAt": "2024-12-23..." }
    /// - 401: Unauthorized (ungültiger oder fehlender API-Key)
    /// - 409: Email existiert bereits
    /// - 503: Datenbank nicht konfiguriert
    /// </summary>
    [HttpPost("/api/users/register")]
    public async Task<IActionResult> InscrireDepuisAgent([FromBody] JsonElement corps, CancellationToken annulation)
    {
        // ============================================
        // SCHRITT 1: VALIDIERE API-KEY
        // ============================================
        if (!CleApiValide())
        {
            return Unauthorized(new { error = "Unauthorized" });
        }

        // ============================================
        // SCHRITT 2: PRÜFE DATENBANK-KONFIGURATION
        // ============================================
        if (!ServiceSqlUtilisateurs.EstConfigure())
        {
            return StatusCode(503, new { error = "Database is not configured on the server." });
        }

        // ============================================
        // SCHRITT 3: REGISTRIERE NEUEN BENUTZER
        // ============================================
        try
        {
            // Rufe den Database-Service auf, um den Benutzer zu erstellen
            var resultat = await ServiceSqlUtilisateurs.InscrireAsync(corps, annulation).ConfigureAwait(false);
            
            // Rückgabe: 201 Created mit Benutzer-Daten
            return StatusCode(201, resultat);
        }
        catch (ExceptionInscriptionUtilisateur exception)
        {
            // Fehlerbehandlung: Ungültige Daten, Duplikate, etc.
            return StatusCode(exception.StatusCode, new { error = exception.MessageLisible });
        }
    }

    /// <summary>
    /// ENDPOINT: POST /api/users
    /// Erstelle einen neuen Benutzer über das Dashboard
    /// 
    /// Sicherheit: Benötigt gültige Dashboard-Session
    /// 
    /// REQUEST: Gleich wie /api/users/register
    /// RESPONSE: 201 mit vollständigen Benutzerdaten
    /// </summary>
    [HttpPost("/api/users")]
    public async Task<IActionResult> Creer([FromBody] JsonElement corps, CancellationToken annulation)
    {
        // Prüfe Session - nur Dashboard-Benutzer können neue Benutzer erstellen
        var session = ObtenirSession();
        if (session is null)
        {
            return ReponseNonAutorisee();
        }

        if (!ServiceSqlUtilisateurs.EstConfigure())
        {
            return StatusCode(503, new { error = "Database is not configured on the server." });
        }

        try
        {
            var resultat = await ServiceSqlUtilisateurs.InscrireAsync(corps, annulation).ConfigureAwait(false);
            if (resultat.UserId is int userId)
            {
                return StatusCode(201, await ServiceSqlUtilisateurs.ObtenirAsync(userId, annulation).ConfigureAwait(false));
            }

            return StatusCode(201, resultat);
        }
        catch (ExceptionInscriptionUtilisateur exception)
        {
            return StatusCode(exception.StatusCode, new { error = exception.MessageLisible });
        }
    }

    [HttpGet("/api/users")]
    public async Task<IActionResult> Lister([FromQuery] int limit = 50, [FromQuery] int offset = 0, [FromQuery] string? search = null, CancellationToken annulation = default)
    {
        var session = ObtenirSession();
        if (session is null)
        {
            return ReponseNonAutorisee();
        }

        try
        {
            var resultat = await ServiceSqlUtilisateurs.ListerAsync(limit, offset, search, annulation).ConfigureAwait(false);
            return Ok(resultat);
        }
        catch (ExceptionInscriptionUtilisateur exception)
        {
            return StatusCode(exception.StatusCode, new { error = exception.MessageLisible });
        }
    }

    [HttpGet("/api/users/stats")]
    public async Task<IActionResult> Statistiques(CancellationToken annulation)
    {
        var session = ObtenirSession();
        if (session is null)
        {
            return ReponseNonAutorisee();
        }

        try
        {
            var resultat = await ServiceSqlUtilisateurs.ObtenirStatistiquesAsync(annulation).ConfigureAwait(false);
            return Ok(resultat);
        }
        catch (ExceptionInscriptionUtilisateur exception)
        {
            return StatusCode(exception.StatusCode, new { error = exception.MessageLisible });
        }
    }

    [HttpGet("/api/users/{id:int}")]
    public async Task<IActionResult> Obtenir(int id, CancellationToken annulation)
    {
        var session = ObtenirSession();
        if (session is null)
        {
            return ReponseNonAutorisee();
        }

        try
        {
            var resultat = await ServiceSqlUtilisateurs.ObtenirAsync(id, annulation).ConfigureAwait(false);
            return Ok(resultat);
        }
        catch (ExceptionInscriptionUtilisateur exception)
        {
            return StatusCode(exception.StatusCode, new { error = exception.MessageLisible });
        }
    }

    [HttpPut("/api/users/{id:int}")]
    public async Task<IActionResult> MettreAJour(int id, [FromBody] JsonElement corps, CancellationToken annulation)
    {
        var session = ObtenirSession();
        if (session is null)
        {
            return ReponseNonAutorisee();
        }

        try
        {
            var resultat = await ServiceSqlUtilisateurs.MettreAJourAsync(id, corps, annulation).ConfigureAwait(false);
            return Ok(resultat);
        }
        catch (ExceptionInscriptionUtilisateur exception)
        {
            return StatusCode(exception.StatusCode, new { error = exception.MessageLisible });
        }
    }

    [HttpDelete("/api/users/{id:int}")]
    public async Task<IActionResult> Supprimer(int id, CancellationToken annulation)
    {
        var session = ObtenirSession();
        if (session is null)
        {
            return ReponseNonAutorisee();
        }

        try
        {
            await ServiceSqlUtilisateurs.SupprimerAsync(id, annulation).ConfigureAwait(false);
            return Ok(new { deleted = true, userId = id });
        }
        catch (ExceptionInscriptionUtilisateur exception)
        {
            return StatusCode(exception.StatusCode, new { error = exception.MessageLisible });
        }
    }

    [HttpGet("/api/users/export/json")]
    public async Task<IActionResult> ExporterJson([FromQuery] string? search = null, CancellationToken annulation = default)
    {
        var session = ObtenirSession();
        if (session is null)
        {
            return ReponseNonAutorisee();
        }

        var resultat = await ObtenirTousLesUtilisateursAsync(search, annulation).ConfigureAwait(false);
        var export = resultat.Select(utilisateur => new
        {
            BenutzerId = utilisateur.UserId,
            Vorname = utilisateur.FirstName,
            Nachname = utilisateur.LastName,
            EMail = utilisateur.Email,
            Geburtsdatum = utilisateur.BirthDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Telefon = utilisateur.PhoneNumber,
            Strasse = utilisateur.StreetAddress,
            Postleitzahl = utilisateur.ZipCode,
            Stadt = utilisateur.City,
            Land = UebersetzeLand(utilisateur.Country),
            ErstelltAm = utilisateur.CreatedAt?.ToString("O", CultureInfo.InvariantCulture)
        });
        return File(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(export, new JsonSerializerOptions { WriteIndented = true })), "application/json", ConstruireNomFichier("benutzer", "json"));
    }

    [HttpGet("/api/users/export/csv")]
    public async Task<IActionResult> ExporterCsv([FromQuery] string? search = null, CancellationToken annulation = default)
    {
        var session = ObtenirSession();
        if (session is null)
        {
            return ReponseNonAutorisee();
        }

        var resultat = await ObtenirTousLesUtilisateursAsync(search, annulation).ConfigureAwait(false);
        var csv = new StringBuilder();
        csv.AppendLine("BenutzerId,Vorname,Nachname,E-Mail,Geburtsdatum,Telefon,Strasse,Postleitzahl,Stadt,Land,ErstelltAm");
        foreach (var utilisateur in resultat)
        {
            csv.AppendLine(string.Join(",", new[]
            {
                Csv(utilisateur.UserId?.ToString(CultureInfo.InvariantCulture)),
                Csv(utilisateur.FirstName),
                Csv(utilisateur.LastName),
                Csv(utilisateur.Email),
                Csv(utilisateur.BirthDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                Csv(utilisateur.PhoneNumber),
                Csv(utilisateur.StreetAddress),
                Csv(utilisateur.ZipCode),
                Csv(utilisateur.City),
                Csv(UebersetzeLand(utilisateur.Country)),
                Csv(utilisateur.CreatedAt?.ToString("O", CultureInfo.InvariantCulture))
            }));
        }

        return File(Encoding.UTF8.GetBytes(csv.ToString()), "text/csv", ConstruireNomFichier("benutzer", "csv"));
    }

    [HttpGet("/api/users/export/pdf")]
    public async Task<IActionResult> ExporterPdf([FromQuery] string? search = null, CancellationToken annulation = default)
    {
        var session = ObtenirSession();
        if (session is null)
        {
            return ReponseNonAutorisee();
        }

        var statistiques = await ServiceSqlUtilisateurs.ObtenirStatistiquesAsync(annulation).ConfigureAwait(false);
        var utilisateurs = await ObtenirTousLesUtilisateursAsync(search, annulation).ConfigureAwait(false);

        QuestPDF.Settings.License = LicenseType.Community;
        var document = Document.Create(conteneur =>
        {
            conteneur.Page(page =>
            {
                page.Margin(30);
                page.Size(PageSizes.A4);
                page.DefaultTextStyle(style => style.FontSize(10));
                page.Content().Column(colonne =>
                {
                    colonne.Item().Text("Benutzerbericht").FontSize(20).Bold();
                    colonne.Item().Text($"Gesamt: {statistiques.Total}  |  Heute: {statistiques.RegisteredToday}  |  Diese Woche: {statistiques.RegisteredThisWeek}");
                    colonne.Item().PaddingTop(10).Table(table =>
                    {
                        table.ColumnsDefinition(definition =>
                        {
                            definition.ConstantColumn(35);
                            definition.RelativeColumn();
                            definition.RelativeColumn();
                            definition.RelativeColumn();
                            definition.RelativeColumn();
                        });

                        table.Header(entete =>
                        {
                            entete.Cell().Element(CellHeader).Text("ID");
                            entete.Cell().Element(CellHeader).Text("Vorname");
                            entete.Cell().Element(CellHeader).Text("Nachname");
                            entete.Cell().Element(CellHeader).Text("E-Mail");
                            entete.Cell().Element(CellHeader).Text("Land");
                        });

                        foreach (var utilisateur in utilisateurs)
                        {
                            table.Cell().Element(CellBody).Text(utilisateur.UserId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
                            table.Cell().Element(CellBody).Text(utilisateur.FirstName ?? string.Empty);
                            table.Cell().Element(CellBody).Text(utilisateur.LastName ?? string.Empty);
                            table.Cell().Element(CellBody).Text(utilisateur.Email ?? string.Empty);
                            table.Cell().Element(CellBody).Text(UebersetzeLand(utilisateur.Country));
                        }
                    });
                });
            });
        });

        return File(document.GeneratePdf(), "application/pdf", ConstruireNomFichier("benutzerbericht", "pdf"));
    }

    [HttpGet("/api/users/all")]
    public async Task<IActionResult> TousLesUtilisateurs([FromQuery] string? search = null, CancellationToken annulation = default)
    {
        var session = ObtenirSession();
        if (session is null)
        {
            return ReponseNonAutorisee();
        }

        var resultat = await ObtenirTousLesUtilisateursAsync(search, annulation).ConfigureAwait(false);
        return Ok(resultat);
    }

    private async Task<List<Utilisateur>> ObtenirTousLesUtilisateursAsync(string? search, CancellationToken annulation)
    {
        var tous = new List<Utilisateur>();
        var offset = 0;
        const int taillePage = 200;

        while (true)
        {
            var page = await ServiceSqlUtilisateurs.ListerAsync(taillePage, offset, search, annulation).ConfigureAwait(false);
            tous.AddRange(page.Users);
            if (tous.Count >= page.Total || page.Users.Count == 0)
            {
                break;
            }

            offset += taillePage;
        }

        return tous;
    }

    private bool CleApiValide()
    {
        var cleConfiguree = Environment.GetEnvironmentVariable("REGISTRATION_API_KEY")?.Trim();
        if (string.IsNullOrWhiteSpace(cleConfiguree))
        {
            cleConfiguree = _configurationFoundry.ApiKey?.Trim();
        }

        if (string.IsNullOrWhiteSpace(cleConfiguree))
        {
            return true;
        }

        var fournie = Request.Headers["X-API-Key"].FirstOrDefault() ?? Request.Headers["Authorization"].FirstOrDefault() ?? string.Empty;
        if (fournie.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            fournie = fournie[7..].Trim();
        }

        return string.Equals(fournie.Trim(), cleConfiguree, StringComparison.Ordinal);
    }

    private static string Csv(string? valeur)
    {
        if (string.IsNullOrEmpty(valeur))
        {
            return string.Empty;
        }

        return '"' + valeur.Replace("\"", "\"\"") + '"';
    }

    private static string ConstruireNomFichier(string prefixe, string extension)
    {
        return $"{prefixe}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.{extension}";
    }

    private static string UebersetzeLand(string? land)
    {
        if (string.IsNullOrWhiteSpace(land))
        {
            return string.Empty;
        }

        return land.Trim().ToLowerInvariant() switch
        {
            "germany" => "Deutschland",
            "de" => "Deutschland",
            "france" => "Frankreich",
            "fr" => "Frankreich",
            _ => land
        };
    }

    private static IContainer CellHeader(IContainer conteneur)
    {
        return conteneur.DefaultTextStyle(style => style.SemiBold()).PaddingVertical(4).PaddingHorizontal(2).BorderBottom(1).BorderColor(Colors.Grey.Lighten2);
    }

    private static IContainer CellBody(IContainer conteneur)
    {
        return conteneur.PaddingVertical(3).PaddingHorizontal(2).BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten3);
    }
}
