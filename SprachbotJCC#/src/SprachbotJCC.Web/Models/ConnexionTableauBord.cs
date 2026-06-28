using System.Text.Json.Serialization;

namespace SprachbotJCC.Web.Models;

public sealed class ConnexionTableauBord
{
    [JsonPropertyName("authenticated")]
    public bool Authenticated { get; set; }

    [JsonPropertyName("username")]
    public string? Username { get; set; }

    [JsonPropertyName("databaseConfigured")]
    public bool DatabaseConfigured { get; set; }
}
