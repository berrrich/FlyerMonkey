using System.Security.Claims;
using FlyerMonkey.Api.Services;
using FlyerMonkey.Shared.Model;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace FlyerMonkey.Api.Controllers;

[ApiController]
[Route("api/catalogue-admin")]
[Authorize(Policy = CataloguePublication.Policy)]
public sealed partial class CatalogueAdminController(CataloguePublication publication,
    IConfiguration configuration, IAuthorizationService authorization) : ControllerBase
{
    [HttpGet]
    public Task<IActionResult> List(CancellationToken token) =>
        WithAdministrator(async () => Ok(await publication.ReadAsync(token)), token);

    [HttpGet("access")]
    public Task<IActionResult> Access(CancellationToken token) =>
        WithAdministrator(() => Task.FromResult<IActionResult>(NoContent()), token);

    [HttpPut("offers/{id:long}")]
    public Task<IActionResult> SetOffer(long id, CataloguePublicationChange change, CancellationToken token) =>
        Change(true, id, change.IsPublished, token);

    [HttpPut("products/{id:int}")]
    public Task<IActionResult> SetProduct(int id, CataloguePublicationChange change, CancellationToken token) =>
        Change(false, id, change.IsPublished, token);

    private Task<IActionResult> Change(bool offer, long id, bool published, CancellationToken token) =>
        WithAdministrator(async () =>
        {
            try
            {
                return await publication.SetAsync(offer, id, published, token) ? NoContent() : NotFound();
            }
            catch (SqlException ex) when (ex.Number == 547 &&
                ex.Message.Contains("FK_Offers_PublishedProduct", StringComparison.Ordinal))
            {
                return Problem(statusCode: 409, title: offer
                    ? "Publish the product before publishing this offer."
                    : "Unpublish all offers for this product before unpublishing it.");
            }
            catch (SqlException ex) when (ex.Number is 50211 or 50212)
            {
                return Problem(statusCode: 409, title: "A merged source cannot be published or assigned offers.");
            }
        }, token);

    private async Task<IActionResult> WithAdministrator(Func<Task<IActionResult>> action, CancellationToken token)
    {
        Response.Headers.CacheControl = "no-store";
        var auth = await HttpContext.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme);
        if (auth.Succeeded && auth.Principal is { } operatorUser)
        {
            if (!OperatorIdentity(operatorUser, configuration)) return StatusCode(403);
        }
        else if (configuration.GetValue<bool>("CustomerAuthentication:Enabled"))
        {
            auth = await HttpContext.AuthenticateAsync(CustomerAuthentication.Scheme);
            if (!auth.Succeeded || auth.Principal is null) return Unauthorized();
            if (!(await authorization.AuthorizeAsync(auth.Principal, null, CustomerAuthentication.Policy)).Succeeded)
                return StatusCode(403);
        }
        else return Unauthorized();

        if (!Guid.TryParse(auth.Principal!.FindFirstValue("tid"), out var tenant) ||
            !Guid.TryParse(auth.Principal.FindFirstValue("oid"), out var subject) ||
            tenant == Guid.Empty || subject == Guid.Empty)
            return StatusCode(403);

        try
        {
            if (!await publication.IsAdministratorAsync(tenant, subject, token)) return StatusCode(403);
            HttpContext.User = auth.Principal;
            return await action();
        }
        catch (SqlException)
        {
            return Problem(statusCode: 503, title: "Catalogue publication storage is temporarily unavailable.");
        }
    }

    private static bool OperatorIdentity(ClaimsPrincipal user, IConfiguration config) =>
        config.GetValue<bool>("Authentication:Enabled") &&
        !config.GetValue<bool>("Authentication:ViewOwnOnly") &&
        user.Identity?.IsAuthenticated == true && user.FindFirstValue("ver") == "2.0" &&
        Guid.TryParse(user.FindFirstValue("tid"), out var tenant) &&
        Guid.TryParse(config["Authentication:TenantId"], out var expectedTenant) && tenant == expectedTenant &&
        Guid.TryParse(user.FindFirstValue("oid"), out var subject) &&
        Guid.TryParse(config["Authentication:OperatorObjectId"], out var expectedSubject) && subject == expectedSubject &&
        user.FindFirstValue("scp")?.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Contains("Crater.Access", StringComparer.Ordinal) == true &&
        Guid.TryParse(user.FindFirstValue("azp"), out var client) &&
        config.GetSection("Authentication:AllowedClientIds").Get<string[]>()?.Any(
            value => Guid.TryParse(value, out var allowed) && allowed == client) == true;
}
