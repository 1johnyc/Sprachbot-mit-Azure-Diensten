using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SprachbotJCC.Web.Models.Configuration;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace SprachbotJCC.Web.Services;

public sealed class ServiceOpenApiInscription
{
    private readonly IHostEnvironment _environnement;
    private readonly ConfigurationFoundry _configurationFoundry;
    private readonly IDeserializer _deserializer;
    private readonly ISerializer _serializer;

    public ServiceOpenApiInscription(
        IHostEnvironment environnement,
        IOptions<ConfigurationFoundry> configurationFoundry)
    {
        _environnement = environnement;
        _configurationFoundry = configurationFoundry.Value;
        _deserializer = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();
        _serializer = new SerializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
            .Build();
    }

    public string ObtenirUrlPublique()
    {
        var explicite = _configurationFoundry.PublicUrl?.Trim();
        if (!string.IsNullOrWhiteSpace(explicite))
        {
            return explicite.TrimEnd('/');
        }

        var viaEnv = Environment.GetEnvironmentVariable("BACKEND_PUBLIC_URL")
            ?? Environment.GetEnvironmentVariable("PUBLIC_BACKEND_URL")
            ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(viaEnv))
        {
            return viaEnv.Trim().TrimEnd('/');
        }

        return string.Empty;
    }

    public Dictionary<string, object?> ChargerSpec()
    {
        var chemin = Path.Combine(_environnement.ContentRootPath, "OpenApi", "register-user.yaml");
        if (!File.Exists(chemin))
        {
            throw new FileNotFoundException($"Fichier OpenAPI introuvable: {chemin}");
        }

        var texte = File.ReadAllText(chemin);
        var spec = _deserializer.Deserialize<Dictionary<string, object?>>(texte) ?? new Dictionary<string, object?>();

        var urlPublique = ObtenirUrlPublique();
        if (!string.IsNullOrWhiteSpace(urlPublique))
        {
            spec["servers"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["url"] = urlPublique,
                    ["description"] = "Voicebot registration API"
                }
            };
        }
        else if (!spec.ContainsKey("servers"))
        {
            spec["servers"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["url"] = "https://web-app-jc.azurewebsites.net",
                    ["description"] = "Set Foundry:PublicUrl in appsettings or environment variables before upload"
                }
            };
        }

        return spec;
    }

    public string ChargerSpecYaml()
    {
        return _serializer.Serialize(ChargerSpec());
    }

    public string ChargerSpecJson()
    {
        return JsonSerializer.Serialize(ChargerSpec(), new JsonSerializerOptions { WriteIndented = true });
    }
}
