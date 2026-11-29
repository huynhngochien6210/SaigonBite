using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using SaigonBite.Services;

namespace SaigonBite.Controllers;

[AllowAnonymous]
[ResponseCache(
    NoStore = true,
    Location = ResponseCacheLocation.None)]
public class DemoSmsController : Controller
{
    private readonly DemoSmsInbox _inbox;

    public DemoSmsController(DemoSmsInbox inbox)
    {
        _inbox = inbox;
    }

    [HttpGet]
    public IActionResult Enable()
    {
        return RedirectToAction(
            "Login", "Account");
    }

    [HttpGet]
    public IActionResult Latest()
    {
        if (!_inbox.IsEnabled)
        {
            return NotFound();
        }

        var message = _inbox.Read();

        if (message == null)
        {
            return Json(new
            {
                available = false
            });
        }

        return Json(new
        {
            available = true,
            phoneNumber = message.PhoneNumber,
            code = message.Code,
            expiresAt = message.ExpiresAt
        });
    }
}