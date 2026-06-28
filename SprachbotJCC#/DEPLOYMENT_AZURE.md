# SprachbotJCC# - Azure Deploymentbericht

## Bereitstellungsstatus: ✅ Erfolgreich und funktionsfähig

Datum: 2026-06-28  
Anwendung: SprachbotJCC# (ASP.NET Core 10, C#)  
Umgebung: Produktion  
Gesamtstatus: Chat, Dashboard und Voice sind aktiv

---

## Live-URLs

| Komponente | URL | Status |
|-----------|-----|--------|
| Startseite | https://sprachbotjcc-24366.azurewebsites.net | ✅ Live |
| Dashboard | https://sprachbotjcc-24366.azurewebsites.net/dashboard | ✅ Live |
| Health | https://sprachbotjcc-24366.azurewebsites.net/health | ✅ Live |
| Chat-Endpunkt | https://sprachbotjcc-24366.azurewebsites.net/chat | ✅ Live |
| Voice-Konfiguration | https://sprachbotjcc-24366.azurewebsites.net/voice/config | ✅ Live |

---

## Azure-Infrastruktur

### Ressourcengruppe
- Name: rg-sprachbotjcc-prod
- Region: Sweden Central

### App Service
- Name: sprachbotjcc-24366
- Plan: plan-sprachbotjcc-f1
- SKU: F1 (Free)
- Betriebssystem: Windows
- Runtime: .NET 10
- Zustand: Running
- HTTPS: Erzwingung aktiv
- WebSockets: Aktiv

### Bereitstellungsmethode
- Typ: ZIP-Deployment mit Azure CLI (OneDeploy)
- Ablauf: dotnet publish (Release) -> ZIP -> az webapp deploy --type zip

---

## Verifizierter Funktionsstand

### Smoke-Test (Produktion)
Folgende Prüfungen wurden erfolgreich ausgeführt:

```text
GET  /health
GET  /
GET  /dashboard
GET  /openapi/register-user.json
GET  /openapi/register-user.yaml
GET  /voice/config
GET  /api/dashboard/session
POST /chat
```

Ergebnis: Alle Tests PASS.

### Voice (Wichtig)
Voice ist auf die Agent-Voice aus Azure Foundry ausgerichtet.

Aktiver Stand:
- Foundry-Agent: Agentclu
- Foundry-Agent-Version: 14
- Foundry-Voice aus Agent-Metadaten: en-US-AvaMultilingualNeural
- Deployed Voice-Config: en-US-AvaMultilingualNeural

Damit ist sichergestellt, dass im Deployment dieselbe Voice verwendet wird wie im Agent.

---

## Relevante App Settings (Produktion)

Die folgenden Einstellungen sind maßgeblich für Chat und Voice:

- Foundry:Endpoint
- Foundry:ProjectName
- Foundry:AgentName
- Foundry:AgentVersion
- Foundry:ApiKey
- VoiceLive:Endpoint
- VoiceLive:Project
- VoiceLive:AgentName
- VoiceLive:AgentVersion
- VoiceLive:Voice
- VOICELIVE_VOICE

Hinweis: VoiceLive:Voice und VOICELIVE_VOICE sind auf en-US-AvaMultilingualNeural gesetzt, damit kein unerwarteter Fallback auf eine andere Stimme passiert.

---

## Schnelltest in der Produktion

1. Seite öffnen: https://sprachbotjcc-24366.azurewebsites.net
2. Browser hart neu laden: Ctrl+F5
3. Im Voice-Bereich erst Trennen, dann Verbinden
4. Mikrofon erlauben
5. Eine kurze Phrase sprechen

Erwartung:
- Status wechselt Hoert zu -> Denkt nach -> Spricht
- Antwort kommt als Audio und Text zurück

---

## Monitoring und Logs

Live-Logs:

```powershell
az webapp log tail --resource-group rg-sprachbotjcc-prod --name sprachbotjcc-24366
```

Health-Check:

```powershell
curl https://sprachbotjcc-24366.azurewebsites.net/health
```

Kudu-Konsole:

https://sprachbotjcc-24366.scm.azurewebsites.net/DebugConsole

---

## Redeploy (Kurzform)

```powershell
cd "c:\Users\acer\Desktop\version stabile pyhon ,dashbord et tout propre - Kopie\Newchr ini - Kopie (2)\SprachbotJCC#"

dotnet publish .\src\SprachbotJCC.Web\SprachbotJCC.Web.csproj -c Release -o C:\temp\sprachbotjcc-publish
Compress-Archive -Path C:\temp\sprachbotjcc-publish\* -DestinationPath C:\temp\sprachbotjcc-publish.zip -Force
az webapp deploy --resource-group rg-sprachbotjcc-prod --name sprachbotjcc-24366 --src-path C:\temp\sprachbotjcc-publish.zip --type zip --clean true
```

---

## Fehlerbehebung

### Voice klingt falsch
1. Prüfen, ob VoiceLive:AgentVersion und Foundry:AgentVersion auf die gewünschte Agent-Version zeigen.
2. Prüfen, ob VoiceLive:Voice und VOICELIVE_VOICE auf den gewünschten Wert gesetzt sind.
3. App neu starten.
4. Browser-Cache mit Ctrl+F5 leeren.

### Kurzzeitiger 503 nach Restart
Kann direkt nach App-Restart kurz auftreten. Nach wenigen Sekunden erneut prüfen.

---

## Versionsinfo

- Framework: .NET 10
- Sprache: C#
- Build: Release
- Paket: SprachbotJCC.Web (net10.0)

---

Stand dieses Dokuments: 2026-06-28
