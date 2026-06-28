using System.Text.Json.Serialization;

namespace SprachbotJCC.Web.Models;

public sealed class ConfigurationVoixPublique
{
    [JsonPropertyName("voiceConfigured")]
    public bool VoiceConfigured { get; set; }

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = "agent";

    [JsonPropertyName("agentName")]
    public string AgentName { get; set; } = string.Empty;

    [JsonPropertyName("project")]
    public string Project { get; set; } = string.Empty;

    [JsonPropertyName("agentVersion")]
    public string AgentVersion { get; set; } = string.Empty;

    [JsonPropertyName("voice")]
    public string Voice { get; set; } = string.Empty;
}
