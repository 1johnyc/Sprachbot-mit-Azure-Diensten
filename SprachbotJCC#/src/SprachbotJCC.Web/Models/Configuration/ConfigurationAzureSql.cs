namespace SprachbotJCC.Web.Models.Configuration;

public sealed class ConfigurationAzureSql
{
    public string Server { get; set; } = string.Empty;

    public string Database { get; set; } = string.Empty;

    public int Port { get; set; } = 1433;

    public bool UseAad { get; set; }

    public string User { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    public string ConnectionString { get; set; } = string.Empty;

    public string OdbcDriver { get; set; } = "ODBC Driver 18 for SQL Server";
}
