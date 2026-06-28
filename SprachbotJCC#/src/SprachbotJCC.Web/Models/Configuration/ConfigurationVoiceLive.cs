namespace SprachbotJCC.Web.Models.Configuration;

public sealed class ConfigurationVoiceLive
{
    public string Endpoint { get; set; } = string.Empty;

    public string ApiVersion { get; set; } = "2025-10-01";

    public string Project { get; set; } = string.Empty;

    public string AgentName { get; set; } = string.Empty;

    public string AgentVersion { get; set; } = string.Empty;

    public string Voice { get; set; } = "en-US-Ava:DragonHDLatestNeural";

    public string VoiceType { get; set; } = "azure-standard";

    public string VadType { get; set; } = "azure_semantic";

    public bool NoiseReduction { get; set; } = true;

    public bool EchoCancellation { get; set; } = true;

    public string ApiKey { get; set; } = string.Empty;

    public string FoundryResourceOverride { get; set; } = string.Empty;

    public string AuthIdentityClientId { get; set; } = string.Empty;
}
