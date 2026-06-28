using Microsoft.AspNetCore.Mvc;

namespace SprachbotJCC.Web.Controllers;

public sealed class DashboardController : Controller
{
    public IActionResult Index()
    {
        return View("~/Views/TableauBord/Index.cshtml");
    }
}
