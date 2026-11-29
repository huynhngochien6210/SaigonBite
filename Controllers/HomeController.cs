using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using SaigonBite.Models;
using System.Diagnostics;

namespace SaigonBite.Controllers
{
    public class HomeController : Controller
    {
        private readonly ILogger<HomeController> _logger;

        public HomeController(ILogger<HomeController> logger)
        {
            _logger = logger;
        }

        // System Portal
        [AllowAnonymous]
        [HttpGet]
        public IActionResult Portal()
        {
            return View();
        }

        // Customer Home
        public IActionResult Index()
        {
            return View();
        }

        public IActionResult Privacy()
        {
            return View();
        }

        [ResponseCache(
            Duration = 0,
            Location = ResponseCacheLocation.None,
            NoStore = true)]
        public IActionResult Error()
        {
            return View(new ErrorViewModel
            {
                RequestId = Activity.Current?.Id
                            ?? HttpContext.TraceIdentifier
            });
        }
    }
}