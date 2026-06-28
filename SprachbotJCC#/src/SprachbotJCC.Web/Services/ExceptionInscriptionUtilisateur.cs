namespace SprachbotJCC.Web.Services;

public sealed class ExceptionInscriptionUtilisateur : Exception
{
    public ExceptionInscriptionUtilisateur(string message, int statusCode = 400)
        : base(message)
    {
        StatusCode = statusCode;
        MessageLisible = message;
    }

    public int StatusCode { get; }

    public string MessageLisible { get; }
}
