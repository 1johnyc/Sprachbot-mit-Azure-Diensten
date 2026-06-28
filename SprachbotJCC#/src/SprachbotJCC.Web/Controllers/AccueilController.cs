using Microsoft.AspNetCore.Mvc;

namespace SprachbotJCC.Web.Controllers;

[Route("")]
public sealed class AccueilController : Controller
{
    [HttpGet("")]
    public IActionResult Index()
    {
        return View();
    }
}
