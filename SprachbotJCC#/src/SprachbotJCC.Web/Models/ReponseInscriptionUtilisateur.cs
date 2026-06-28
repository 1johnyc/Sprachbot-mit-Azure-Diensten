using System.Text.Json.Serialization;

namespace SprachbotJCC.Web.Models;

public sealed class ReponseInscriptionUtilisateur
{
    [JsonPropertyName("userId")]
    public int? UserId { get; set; }

    [JsonPropertyName("email")]
    public string? Email { get; set; }

    [JsonPropertyName("createdAt")]
    public DateTimeOffset CreatedAt { get; set; }
}
