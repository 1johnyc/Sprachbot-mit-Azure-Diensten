using System.Text.Json.Serialization;

namespace SprachbotJCC.Web.Models;

public sealed class StatistiquesUtilisateurs
{
    [JsonPropertyName("total")]
    public int Total { get; set; }

    [JsonPropertyName("registeredToday")]
    public int RegisteredToday { get; set; }

    [JsonPropertyName("registeredThisWeek")]
    public int RegisteredThisWeek { get; set; }

    [JsonPropertyName("byCountry")]
    public List<StatistiquePays> ByCountry { get; set; } = new();
}

public sealed class StatistiquePays
{
    [JsonPropertyName("country")]
    public string Country { get; set; } = string.Empty;

    [JsonPropertyName("count")]
    public int Count { get; set; }
}
