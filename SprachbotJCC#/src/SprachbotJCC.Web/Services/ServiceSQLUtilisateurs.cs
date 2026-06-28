using System.Globalization;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using SprachbotJCC.Web.Models;
using SprachbotJCC.Web.Models.Configuration;

namespace SprachbotJCC.Web.Services;

/// <summary>
/// SERVICE: SQL UTILISATEURS (User Database)
/// 
/// Zweck: Verwaltet alle Datenbank-Operationen für Benutzer
/// - CRUD: Create (Register), Read, Update, Delete
/// - Authentication: Dashboard login validation
/// - Schema-Detection: Auto-detects database column names
/// - Flexible Input: Supports field aliases (firstName/first_name, etc.)
/// 
/// Datenbank: Azure SQL mit optionaler AAD-Authentifizierung
/// 
/// Sicherheit:
/// - SQL Injection Prevention: Parametrisierte Queries
/// - AAD Support: Authentifizierung via Azure Active Directory
/// - Connection Pooling: SqlConnection mit automatischem Pooling
/// 
/// Besonderheiten:
/// - Schema-Agnostic: Erkennt Spalten automatisch (camelCase, snake_case, PascalCase)
/// - Lazy Schema Detection: Schema wird bei Bedarf geladen und gecacht
/// </summary>
public sealed class ServiceSQLUtilisateurs
{
    // ============================================
    // KONSTANTEN & MAPPINGS
    // ============================================
    
    // Azure SQL OAuth Scope für AAD-Authentifizierung
    private const string ScopeAzureSql = "https://database.windows.net/.default";

