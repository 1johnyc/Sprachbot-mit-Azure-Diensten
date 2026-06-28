# SprachbotJCC#

ASP.NET Core backend/chat/dashboard application.

## Run

```powershell
Push-Location .\src\SprachbotJCC.Web
dotnet run --launch-profile https
Pop-Location
```

Default URL: `https://localhost:7249`

The project now uses .NET User Secrets for development secrets. The checked-in `src/SprachbotJCC.Web/appsettings.Development.json` keeps only non-secret structure/defaults.

To inspect local secrets on this machine:

```powershell
Push-Location .\src\SprachbotJCC.Web
dotnet user-secrets list
Pop-Location
```

## Smoke Test (no external credentials)

Run with the server already started:

```powershell
.\scripts\smoke-test.ps1
```

This validates:
- Core routes: `/`, `/dashboard`, `/health`
- OpenAPI routes: `/openapi/register-user.json`, `/openapi/register-user.yaml`
- Voice config + worklet assets
- Dashboard session endpoint
- Protected users API behavior without login (`401`)
- Chat endpoint behavior when Foundry is not configured (`500` + error payload)

## External Integrations Needed For Full E2E

Set these in user secrets, `src/SprachbotJCC.Web/appsettings.json`, or environment variables:

- SQL
  - `AzureSql:Server` / `AZURE_SQL_SERVER`
  - `AzureSql:Database` / `AZURE_SQL_DATABASE`
  - `AzureSql:ConnectionString` / `AZURE_SQL_CONNECTION_STRING`
  - `AzureSql:UseAad` / `AZURE_SQL_USE_AAD` plus AAD identity context, or
  - `AzureSql:User` / `AZURE_SQL_USER` + `AzureSql:Password` / `AZURE_SQL_PASSWORD`
  - Optional: `AZURE_SQL_PORT`
- Foundry text chat
  - `Foundry:Endpoint` or `AZURE_AI_ENDPOINT` or `AZURE_EXISTING_AIPROJECT_ENDPOINT`
  - `Foundry:ModelDeploymentName` or `AZURE_OPENAI_DEPLOYMENT`
  - `Foundry:AgentName` or `AZURE_EXISTING_AGENT_NAME` (or `AZURE_EXISTING_AGENT_ID`)
- Voice Live
  - `VoiceLive:Endpoint` or `AZURE_VOICELIVE_ENDPOINT` (or `VOICELIVE_ENDPOINT`)
  - `VoiceLive:Project` or `AZURE_VOICELIVE_PROJECT` / `PROJECT_NAME` / `AZURE_PROJECT_NAME`
  - `VoiceLive:AgentName` or `AZURE_VOICELIVE_AGENT_NAME` / `AZURE_EXISTING_AGENT_NAME`
  - `VoiceLive:AgentVersion` or `AZURE_VOICELIVE_AGENT_VERSION` / `AZURE_EXISTING_AGENT_VERSION`
  - `VoiceLive:ApiKey` or `AZURE_VOICELIVE_API_KEY` (optional when using AAD)
  - Optional: `VOICELIVE_VOICE`, `VOICELIVE_VAD_TYPE`

- Registration endpoint API key
  - `REGISTRATION_API_KEY` (legacy-compatible)
  - fallback: `Foundry:ApiKey`

- OpenAPI public URL
  - `Foundry:PublicUrl` or `BACKEND_PUBLIC_URL` / `PUBLIC_BACKEND_URL`

When those are configured, re-run manual E2E:
- Dashboard login + list/create/update/delete user + stats + exports
- Chat text request through `/chat`
- Browser voice session through `/voice/ws/{clientId}`
