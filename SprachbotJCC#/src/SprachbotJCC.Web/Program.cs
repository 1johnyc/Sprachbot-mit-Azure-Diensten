// ============================================
// SPRACHBOT JCC# - HAUPTPROGRAMM
// ============================================
// Dieses Programm initialisiert die ASP.NET Core Web-Anwendung für den Sprachbot-Chatdienst.
// Es konfiguriert alle Azure-Services, Middleware und Abhängigkeiten.

using System.Net.WebSockets;
using Microsoft.AspNetCore.HttpOverrides;
using SprachbotJCC.Web.Models.Configuration;
using SprachbotJCC.Web.Services;

// BUILDER: Erstelle die Web-Anwendungskonfiguration

var builder = WebApplication.CreateBuilder(args);


// KONFIGURATION LADEN
// Lädt Konfigurationseinstellungen aus:
//  appsettings.json (Standard)
//  appsettings.{Environment}.json (Umgebungsspezifisch)
//  User Secrets (Entwicklung)
//  Umgebungsvariablen (Produktion)
builder.Configuration.AddEnvironmentVariables();


// AZURE-SERVICES KONFIGURIEREN
// Bindet Konfigurationssektionen an typsichere Klassen:

//  Azure SQL Datenbank  Benutzer-Verwaltung
//    Speichert: Benutzerdaten, E-Mails, Telefone, Adressen, Geburtsdaten
builder.Services.Configure<ConfigurationAzureSql>(builder.Configuration.GetSection("AzureSql"));

//  Azure Foundry (AI Agent) - Chat-Funktion
//    Verarbeitet Natürlichsprachliche Anfragen, Registrierungsdialog
builder.Services.Configure<ConfigurationFoundry>(builder.Configuration.GetSection("Foundry"));

//  Azure VoiceLive  Sprach-zu-Text und Text-zu-Sprach
//    Verarbeitet: Echtzeit-Sprachkonvertierung über WebSocket
builder.Services.Configure<ConfigurationVoiceLive>(builder.Configuration.GetSection("VoiceLive"));

// 4. Application Settings - Allgemeine Einstellungen
//    Speichert: Cookie-Sicherheit, Session-Timeout, etc.
builder.Services.Configure<ConfigurationApplication>(builder.Configuration.GetSection("Application"));


// HTTP-CLIENT UND MVC REGISTRIEREN

builder.Services.AddHttpClient();  // Für externe API-Anfragen
builder.Services.AddControllersWithViews();  // Für API-Controller und Views


// HTTPS UMLEITUNGSRICHTLINIE
// Erzwingt HTTPS auf Port 5243 für alle Anfragen
builder.Services.AddHttpsRedirection(options =>
{
    // Definiere den HTTPS-Zielport (Standardport 443, hier 5243 für Entwicklung)
    options.HttpsPort = 5243;
});


// PROXY-HEADER-VERARBEITUNG (FÜR AZURE APP SERVICE)
// Verarbeitet X-Forwarded-* Header von Reverse Proxies
// Ermöglicht es der App, die echte Client-IP und das echte HTTPS-Protokoll zu erkennen
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    // Verarbeite: X-Forwarded-For (Client-IP) und X-Forwarded-Proto (HTTP/HTTPS)
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // Akzeptiere Header von beliebigen Proxies (Produktion: einschränken auf bekannte IPs)
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

// SERVICES REGISTRIEREN (Dependency Injection)
// Alle Services als Singleton (werden einmal erstellt und wiederverwendet)

//  Dashboard-Sitzungsverwaltung (Session Manager)
//    Zweck: Authentifizierung, Benutzerstatusverf
builder.Services.AddSingleton<ServiceSessionsTableauBord>();

//  OpenAPI-Spezifikation Loader
//    Zweck: Lädt und parst die Registrierungs-API-Definition aus register-user.yaml
builder.Services.AddSingleton<ServiceOpenApiInscription>();

//  Azure Foundry AI Agent Service
//    Zweck: Kommuniziert mit dem Azure AI Agent für Benutzerdialog und Registrierung
builder.Services.AddSingleton<ServiceAzureFoundry>();