    /// <summary>
    /// Feldname-Mappings: Datenbank-Spalte -> Mögliche Input-Varianten
    /// Unterstützt mehrere Naming-Konventionen (camelCase, snake_case, PascalCase)
    /// 
    /// Beispiel:
    /// - "first_name" kann als: firstName, FirstName, oder first_name eingegeben werden
    /// - Dies ermöglicht flexible API-Payloads
    /// </summary>
    private static readonly Dictionary<string, string[]> CandidatsColonnes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["first_name"] = ["firstName", "FirstName", "first_name"],
        ["last_name"] = ["lastName", "LastName", "last_name"],
        ["birth_date"] = ["birthDate", "BirthDate", "birth_date"],
        ["email"] = ["email", "Email"],
        ["phone_number"] = ["phone", "Phone", "PhoneNumber", "phoneNumber", "phone_number"],
        ["street_address"] = ["street", "Street", "StreetAddress", "streetAddress", "street_address"],
        ["zip_code"] = ["zip", "Zip", "ZipCode", "zipCode", "zip_code"],
        ["city"] = ["city", "City"],
        ["country"] = ["country", "Country"],
        ["created_at"] = ["createdAt", "CreatedAt", "created_at"],
    };

    /// <summary>
    /// Mögliche Spalten-Namen für die Benutzer-ID
    /// Datenbanken verwenden unterschiedliche Konventionen
    /// </summary>
    private static readonly string[] CandidatsIdentifiant = ["id", "UserId", "userId", "user_id"];
    
    /// <summary>
    /// Erforderliche Felder für Benutzer-Registrierung
    /// Diese müssen bei der Erstellung eines neuen Benutzers vorhanden sein
    /// </summary>
    private static readonly string[] ChampsObligatoires = ["firstName", "lastName", "email", "birthDate", "phone", "street", "zip", "city", "country"];

    private readonly ConfigurationAzureSql _configuration;
    private readonly DefaultAzureCredential _defaultAzureCredential = new();
    private readonly SemaphoreSlim _verrouSchema = new(1, 1);  // Lock für Thread-sichere Schema-Detection
    private HashSet<string>? _colonnesCache;  // Gepufferte Spaltennamen (lazy-geladen)

    // ============================================
    // CONSTRUCTOR
    // ============================================
    
    /// <summary>
    /// Initialisiert den SQL-Service mit Konfigurationseinstellungen
    /// 
    /// Parameter:
    /// - configuration: Azure SQL Verbindungsdetails (Server, Database, User, Password)
    /// </summary>
    public ServiceSQLUtilisateurs(IOptions<ConfigurationAzureSql> configuration)
    {
        _configuration = configuration.Value;
    }

    // ============================================
    // PUBLIC METHODEN
    // ============================================

    /// <summary>
    /// Prüft, ob die Datenbank für das Dashboard konfiguriert ist
    /// 
    /// Rückgabe:
    /// - true: Connection String vorhanden ODER (Server + Database vorhanden)
    /// - false: Konfiguration unvollständig
    /// </summary>
    public bool EstConfigurePourTableauBord()
    {
        if (!string.IsNullOrWhiteSpace(ObtenirConnectionString()))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(ObtenirServeur())
            && !string.IsNullOrWhiteSpace(ObtenirBase());
    }

    /// <summary>
    /// Prüft, ob die Datenbank komplett konfiguriert ist (für API-Zugriff)
    /// 
    /// Rückgabe:
    /// - true: Dashboard-Konfiguration vorhanden UND
    ///          (AAD-Authentifizierung ODER SQL-Benutzer+Passwort ODER Connection String)
    /// - false: Authentifizierung fehlt
    /// </summary>
    public bool EstConfigure()
    {
        if (EstConfigurePourTableauBord())
        {
            return UtiliserAad() || !string.IsNullOrWhiteSpace(ObtenirUtilisateur()) && !string.IsNullOrWhiteSpace(ObtenirMotDePasse())
                || !string.IsNullOrWhiteSpace(ObtenirConnectionString());
        }

        return false;
    }

    /// <summary>
    /// Validiert Dashboard-Login-Anmeldedaten
    /// 
    /// Parameter:
    /// - utilisateur: Dashboard-Benutzername
    /// - motDePasse: Dashboard-Passwort
    /// - annulation: CancellationToken
    /// 
    /// Exceptions:
    /// - ExceptionInscriptionUtilisateur(400): Leere Anmeldedaten
    /// - ExceptionInscriptionUtilisateur(401): Ungültiges Passwort
    /// - ExceptionInscriptionUtilisateur(503): Datenbankfehler/Timeout
    /// </summary>
    public async Task VerifierConnexionAsync(string utilisateur, string motDePasse, CancellationToken annulation = default)
    {
        // Bereinige den Benutzernamen
        utilisateur = utilisateur.Trim();
        
        // Validiere Eingaben
        if (string.IsNullOrWhiteSpace(utilisateur) || string.IsNullOrWhiteSpace(motDePasse))
        {
            throw new ExceptionInscriptionUtilisateur("Username and password are required.", 400);
        }

        // Prüfe Datenbank-Konfiguration
        if (!EstConfigurePourTableauBord())
        {
            throw new ExceptionInscriptionUtilisateur("Database server is not configured on the server.", 503);
        }

        try
        {
            // Versuche, mit den gegebenen Anmeldedaten eine Verbindung zu öffnen
            await using var connexion = await OuvrirConnexionAsync(new IdentifiantsSql(utilisateur, motDePasse), annulation).ConfigureAwait(false);
            await using var commande = connexion.CreateCommand();
            commande.CommandText = "SELECT 1;";  // Einfache Test-Query
            await commande.ExecuteScalarAsync(annulation).ConfigureAwait(false);
        }
        catch (SqlException exception)
        {
            var message = exception.Message.ToLowerInvariant();
            
            // Spezifische Fehlerbehandlung für SQL-Fehler
            if (message.Contains("login failed") || exception.Number == 18456)
            {
                throw new ExceptionInscriptionUtilisateur("Invalid username or password.", 401);
            }

            if (exception.Number == -2 || message.Contains("timeout"))
            {
                throw new ExceptionInscriptionUtilisateur("Database connection timed out. Check SQL firewall/network and server availability.", 503);
            }

            LeverErreurSql(exception);
            throw;
        }
    }

    /// <summary>
    /// Registriere einen neuen Benutzer in der Datenbank
    /// 
    /// Parameter:
    /// - payload: JSON mit Benutzerdaten (firstName, lastName, email, etc.)
    /// - annulation: CancellationToken
    /// 
    /// Rückgabe:
    /// - ReponseInscriptionUtilisateur: userId, email, createdAt
    /// 
    /// Exceptions:
    /// - ExceptionInscriptionUtilisateur(409): Email existiert bereits
    /// - ExceptionInscriptionUtilisateur(400): Erforderliche Felder fehlen
    /// - ExceptionInscriptionUtilisateur(503): Datenbankfehler
    /// 
    /// Workflow:
    /// 1. Parse JSON Payload in Benutzer-Objekt
    /// 2. Auto-detect Spaltennamen aus der Datenbank
    /// 3. Validiere erforderliche Felder
    /// 4. Konstruiere INSERT-Query mit Feldnamen
    /// 5. Führe INSERT aus und hole die auto-generated User-ID
    /// </summary>
    public async Task<ReponseInscriptionUtilisateur> InscrireAsync(JsonElement payload, CancellationToken annulation = default)
    {
        // ============================================
        // SCHRITT 1: PARSE JSON PAYLOAD
        // ============================================
        var utilisateur = ConstruireDepuisPayload(payload);
        
        try
        {
            // Öffne eine Datenbankverbindung (mit AAD oder SQL-Authentifizierung)
            await using var connexion = await OuvrirConnexionAsync(null, annulation).ConfigureAwait(false);
            
            // ============================================
            // SCHRITT 2: AUTO-DETECT SPALTENNAMEN
            // ============================================
            // Detecte die tatsächlichen Spaltennamen aus der Datenbank
            // (Unterstützt camelCase, snake_case, PascalCase)
            var colonnes = await ObtenirColonnesAsync(connexion, annulation).ConfigureAwait(false);
            
            // ============================================
            // SCHRITT 3: KONSTRUIERE INSERT-QUERY
            // ============================================
            // Erstelle dynamische INSERT-Query mit den tatsächlichen Spaltennamen
            // und parametrisierte Queries zur SQL-Injection-Prävention
            var (requete, parametres) = ConstruireInsert(utilisateur, colonnes);

            // ============================================
            // SCHRITT 4: FÜHRE INSERT AUS
            // ============================================
            await using var commande = connexion.CreateCommand();
            commande.CommandText = requete;
            AjouterParametres(commande, parametres);
            await using var lecteur = await commande.ExecuteReaderAsync(annulation).ConfigureAwait(false);

            // ============================================
            // SCHRITT 5: HOLE AUTO-GENERATED USER-ID
            // ============================================
            // Lese die zurückgegebene User-ID und CreatedAt aus dem Result
            int? userId = null;
            DateTimeOffset? createdAt = null;
            if (await lecteur.ReadAsync(annulation).ConfigureAwait(false))
            {
                if (!lecteur.IsDBNull(0))
                {
                    userId = lecteur.GetInt32(0);
                }

                if (lecteur.FieldCount > 1 && !lecteur.IsDBNull(1))
                {
                    createdAt = ConvertirDateTemps(lecteur.GetValue(1));
                }
            }

            // Gebe erfolgreiche Registration zurück
            return new ReponseInscriptionUtilisateur
            {
                UserId = userId,
                Email = utilisateur.Email,
                CreatedAt = createdAt ?? DateTimeOffset.UtcNow
            };
        }
        catch (SqlException exception) when (EstConflitUnique(exception))
        {
            // Fehler: Email existiert bereits (Unique Constraint Verletzung)
            throw new ExceptionInscriptionUtilisateur($"A user with email {utilisateur.Email} is already registered.", 409);
        }
        catch (SqlException exception)
        {
            LeverErreurSql(exception);
            throw;
        }
    }

    /// <summary>
    /// Liste alle Benutzer auf (mit Pagination und optionaler Suche)
    /// 
    /// Parameter:
    /// - limit: Anzahl der Ergebnisse (1-200, Standard: 50)
    /// - offset: Anzahl der übersprungenen Ergebnisse (Pagination)
    /// - search: Optionale Suchzeichenfolge (durchsucht E-Mail, Vorname, Nachname)
    /// - annulation: CancellationToken
    /// 
    /// Rückgabe:
    /// - ResultatListeUtilisateurs: Liste von Benutzern + Gesamtanzahl
    /// </summary>
    public async Task<ResultatListeUtilisateurs> ListerAsync(int limit = 50, int offset = 0, string? search = null, CancellationToken annulation = default)
    {
        limit = Math.Clamp(limit, 1, 200);
        offset = Math.Max(0, offset);
        search = search?.Trim();

        await using var connexion = await OuvrirConnexionAsync(null, annulation).ConfigureAwait(false);
        var colonnes = await ObtenirColonnesAsync(connexion, annulation).ConfigureAwait(false);
        var colonnesSelection = ConstruireListeColonnes(colonnes);
        var idCol = ResoudreColonneId(colonnes);
        var emailCol = ResoudreColonne(colonnes, "email");
        var firstCol = ResoudreColonne(colonnes, "first_name");
        var lastCol = ResoudreColonne(colonnes, "last_name");
        var createdCol = ResoudreColonne(colonnes, "created_at");

        var where = ConstruireClauseRecherche(search, emailCol, firstCol, lastCol, out var parametresRecherche);

        await using var compteCommande = connexion.CreateCommand();
        compteCommande.CommandText = $"SELECT COUNT(*) FROM dbo.Users {where};";
        AjouterParametres(compteCommande, parametresRecherche);
        var total = Convert.ToInt32(await compteCommande.ExecuteScalarAsync(annulation).ConfigureAwait(false));

        var ordre = !string.IsNullOrWhiteSpace(createdCol)
            ? $"ORDER BY [{createdCol}] DESC"
            : $"ORDER BY [{idCol}] DESC";

        await using var commande = connexion.CreateCommand();
        commande.CommandText = $"SELECT {string.Join(", ", colonnesSelection)} FROM dbo.Users {where} {ordre} OFFSET @offset ROWS FETCH NEXT @limit ROWS ONLY;";
        AjouterParametres(commande, parametresRecherche);
        commande.Parameters.Add(new SqlParameter("@offset", offset));
        commande.Parameters.Add(new SqlParameter("@limit", limit));

        var utilisateurs = new List<Utilisateur>();
        await using var lecteur = await commande.ExecuteReaderAsync(annulation).ConfigureAwait(false);
        while (await lecteur.ReadAsync(annulation).ConfigureAwait(false))
        {
            utilisateurs.Add(ReconstituerUtilisateur(lecteur, colonnesSelection, colonnes));
        }

        return new ResultatListeUtilisateurs
        {
            Users = utilisateurs,
            Total = total,
            Limit = limit,
            Offset = offset
        };
    }

    public async Task<Utilisateur> ObtenirAsync(int id, CancellationToken annulation = default)
    {
        await using var connexion = await OuvrirConnexionAsync(null, annulation).ConfigureAwait(false);
        var colonnes = await ObtenirColonnesAsync(connexion, annulation).ConfigureAwait(false);
        var idCol = ResoudreColonneId(colonnes);
        var colonnesSelection = ConstruireListeColonnes(colonnes);

        await using var commande = connexion.CreateCommand();
        commande.CommandText = $"SELECT {string.Join(", ", colonnesSelection)} FROM dbo.Users WHERE [{idCol}] = @id;";
        commande.Parameters.Add(new SqlParameter("@id", id));

        await using var lecteur = await commande.ExecuteReaderAsync(annulation).ConfigureAwait(false);
        if (!await lecteur.ReadAsync(annulation).ConfigureAwait(false))
        {
            throw new ExceptionInscriptionUtilisateur($"User {id} not found.", 404);
        }

        return ReconstituerUtilisateur(lecteur, colonnesSelection, colonnes);
    }

    public async Task<Utilisateur> MettreAJourAsync(int id, JsonElement payload, CancellationToken annulation = default)
    {
        var utilisateur = ConstruireDepuisPayload(payload, autoriserIdManquant: true);
        try
        {
            await using var connexion = await OuvrirConnexionAsync(null, annulation).ConfigureAwait(false);
            var colonnes = await ObtenirColonnesAsync(connexion, annulation).ConfigureAwait(false);
            var idCol = ResoudreColonneId(colonnes);

            await using (var verification = connexion.CreateCommand())
            {
                verification.CommandText = $"SELECT 1 FROM dbo.Users WHERE [{idCol}] = @id;";
                verification.Parameters.Add(new SqlParameter("@id", id));
                var existe = await verification.ExecuteScalarAsync(annulation).ConfigureAwait(false);
                if (existe is null)
                {
                    throw new ExceptionInscriptionUtilisateur($"User {id} not found.", 404);
                }
            }

            var misesAJour = ConstruireUpdate(utilisateur, colonnes, id);
            if (misesAJour.SetParts.Count == 0)
            {
                throw new ExceptionInscriptionUtilisateur("No updatable columns resolved.", 503);
            }

            await using var commande = connexion.CreateCommand();
            commande.CommandText = $"UPDATE dbo.Users SET {string.Join(", ", misesAJour.SetParts)} WHERE [{idCol}] = @id;";
            foreach (var parametre in misesAJour.Parameters)
            {
                commande.Parameters.Add(parametre);
            }

            await commande.ExecuteNonQueryAsync(annulation).ConfigureAwait(false);
        }
        catch (SqlException exception) when (EstConflitUnique(exception))
        {
            throw new ExceptionInscriptionUtilisateur($"A user with email {utilisateur.Email} is already registered.", 409);
        }
        catch (SqlException exception)
        {
            LeverErreurSql(exception);
            throw;
        }

        return await ObtenirAsync(id, annulation).ConfigureAwait(false);
    }

    public async Task SupprimerAsync(int id, CancellationToken annulation = default)
    {
        await using var connexion = await OuvrirConnexionAsync(null, annulation).ConfigureAwait(false);
        var colonnes = await ObtenirColonnesAsync(connexion, annulation).ConfigureAwait(false);
        var idCol = ResoudreColonneId(colonnes);

        await using var commande = connexion.CreateCommand();
        commande.CommandText = $"DELETE FROM dbo.Users WHERE [{idCol}] = @id;";
        commande.Parameters.Add(new SqlParameter("@id", id));

        var rows = await commande.ExecuteNonQueryAsync(annulation).ConfigureAwait(false);
        if (rows == 0)
        {
            throw new ExceptionInscriptionUtilisateur($"User {id} not found.", 404);
        }
    }

    public async Task<StatistiquesUtilisateurs> ObtenirStatistiquesAsync(CancellationToken annulation = default)
    {
        await using var connexion = await OuvrirConnexionAsync(null, annulation).ConfigureAwait(false);
        var colonnes = await ObtenirColonnesAsync(connexion, annulation).ConfigureAwait(false);
        var createdCol = ResoudreColonne(colonnes, "created_at");
        var countryCol = ResoudreColonne(colonnes, "country");

        await using var commandeTotal = connexion.CreateCommand();
        commandeTotal.CommandText = "SELECT COUNT(*) FROM dbo.Users;";
        var total = Convert.ToInt32(await commandeTotal.ExecuteScalarAsync(annulation).ConfigureAwait(false));

        var registeredToday = 0;
        var registeredThisWeek = 0;
        if (!string.IsNullOrWhiteSpace(createdCol))
        {
            await using var commandeDates = connexion.CreateCommand();
            commandeDates.CommandText = $"""
                SELECT
                    SUM(CASE WHEN CAST([{createdCol}] AS date) = CAST(SYSUTCDATETIME() AS date) THEN 1 ELSE 0 END),
                    SUM(CASE WHEN [{createdCol}] >= DATEADD(day, -7, SYSUTCDATETIME()) THEN 1 ELSE 0 END)
                FROM dbo.Users;
                """;
            await using var lecteur = await commandeDates.ExecuteReaderAsync(annulation).ConfigureAwait(false);
            if (await lecteur.ReadAsync(annulation).ConfigureAwait(false))
            {
                registeredToday = lecteur.IsDBNull(0) ? 0 : lecteur.GetInt32(0);
                registeredThisWeek = lecteur.IsDBNull(1) ? 0 : lecteur.GetInt32(1);
            }
        }

        var byCountry = new List<StatistiquePays>();
        if (!string.IsNullOrWhiteSpace(countryCol))
        {
            await using var commandePays = connexion.CreateCommand();
            commandePays.CommandText = $"""
                SELECT [{countryCol}], COUNT(*)
                FROM dbo.Users
                WHERE [{countryCol}] IS NOT NULL AND LTRIM(RTRIM([{countryCol}])) <> ''
                GROUP BY [{countryCol}]
                ORDER BY COUNT(*) DESC;
                """;
            await using var lecteur = await commandePays.ExecuteReaderAsync(annulation).ConfigureAwait(false);
            while (await lecteur.ReadAsync(annulation).ConfigureAwait(false))
            {
                byCountry.Add(new StatistiquePays
                {
                    Country = lecteur.IsDBNull(0) ? string.Empty : lecteur.GetString(0),
                    Count = lecteur.IsDBNull(1) ? 0 : lecteur.GetInt32(1)
                });
            }
        }

        return new StatistiquesUtilisateurs
        {
            Total = total,
            RegisteredToday = registeredToday,
            RegisteredThisWeek = registeredThisWeek,
            ByCountry = byCountry
        };
    }

    public async Task<ReponseInscriptionUtilisateur> EnregistrerDepuisUtilisateurAsync(Utilisateur utilisateur, CancellationToken annulation = default)
    {
        var payload = JsonSerializer.SerializeToElement(utilisateur);
        return await InscrireAsync(payload, annulation).ConfigureAwait(false);
    }

    private async Task<SqlConnection> OuvrirConnexionAsync(IdentifiantsSql? identifiants, CancellationToken annulation)
    {
        var chaine = ConstruireChaineConnexion(identifiants);
        var connexion = new SqlConnection(chaine);

        if (UtiliserAad() && identifiants is null)
        {
            var jeton = await _defaultAzureCredential.GetTokenAsync(new TokenRequestContext([ScopeAzureSql]), annulation).ConfigureAwait(false);
            connexion.AccessToken = jeton.Token;
        }

        await connexion.OpenAsync(annulation).ConfigureAwait(false);
        return connexion;
    }

    private string ConstruireChaineConnexion(IdentifiantsSql? identifiants)
    {
        var connectionString = ObtenirConnectionString();
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            var builder = new SqlConnectionStringBuilder(connectionString);
            if (identifiants is not null)
            {
                builder.UserID = identifiants.Utilisateur;
                builder.Password = identifiants.MotDePasse;
                builder.Authentication = SqlAuthenticationMethod.SqlPassword;
            }

            return builder.ConnectionString;
        }

        var serveurConfig = ObtenirServeur();
        var baseConfig = ObtenirBase();
        if (string.IsNullOrWhiteSpace(serveurConfig) || string.IsNullOrWhiteSpace(baseConfig))
        {
            throw new ExceptionInscriptionUtilisateur("SQL is not configured. Set AZURE_SQL_SERVER and AZURE_SQL_DATABASE (or AZURE_SQL_CONNECTION_STRING).", 503);
        }

        var port = ObtenirPort();
        var serveur = serveurConfig.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)
            ? serveurConfig
            : $"tcp:{serveurConfig},{port}";

        var builderServeur = new SqlConnectionStringBuilder
        {
            DataSource = serveur,
            InitialCatalog = baseConfig,
            Encrypt = true,
            TrustServerCertificate = false,
            ConnectTimeout = 30,
            IntegratedSecurity = false,
            PersistSecurityInfo = false,
            ConnectRetryCount = 3,
            ConnectRetryInterval = 5,
            UserID = identifiants?.Utilisateur ?? ObtenirUtilisateur(),
            Password = identifiants?.MotDePasse ?? ObtenirMotDePasse(),
            Pooling = true,
        };

        if (identifiants is null && UtiliserAad())
        {
            builderServeur.Remove("User ID");
            builderServeur.Remove("Password");
            builderServeur.Authentication = SqlAuthenticationMethod.ActiveDirectoryDefault;
        }

        return builderServeur.ConnectionString;
    }

    private string ObtenirConnectionString()
    {
        if (!string.IsNullOrWhiteSpace(_configuration.ConnectionString))
        {
            return _configuration.ConnectionString.Trim();
        }

        return (Environment.GetEnvironmentVariable("AZURE_SQL_CONNECTION_STRING") ?? string.Empty).Trim();
    }

    private string ObtenirServeur()
    {
        if (!string.IsNullOrWhiteSpace(_configuration.Server))
        {
            return _configuration.Server.Trim();
        }

        return (Environment.GetEnvironmentVariable("AZURE_SQL_SERVER") ?? string.Empty).Trim();
    }

    private string ObtenirBase()
    {
        if (!string.IsNullOrWhiteSpace(_configuration.Database))
        {
            return _configuration.Database.Trim();
        }

        return (Environment.GetEnvironmentVariable("AZURE_SQL_DATABASE") ?? string.Empty).Trim();
    }

    private int ObtenirPort()
    {
        var viaEnv = Environment.GetEnvironmentVariable("AZURE_SQL_PORT") ?? string.Empty;
        if (int.TryParse(viaEnv, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) && port > 0)
        {
            return port;
        }

        var viaConfig = _configuration.Port;
        if (viaConfig > 0)
        {
            return viaConfig;
        }

        return 1433;
    }

    private string ObtenirUtilisateur()
    {
        if (!string.IsNullOrWhiteSpace(_configuration.User))
        {
            return _configuration.User.Trim();
        }

        return (Environment.GetEnvironmentVariable("AZURE_SQL_USER") ?? string.Empty).Trim();
    }

    private string ObtenirMotDePasse()
    {
        if (!string.IsNullOrWhiteSpace(_configuration.Password))
        {
            return _configuration.Password;
        }

        return Environment.GetEnvironmentVariable("AZURE_SQL_PASSWORD") ?? string.Empty;
    }

    private bool UtiliserAad()
    {
        var explicite = Environment.GetEnvironmentVariable("AZURE_SQL_USE_AAD")?.Trim().ToLowerInvariant();
        if (explicite is "1" or "true" or "yes")
        {
            return true;
        }

        if (explicite is "0" or "false" or "no")
        {
            return false;
        }

        if (_configuration.UseAad)
        {
            return true;
        }

        return string.IsNullOrWhiteSpace(ObtenirMotDePasse());
    }

    private async Task<HashSet<string>> ObtenirColonnesAsync(SqlConnection connexion, CancellationToken annulation)
    {
        if (_colonnesCache is not null)
        {
            return _colonnesCache;
        }

        await _verrouSchema.WaitAsync(annulation).ConfigureAwait(false);
        try
        {
            if (_colonnesCache is not null)
            {
                return _colonnesCache;
            }

            await using var commande = connexion.CreateCommand();
            commande.CommandText = """
                SELECT COLUMN_NAME
                FROM INFORMATION_SCHEMA.COLUMNS
                WHERE TABLE_SCHEMA = 'dbo' AND TABLE_NAME = 'Users';
                """;

            var colonnes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using var lecteur = await commande.ExecuteReaderAsync(annulation).ConfigureAwait(false);
            while (await lecteur.ReadAsync(annulation).ConfigureAwait(false))
            {
                if (!lecteur.IsDBNull(0))
                {
                    colonnes.Add(lecteur.GetString(0));
                }
            }

            if (colonnes.Count == 0)
            {
                throw new ExceptionInscriptionUtilisateur("Table dbo.Users was not found or has no columns.", 503);
            }

            _colonnesCache = colonnes;
            return colonnes;
        }
        finally
        {
            _verrouSchema.Release();
        }
    }

    private static string ResoudreColonneId(HashSet<string> colonnes)
    {
        foreach (var candidat in CandidatsIdentifiant)
        {
            if (colonnes.Contains(candidat))
            {
                return candidat;
            }
        }

        throw new ExceptionInscriptionUtilisateur("dbo.Users has no id column.", 503);
    }

    private static string? ResoudreColonne(HashSet<string> colonnes, string logique)
    {
        if (!CandidatsColonnes.TryGetValue(logique, out var candidats))
        {
            return null;
        }

        foreach (var candidat in candidats)
        {
            if (colonnes.Contains(candidat))
            {
                return candidat;
            }
        }

        return null;
    }

    private static List<string> ConstruireListeColonnes(HashSet<string> colonnes)
    {
        var resultat = new List<string>
        {
            $"[{ResoudreColonneId(colonnes)}]"
        };

        foreach (var logique in CandidatsColonnes.Keys)
        {
            var colonne = ResoudreColonne(colonnes, logique);
            if (!string.IsNullOrWhiteSpace(colonne))
            {
                var ecrite = $"[{colonne}]";
                if (!resultat.Contains(ecrite, StringComparer.OrdinalIgnoreCase))
                {
                    resultat.Add(ecrite);
                }
            }
        }

        return resultat;
    }

    private static string ConstruireClauseRecherche(string? search, string? emailCol, string? firstCol, string? lastCol, out List<SqlParameter> parametres)
    {
        parametres = [];
        if (string.IsNullOrWhiteSpace(search))
        {
            return string.Empty;
        }

        var clauses = new List<string>();
        if (!string.IsNullOrWhiteSpace(emailCol))
        {
            clauses.Add($"[{emailCol}] LIKE @search");
            parametres.Add(new SqlParameter("@search", $"%{search}%"));
        }

        if (!string.IsNullOrWhiteSpace(firstCol))
        {
            clauses.Add($"[{firstCol}] LIKE @search");
        }

        if (!string.IsNullOrWhiteSpace(lastCol))
        {
            clauses.Add($"[{lastCol}] LIKE @search");
        }

        return clauses.Count == 0 ? string.Empty : "WHERE " + string.Join(" OR ", clauses);
    }

    private static void AjouterParametres(SqlCommand commande, IEnumerable<SqlParameter> parametres)
    {
        foreach (var parametre in parametres)
        {
            // SqlParameter cannot belong to multiple SqlParameterCollection instances.
            var clone = new SqlParameter(parametre.ParameterName, parametre.Value ?? DBNull.Value)
            {
                SqlDbType = parametre.SqlDbType,
                Size = parametre.Size,
                Direction = parametre.Direction,
                IsNullable = parametre.IsNullable,
                Precision = parametre.Precision,
                Scale = parametre.Scale
            };
            commande.Parameters.Add(clone);
        }
    }

    private static Utilisateur ReconstituerUtilisateur(SqlDataReader lecteur, List<string> colonnesSelection, HashSet<string> colonnesConnues)
    {
        var valeurs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < colonnesSelection.Count; index++)
        {
            var nomColonne = colonnesSelection[index].Trim('[', ']');
            valeurs[nomColonne] = lecteur.IsDBNull(index) ? null : lecteur.GetValue(index);
        }

        object? LireLogique(string logique)
        {
            var colonne = ResoudreColonne(colonnesConnues, logique);
            if (string.IsNullOrWhiteSpace(colonne) || !valeurs.TryGetValue(colonne, out var valeur))
            {
                return null;
            }

            return valeur switch
            {
                DateTime dateTime => dateTime,
                DateTimeOffset offset => offset,
                DateOnly dateOnly => dateOnly,
                _ => valeur
            };
        }

        var utilisateur = new Utilisateur
        {
            UserId = valeurs.TryGetValue(ResoudreColonneId(colonnesConnues), out var idValeur) && idValeur is not null ? Convert.ToInt32(idValeur, CultureInfo.InvariantCulture) : null,
            FirstName = LireLogique("first_name")?.ToString(),
            LastName = LireLogique("last_name")?.ToString(),
            Email = LireLogique("email")?.ToString(),
            BirthDate = ConvertirDateSeule(LireLogique("birth_date")),
            PhoneNumber = LireLogique("phone_number")?.ToString(),
            StreetAddress = LireLogique("street_address")?.ToString(),
            ZipCode = LireLogique("zip_code")?.ToString(),
            City = LireLogique("city")?.ToString(),
            Country = LireLogique("country")?.ToString(),
            CreatedAt = ConvertirDateTemps(LireLogique("created_at"))
        };

        return utilisateur;
    }

    private static DateOnly? ConvertirDateSeule(object? valeur)
    {
        if (valeur is null)
        {
            return null;
        }

        return valeur switch
        {
            DateOnly dateOnly => dateOnly,
            DateTime dateTime => DateOnly.FromDateTime(dateTime),
            DateTimeOffset dateTimeOffset => DateOnly.FromDateTime(dateTimeOffset.DateTime),
            string texte when DateOnly.TryParse(texte, CultureInfo.InvariantCulture, DateTimeStyles.None, out var resultat) => resultat,
            _ => null
        };
    }

    private static DateTimeOffset? ConvertirDateTemps(object? valeur)
    {
        if (valeur is null)
        {
            return null;
        }

        return valeur switch
        {
            DateTimeOffset dateTimeOffset => dateTimeOffset,
            DateTime dateTime => new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc)),
            string texte when DateTimeOffset.TryParse(texte, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var resultat) => resultat,
            _ => null
        };
    }

    private static DateOnly? AnalyserDateNaissance(string? texte)
    {
        if (string.IsNullOrWhiteSpace(texte))
        {
            return null;
        }

        var nettoye = texte.Trim();
        var formats = new[] { "yyyy-MM-dd", "dd.MM.yyyy", "dd/MM/yyyy", "dd-MM-yyyy" };
        if (DateOnly.TryParseExact(nettoye, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateExacte))
        {
            return dateExacte;
        }

        if (DateOnly.TryParse(nettoye[..Math.Min(10, nettoye.Length)], CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateIso))
        {
            return dateIso;
        }

        throw new ExceptionInscriptionUtilisateur("birthDate must be YYYY-MM-DD (DD.MM.YYYY is also accepted).", 400);
    }

    private static Utilisateur ConstruireDepuisPayload(JsonElement payload, bool autoriserIdManquant = false)
    {
        string? Lire(params string[] noms)
        {
            var rechercheDirecte = LireDepuisElement(payload, noms);
            if (!string.IsNullOrWhiteSpace(rechercheDirecte))
            {
                return rechercheDirecte;
            }

            var valeursNidifiees = CollecterValeursNormalisees(payload);
            foreach (var nom in noms)
            {
                if (valeursNidifiees.TryGetValue(Normaliser(nom), out var valeur) && !string.IsNullOrWhiteSpace(valeur))
                {
                    return valeur;
                }
            }

            return null;
        }

        var prenom = Lire("firstName", "first_name", "firstname", "givenName", "given_name", "prenom");
        var nom = Lire("lastName", "last_name", "lastname", "familyName", "family_name", "surname", "nom");
        var email = (Lire("email", "emailAddress", "mail") ?? string.Empty).Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(prenom) || string.IsNullOrWhiteSpace(nom))
        {
            var fullName = Lire("fullName", "full_name", "name", "displayName");
            if (!string.IsNullOrWhiteSpace(fullName))
            {
                var parts = fullName.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length >= 2)
                {
                    prenom ??= parts[0];
                    nom ??= string.Join(' ', parts.Skip(1));
                }
            }
        }

        if (string.IsNullOrWhiteSpace(prenom) || string.IsNullOrWhiteSpace(nom))
        {
            throw new ExceptionInscriptionUtilisateur("firstName and lastName are required.", 400);
        }

        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@') || email.StartsWith("none@", StringComparison.OrdinalIgnoreCase) || email.StartsWith("null@", StringComparison.OrdinalIgnoreCase) || email.StartsWith("undefined@", StringComparison.OrdinalIgnoreCase) || email.StartsWith("n/a@", StringComparison.OrdinalIgnoreCase) || email.StartsWith("na@", StringComparison.OrdinalIgnoreCase) || email.StartsWith("unknown@", StringComparison.OrdinalIgnoreCase))
        {
            throw new ExceptionInscriptionUtilisateur("A valid email is required.", 400);
        }

        var birthDate = AnalyserDateNaissance(Lire("birthDate", "birth_date", "dateOfBirth", "dob"));
        var phone = Lire("phone", "phoneNumber", "phone_number", "telephone", "mobile", "mobilePhone");
        var street = ConstruireAdresse(payload, Lire);
        var zip = Lire("zip", "zipCode", "zip_code", "postalCode", "postal_code", "postcode");
        var city = Lire("city", "town", "ville", "municipality");
        var country = Lire("country", "pays", "countryCode");

        var manquants = new List<string>();
        if (birthDate is null) manquants.Add("birthDate");
        if (string.IsNullOrWhiteSpace(phone)) manquants.Add("phone");
        if (string.IsNullOrWhiteSpace(street)) manquants.Add("street");
        if (string.IsNullOrWhiteSpace(zip)) manquants.Add("zip");
        if (string.IsNullOrWhiteSpace(city)) manquants.Add("city");
        if (string.IsNullOrWhiteSpace(country)) manquants.Add("country");

        if (manquants.Count > 0)
        {
            throw new ExceptionInscriptionUtilisateur("Missing required fields: " + string.Join(", ", manquants) + ".", 400);
        }

        return new Utilisateur
        {
            FirstName = prenom,
            LastName = nom,
            Email = email,
            BirthDate = birthDate,
            PhoneNumber = phone,
            StreetAddress = street,
            ZipCode = zip,
            City = city,
            Country = country
        };
    }

    private static string? ConstruireAdresse(JsonElement payload, Func<string[], string?> lire)
    {
        var rue = lire([
            "street", "streetAddress", "street_address", "streetName", "addressLine", "addressLine1", "address1", "address"
        ]);
        var numero = lire([
            "houseNumber", "house_number", "houseNo", "house_no", "streetNo", "street_no", "streetNumber", "street_number", "buildingNumber", "building_number", "numeroMaison", "numero_maison"
        ]);

        if (string.IsNullOrWhiteSpace(rue))
        {
            return numero;
        }

        if (string.IsNullOrWhiteSpace(numero))
        {
            return rue;
        }

        if (rue.Contains(numero, StringComparison.OrdinalIgnoreCase))
        {
            return rue;
        }

        return $"{rue} {numero}";
    }

    private static string? LireDepuisElement(JsonElement element, IEnumerable<string> noms)
    {
        foreach (var nom in noms)
        {
            if (TryGetPropertyIgnoreCase(element, nom, out var valeur) && valeur.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
            {
                if (valeur.ValueKind == JsonValueKind.String)
                {
                    var texte = valeur.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(texte))
                    {
                        return texte;
                    }
                }
                else if (valeur.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                {
                    return valeur.ToString();
                }
            }
        }

        return null;
    }

    private static Dictionary<string, string> CollecterValeursNormalisees(JsonElement racine)
    {
        var valeurs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void Visiter(JsonElement noeud)
        {
            switch (noeud.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var propriete in noeud.EnumerateObject())
                    {
                        if (propriete.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                        {
                            Visiter(propriete.Value);
                            continue;
                        }

                        if (propriete.Value.ValueKind == JsonValueKind.String)
                        {
                            var texte = propriete.Value.GetString()?.Trim();
                            if (string.IsNullOrWhiteSpace(texte))
                            {
                                continue;
                            }

                            var cle = Normaliser(propriete.Name);
                            if (!valeurs.ContainsKey(cle))
                            {
                                valeurs[cle] = texte;
                            }
                        }
                    }
                    break;
                case JsonValueKind.Array:
                    foreach (var element in noeud.EnumerateArray())
                    {
                        Visiter(element);
                    }
                    break;
            }
        }

        Visiter(racine);
        return valeurs;
    }

    private static string Normaliser(string valeur)
    {
        var builder = new StringBuilder(valeur.Length);
        foreach (var caractere in valeur.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(caractere))
            {
                builder.Append(caractere);
            }
        }

        return builder.ToString();
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string nom, out JsonElement valeur)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var propriete in element.EnumerateObject())
            {
                if (string.Equals(propriete.Name, nom, StringComparison.OrdinalIgnoreCase))
                {
                    valeur = propriete.Value;
                    return true;
                }
            }
        }

        valeur = default;
        return false;
    }

    private static (List<string> SetParts, List<SqlParameter> Parameters) ConstruireUpdate(Utilisateur utilisateur, HashSet<string> colonnes, int id)
    {
        var setParts = new List<string>();
        var parameters = new List<SqlParameter>();

        void Ajouter(string logique, object? valeur)
        {
            var colonne = ResoudreColonne(colonnes, logique);
            if (string.IsNullOrWhiteSpace(colonne) || valeur is null)
            {
                return;
            }

            var nomParametre = $"@{logique}";
            setParts.Add($"[{colonne}] = {nomParametre}");
            parameters.Add(new SqlParameter(nomParametre, valeur));
        }

        Ajouter("first_name", utilisateur.FirstName);
        Ajouter("last_name", utilisateur.LastName);
        Ajouter("birth_date", utilisateur.BirthDate?.ToDateTime(TimeOnly.MinValue));
        Ajouter("email", utilisateur.Email);
        Ajouter("phone_number", utilisateur.PhoneNumber);
        Ajouter("street_address", utilisateur.StreetAddress);
        Ajouter("zip_code", utilisateur.ZipCode);
        Ajouter("city", utilisateur.City);
        Ajouter("country", utilisateur.Country);

        parameters.Add(new SqlParameter("@id", id));
        return (setParts, parameters);
    }

    private static (string Requete, List<SqlParameter> Parametres) ConstruireInsert(Utilisateur utilisateur, HashSet<string> colonnes)
    {
        var idColonne = ResoudreColonneId(colonnes);
        var colonnesEcrites = new List<string>();
        var valeurs = new List<string>();
        var parametres = new List<SqlParameter>();

        void Ajouter(string logique, object? valeur)
        {
            var colonne = ResoudreColonne(colonnes, logique);
            if (string.IsNullOrWhiteSpace(colonne) || valeur is null)
            {
                return;
            }

            colonnesEcrites.Add($"[{colonne}]");
            valeurs.Add($"@{logique}");
            parametres.Add(new SqlParameter($"@{logique}", valeur));
        }

        Ajouter("first_name", utilisateur.FirstName!);
        Ajouter("last_name", utilisateur.LastName!);
        Ajouter("birth_date", utilisateur.BirthDate?.ToDateTime(TimeOnly.MinValue));
        Ajouter("email", utilisateur.Email!);
        Ajouter("phone_number", utilisateur.PhoneNumber!);
        Ajouter("street_address", utilisateur.StreetAddress!);
        Ajouter("zip_code", utilisateur.ZipCode!);
        Ajouter("city", utilisateur.City!);
        Ajouter("country", utilisateur.Country!);

        var createdColonne = ResoudreColonne(colonnes, "created_at");
        if (!string.IsNullOrWhiteSpace(createdColonne))
        {
            colonnesEcrites.Add($"[{createdColonne}]");
            valeurs.Add("SYSUTCDATETIME()");
        }

        if (colonnesEcrites.Count == 0)
        {
            throw new ExceptionInscriptionUtilisateur("No writable columns resolved for dbo.Users.", 503);
        }

        var requete = new StringBuilder();
        requete.Append($"INSERT INTO dbo.Users ({string.Join(", ", colonnesEcrites)}) ");
        requete.Append($"OUTPUT INSERTED.[{idColonne}] ");
        requete.Append($"VALUES ({string.Join(", ", valeurs)});");

        return (requete.ToString(), parametres);
    }

    private static bool EstConflitUnique(SqlException exception)
    {
        var texte = exception.Message.ToUpperInvariant();
        return texte.Contains("UNIQUE") || exception.Number == 2627 || exception.Number == 2601;
    }

    private static void LeverErreurSql(SqlException exception)
    {
        var message = exception.Message.ToLowerInvariant();
        if (message.Contains("not allowed to access the server") || exception.Number == 40615)
        {
            throw new ExceptionInscriptionUtilisateur(
                "Database firewall blocked the server. In Azure Portal, open the SQL server Networking page and allow Azure services, or add this App Service outbound IPs.",
                503);
        }

        throw new ExceptionInscriptionUtilisateur($"Database error: {exception.Message}", 500);
    }
}
