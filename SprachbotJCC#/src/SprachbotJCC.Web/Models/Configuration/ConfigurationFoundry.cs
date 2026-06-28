namespace SprachbotJCC.Web.Models.Configuration;

public sealed class ConfigurationFoundry
{
    public string Endpoint { get; set; } = string.Empty;

    public string ProjectName { get; set; } = string.Empty;

    public string AgentName { get; set; } = string.Empty;

    public string AgentVersion { get; set; } = string.Empty;

    public string ModelDeploymentName { get; set; } = string.Empty;

    public string PublicUrl { get; set; } = string.Empty;

    public string ApiKey { get; set; } = string.Empty;

    public int ChatTimeoutSeconds { get; set; } = 45;

    public int ChatRetryCount { get; set; } = 1;

    public bool EnableFallbackResponse { get; set; } = true;
}
