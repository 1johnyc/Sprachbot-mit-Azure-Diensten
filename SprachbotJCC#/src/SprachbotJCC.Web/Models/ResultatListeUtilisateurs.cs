using System.Text.Json.Serialization;

namespace SprachbotJCC.Web.Models;

public sealed class ResultatListeUtilisateurs
{
    [JsonPropertyName("users")]
    public IReadOnlyList<Utilisateur> Users { get; set; } = Array.Empty<Utilisateur>();

    [JsonPropertyName("total")]
    public int Total { get; set; }

    [JsonPropertyName("limit")]
    public int Limit { get; set; }

    [JsonPropertyName("offset")]
    public int Offset { get; set; }
}
