using System.Diagnostics;
using Trunk.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Trunk.Web.Controllers;

[AllowAnonymous]
public sealed class HomeController : Controller
{
    [HttpGet("")]
    public IActionResult Index() => View();

    [HttpGet("features")]
    public IActionResult Features() => View();

    [HttpGet("guide")]
    public IActionResult Guide() => View();

    [HttpGet("about")]
    public IActionResult About() => View();

    [HttpGet("contact")]
    public IActionResult Contact() => View();

    [HttpGet("terms")]
    public IActionResult Terms() => View();

    [HttpGet("privacy")]
    public IActionResult Privacy() => View();

    [Route("home/status/{code:int}")]
    [IgnoreAntiforgeryToken]
    public IActionResult Status(int code) =>
        View("Error", new ErrorViewModel { StatusCode = code, RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });

    [Route("home/error")]
    [IgnoreAntiforgeryToken]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error() =>
        View(new ErrorViewModel { StatusCode = 500, RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
}
