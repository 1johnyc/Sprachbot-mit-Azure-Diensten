param(
  [string]$BaseUrl = "http://localhost:5243"
)

$ErrorActionPreference = "Stop"

function Invoke-Test {
  param(
    [string]$Name,
    [scriptblock]$Action
  )

  try {
    & $Action
    Write-Host "[PASS] $Name"
  }
  catch {
    Write-Host "[FAIL] $Name -> $($_.Exception.Message)"
    throw
  }
}

Invoke-Test "GET /health" {
  $r = Invoke-WebRequest -UseBasicParsing "$BaseUrl/health"
  if ($r.StatusCode -ne 200) { throw "Expected 200, got $($r.StatusCode)" }
}

Invoke-Test "GET /" {
  $r = Invoke-WebRequest -UseBasicParsing "$BaseUrl/"
  if ($r.StatusCode -ne 200) { throw "Expected 200, got $($r.StatusCode)" }
  if ($r.Content -notmatch 'id="chat-form"') { throw "chat form missing" }
}

Invoke-Test "GET /dashboard" {
  $r = Invoke-WebRequest -UseBasicParsing "$BaseUrl/dashboard"
  if ($r.StatusCode -ne 200) { throw "Expected 200, got $($r.StatusCode)" }
  if ($r.Content -notmatch 'id="login-form"') { throw "dashboard login form missing" }
}

Invoke-Test "GET /openapi/register-user.json" {
  $r = Invoke-WebRequest -UseBasicParsing "$BaseUrl/openapi/register-user.json"
  if ($r.StatusCode -ne 200) { throw "Expected 200, got $($r.StatusCode)" }
}

Invoke-Test "GET /openapi/register-user.yaml" {
  $r = Invoke-WebRequest -UseBasicParsing "$BaseUrl/openapi/register-user.yaml"
  if ($r.StatusCode -ne 200) { throw "Expected 200, got $($r.StatusCode)" }
}

Invoke-Test "GET /voice/config" {
  $r = Invoke-WebRequest -UseBasicParsing "$BaseUrl/voice/config"
  if ($r.StatusCode -ne 200) { throw "Expected 200, got $($r.StatusCode)" }
}

Invoke-Test "GET worklets" {
  $r1 = Invoke-WebRequest -UseBasicParsing "$BaseUrl/js/audio-capture-worklet.js"
  $r2 = Invoke-WebRequest -UseBasicParsing "$BaseUrl/js/audio-playback-worklet.js"
  if ($r1.StatusCode -ne 200 -or $r2.StatusCode -ne 200) { throw "worklets unavailable" }
}

Invoke-Test "GET /api/dashboard/session" {
  $r = Invoke-WebRequest -UseBasicParsing "$BaseUrl/api/dashboard/session"
  if ($r.StatusCode -ne 200) { throw "Expected 200, got $($r.StatusCode)" }
}

Invoke-Test "Protected /api/users/stats returns 401 without session" {
  try {
    Invoke-WebRequest -UseBasicParsing "$BaseUrl/api/users/stats" | Out-Null
    throw "Expected 401 but request succeeded"
  }
  catch {
    if (-not $_.Exception.Response) { throw }
    $status = [int]$_.Exception.Response.StatusCode
    if ($status -ne 401) { throw "Expected 401, got $status" }
  }
}

Invoke-Test "POST /chat returns reply" {
  $payload = @{ message = "hello"; history = @() } | ConvertTo-Json -Depth 5
  $response = Invoke-RestMethod -Method Post -Uri "$BaseUrl/chat" -ContentType "application/json" -Body $payload
  if (-not $response.reply) { throw "Expected a reply field" }
}

Invoke-Test "POST /chat accepts ANSI payload" {
  $message = '{"message":"r' + [char]0x00E9 + 'ponds en une phrase.","history":[]}'
  $bytes = [System.Text.Encoding]::GetEncoding(1252).GetBytes($message)
  $request = [System.Net.HttpWebRequest]::Create("$BaseUrl/chat")
  $request.Method = "POST"
  $request.ContentType = "application/json"
  $request.ContentLength = $bytes.Length
  $stream = $request.GetRequestStream()
  $stream.Write($bytes, 0, $bytes.Length)
  $stream.Dispose()

  $httpResponse = $request.GetResponse()
  $reader = New-Object System.IO.StreamReader($httpResponse.GetResponseStream())
  $body = $reader.ReadToEnd()
  $reader.Dispose()
  $httpResponse.Dispose()

  if ([string]::IsNullOrWhiteSpace($body)) { throw "Expected non-empty response body" }
  if ($body -notmatch 'reply') { throw "Expected reply in response body" }
}

Write-Host "Smoke tests completed."