//  Azure Voice Live Service
//    Zweck: Verwaltet WebSocket-Verbindungen für Sprach-Chat (bidirektionale Kommunikation)
builder.Services.AddSingleton<ServiceAzureVoiceLive>();

//  SQL-Benutzer Service
//    Zweck: CRUD-Operationen für Benutzer in Azure SQL Datenbank
builder.Services.AddSingleton<ServiceSQLUtilisateurs>();


// APP BAUEN (BUILD)
// Erstelle die WebApplication aus der Konfiguration
var app = builder.Build();


// EXCEPTION HANDLING & SICHERHEIT (PRODUKTION)
// Diese Einstellungen gelten nur in Produktionsumgebung
if (!app.Environment.IsDevelopment())
{
    // Bei Ausnahmen: Benutzer zu benutzerdefinierten Fehlerseite "/erreur" leiten
    app.UseExceptionHandler("/erreur");
    
    // HSTS (HTTP Strict Transport Security) aktivieren
    // Erzwingt HTTPS für 30 Tage im Browser-Cache
    app.UseHsts();
}

// MIDDLEWARE PIPELINE KONFIGURIEREN
// Die Reihenfolge ist wichtig! Jede Middleware verarbeitet die Anfrage in dieser Reihenfolge:

// 1. Proxy-Header Middleware
//    Verarbeitet X-Forwarded-* Header (für Azure App Service und Reverse Proxies)
app.UseForwardedHeaders();

// 2. HTTPS Umleitung Middleware
//    Leitet HTTP-Anfragen auf HTTPS um (http://... -> https://...)
app.UseHttpsRedirection();

// 3. Statische Dateien Middleware
//    Serviert CSS, JavaScript, Bilder aus dem wwwroot-Verzeichnis
app.UseStaticFiles();

// 4. Routing Middleware
//    Matchet URL-Pfade mit Controllers und Actions
app.UseRouting();

// 5. WebSocket Support Middleware
//    Aktiviert WebSocket-Verbindungen für Sprach-Chat
app.UseWebSockets();

// CUSTOM MIDDLEWARE: WebSocket Handler für Sprach-Chat
// Behandelt WebSocket-Verbindungen für Sprach-Chat (/voice/ws/{clientId})
// Alle anderen Anfragen werden an die nächste Middleware weitergeleitet
app.Use(async (context, next) =>
{
    // Prüfe: Ist dies eine WebSocket-Anfrage an /voice/ws/*?
    if (context.Request.Path.StartsWithSegments("/voice/ws", out var remainder) && context.WebSockets.IsWebSocketRequest)
    {
        // Extrahiere die Client-ID aus der URL (z.B. /voice/ws/abc123 -> clientId = "abc123")
        var clientId = (remainder.Value ?? string.Empty).Trim('/');
        
        // Nur verarbeiten wenn Client-ID vorhanden
        if (!string.IsNullOrWhiteSpace(clientId))
        {
            // Erstelle einen neuen Service-Scope für diese Anfrage
            using var scope = app.Services.CreateScope();
            
            // Hole die Voice-Service-Instanz
            var serviceVoix = scope.ServiceProvider.GetRequiredService<ServiceAzureVoiceLive>();
            
            // Akzeptiere den WebSocket
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            
            // Starte die Sprach-Chat-Verwaltung (blockierend, bis WebSocket geschlossen)
            await serviceVoix.GererWebSocketAsync(socket, clientId, context.RequestAborted);
            
            return; // Beende die Middleware-Pipeline (Request ist fertig)
        }
    }

    // Für alle anderen Anfragen: Rufe die nächste Middleware auf
    await next();
});

// ROUTE MAPPING
// Registriere Attribute-Routen (z.B. [HttpPost("/chat")])
app.MapControllers();

// Registriere Standard-MVC-Route als Fallback für Convention-based Routing
// Pattern: /ControllerName/ActionName/id
// Standard: /Accueil/Index (Home-Page)
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Accueil}/{action=Index}/{id?}");

// ANWENDUNG STARTEN
// ============================================
// Lausche auf eingehende HTTP-Anfragen und verarbeite sie
// Die App läuft dann auf https://localhost:5243 und http://localhost:5080
app.Run();
