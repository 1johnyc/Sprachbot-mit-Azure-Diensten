namespace SprachbotJCC.Web.Models.Configuration;

public sealed class ConfigurationApplication
{
    public bool CookieSecure { get; set; }

    public int SessionTtlMinutes { get; set; } = 480;
}
