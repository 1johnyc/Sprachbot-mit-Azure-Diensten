using Microsoft.AspNetCore.Mvc;

namespace SprachbotJCC.Web.Controllers;

public sealed class ErreurController : Controller
{
    [HttpGet("/erreur")]
    public IActionResult Index()
    {
        Response.StatusCode = 500;
        return View();
    }
}
