using System.Net;
using System.Net.Http.Json;
using FlyerMonkey.Shared.Model;
using FlyerMonkey.Shared.Services;
using FlyerMonkey.Web.Components.Pages;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Identity.Web;

namespace FlyerMonkey.Web.Services;

public static class CatalogueAdmin
{
    private const string ApiPath = "api/catalogue-admin";
    private const string CustomerPath = "/catalogue-admin";
    public const string OperatorPath = "/operator/catalogue-admin";

    public static void MapCatalogueAdmin(this WebApplication app, bool operatorEnabled, bool customerEnabled)
    {
        if (customerEnabled) Map(app, CustomerPath, customer: true);
        if (operatorEnabled) Map(app, OperatorPath, customer: false);
    }

    internal static async Task<bool> HasAccessAsync(HttpContext context, bool customer)
    {
        using var response = await SendAsync(context, customer, HttpMethod.Get, ApiPath + "/access");
        return response.StatusCode == HttpStatusCode.NoContent;
    }

    private static void Map(WebApplication app, string root, bool customer)
    {
        var routes = app.MapGroup(root).AllowAnonymous();
        routes.MapGet("", (HttpContext context, IAntiforgery antiforgery) =>
            RenderAsync(context, antiforgery, root, customer));
        routes.MapGet("/products/duplicate-preview", (HttpContext context, IAntiforgery antiforgery,
            int? sourceId, int? destinationId, bool? confirm) =>
            PreviewAsync(context, antiforgery, root, customer, sourceId, destinationId, confirm == true));
        routes.MapPost("/products/merge", (HttpContext context, IAntiforgery antiforgery) =>
            MergeAsync(context, antiforgery, root, customer));
        routes.MapGet("/products/{id:int:min(1)}/image", (HttpContext context, int id) =>
            ProductImageAsync(context, customer, id));

        foreach (var list in CatalogueAdminList.All)
        {
            routes.MapGet("/" + list.Slug, (HttpContext context, IAntiforgery antiforgery) =>
                RenderAsync(context, antiforgery, root, customer, list: list));
        }

        foreach (var kind in new[] { "products", "offers" })
        {
            var detail = "/" + kind + "/{id:long:min(1)}";
            routes.MapGet(detail, (HttpContext context, IAntiforgery antiforgery, long id, bool? confirm, string? result) =>
                RenderAsync(context, antiforgery, root, customer, kind: kind, id: id, confirm: confirm == true,
                    message: result switch
                    {
                        "published" => "Record published.",
                        "unpublished" => "Record unpublished.",
                        "saved" => "Product details saved.",
                        "merged" => "Product merge completed.",
                        _ => null
                    }));
            routes.MapPost(detail, (HttpContext context, IAntiforgery antiforgery, long id) =>
                ChangeAsync(context, antiforgery, root, customer, kind, id));
        }
    }

    private static async Task<IResult> ChangeAsync(HttpContext context, IAntiforgery antiforgery,
        string root, bool customer, string kind, long id)
    {
        context.Response.Headers.CacheControl = "no-store";
        var principal = await AuthenticateAsync(context, customer);
        if (principal is null) return AccessError(root, customer, HttpStatusCode.Unauthorized);
        context.User = principal;
        try { await antiforgery.ValidateRequestAsync(context); }
        catch (AntiforgeryValidationException) { return Results.BadRequest(); }

        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        if (kind == "products" && id <= int.MaxValue && form["action"] == "save-details")
            return await EditProductAsync(context, antiforgery, root, customer, (int)id, form);
        if ((kind == "products" && id > int.MaxValue) || !bool.TryParse(form["published"], out var published))
            return Results.BadRequest();

        using var response = await SendAsync(context, customer, HttpMethod.Put, $"{ApiPath}/{kind}/{id}",
            new CataloguePublicationChange(published));
        if (response.StatusCode == HttpStatusCode.NoContent)
            return Results.LocalRedirect($"{root}/{kind}/{id}?result={(published ? "published" : "unpublished")}");

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return AccessError(root, customer, response.StatusCode);

        string message = response.StatusCode switch
        {
            HttpStatusCode.Conflict when kind == "offers" => "Publish the product before publishing this offer.",
            HttpStatusCode.Conflict => "Unpublish all offers for this product before unpublishing it.",
            HttpStatusCode.NotFound => "This record is no longer available.",
            _ => "The publication change could not be confirmed. Refresh to check the current status."
        };
        return await RenderAsync(context, antiforgery, root, customer, kind: kind, id: id,
            message: message, status: (int)response.StatusCode);
    }

    private static async Task<IResult> RenderAsync(HttpContext context, IAntiforgery antiforgery, string root,
        bool customer, CatalogueAdminList? list = null, string? kind = null, long? id = null,
        bool confirm = false, string? message = null, int status = 200, CatalogueProductEdit? submitted = null)
    {
        context.Response.Headers.CacheControl = "no-store";
        var principal = await AuthenticateAsync(context, customer);
        if (principal is null) return AccessError(root, customer, HttpStatusCode.Unauthorized);
        context.User = principal;
        using var response = await SendAsync(context, customer, HttpMethod.Get, ApiPath);
        if (!response.IsSuccessStatusCode)
            return AccessError(root, customer, response.StatusCode);

        CataloguePublicationSnapshot? snapshot;
        try
        {
            snapshot = await response.Content.ReadFromJsonAsync<CataloguePublicationSnapshot>(context.RequestAborted);
        }
        catch (System.Text.Json.JsonException) { snapshot = null; }
        catch (HttpRequestException) { snapshot = null; }

        if (snapshot is null) return AccessError(root, customer, HttpStatusCode.ServiceUnavailable);
        var selected = kind is null ? null : CatalogueAdminList.Records(snapshot, kind).FirstOrDefault(row => row.Id == id);
        if (kind is not null && selected is null && status < 400)
        {
            status = 404;
            message = "This record is no longer available.";
        }

        CatalogueProductInspection? product = null;
        if (kind == "products" && selected is not null)
        {
            using var productResponse = await SendAsync(context, customer, HttpMethod.Get, $"{ApiPath}/products/{id}");
            if (productResponse.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return AccessError(root, customer, productResponse.StatusCode);
            product = await ReadAsync<CatalogueProductInspection>(productResponse, context);
            if (product is null && status < 400)
            {
                status = productResponse.StatusCode == HttpStatusCode.NotFound ? 404 : 503;
                message = "Product details are unavailable.";
            }
        }
        var tokens = selected is not null && (confirm || product is not null) ? antiforgery.GetAndStoreTokens(context) : null;
        return new RazorComponentResult<CatalogueAdminDocument>(new
        {
            Snapshot = kind is null ? snapshot : null,
            Selected = selected, Kind = kind, Path = root, List = list, Confirm = confirm, Message = message,
            AccountHref = AccountHref(customer),
            Product = product, Submitted = submitted,
            Error = status >= 400, TokenField = tokens?.FormFieldName, TokenValue = tokens?.RequestToken
        }) { StatusCode = status };
    }

    private static async Task<IResult> EditProductAsync(HttpContext context, IAntiforgery antiforgery,
        string root, bool customer, int id, IFormCollection form)
    {
        var categories = form["category"].Select(value => int.TryParse(value, out var parsed) ? parsed : 0).ToArray();
        var primary = form["primary"].ToString();
        var edit = new CatalogueProductEdit(form["name"].ToString(), form["brand"].ToString(),
            form["variant"].ToString(), form["pack"].ToString(), categories,
            primary.Length == 0 ? null : int.TryParse(primary, out var parsed) ? parsed : 0);
        using var response = await SendAsync(context, customer, HttpMethod.Put, $"{ApiPath}/products/{id}/details", edit);
        if (response.StatusCode == HttpStatusCode.NoContent)
            return Results.LocalRedirect($"{root}/products/{id}?result=saved");
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return AccessError(root, customer, response.StatusCode);

        var message = response.StatusCode switch
        {
            HttpStatusCode.BadRequest => "Enter a product name within the field limits and valid categories. Select the primary category in the category list too.",
            HttpStatusCode.NotFound => "This product is no longer available.",
            _ => "The edit could not be confirmed. Refresh to check the current details."
        };
        return await RenderAsync(context, antiforgery, root, customer, kind: "products", id: id,
            message: message, status: (int)response.StatusCode, submitted: edit);
    }

    private static async Task<IResult> MergeAsync(HttpContext context, IAntiforgery antiforgery, string root, bool customer)
    {
        context.Response.Headers.CacheControl = "no-store";
        var principal = await AuthenticateAsync(context, customer);
        if (principal is null) return AccessError(root, customer, HttpStatusCode.Unauthorized);
        context.User = principal;
        try { await antiforgery.ValidateRequestAsync(context); }
        catch (AntiforgeryValidationException) { return Results.BadRequest(); }
        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        if (!int.TryParse(form["sourceId"], out var sourceId) || !int.TryParse(form["destinationId"], out var destinationId))
            return Results.BadRequest();
        var request = new CatalogueProductMerge(sourceId, destinationId, form["confirmation"].ToString());
        using var response = await SendAsync(context, customer, HttpMethod.Post, ApiPath + "/products/merge", request);
        if (response.StatusCode == HttpStatusCode.NoContent)
            return Results.LocalRedirect($"{root}/products/{sourceId}?result=merged");
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            return AccessError(root, customer, response.StatusCode);
        return await PreviewAsync(context, antiforgery, root, customer, sourceId, destinationId, false,
            (int)response.StatusCode, "The merge could not be confirmed. Review the current preview before submitting again.");
    }

    private static async Task<IResult> PreviewAsync(HttpContext context, IAntiforgery antiforgery, string root, bool customer,
        int? sourceId, int? destinationId, bool confirm, int status = 200, string? message = null)
    {
        context.Response.Headers.CacheControl = "no-store";
        var principal = await AuthenticateAsync(context, customer);
        if (principal is null) return AccessError(root, customer, HttpStatusCode.Unauthorized);
        context.User = principal;
        CatalogueDuplicatePreview? preview = null;
        using var response = await SendAsync(context, customer, HttpMethod.Get,
            sourceId.HasValue && destinationId.HasValue
                ? $"{ApiPath}/products/duplicate-preview?sourceId={sourceId}&destinationId={destinationId}"
                : ApiPath + "/access");
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return AccessError(root, customer, response.StatusCode);
        if (sourceId.HasValue && destinationId.HasValue)
        {
            preview = await ReadAsync<CatalogueDuplicatePreview>(response, context);
            if (preview is null)
            {
                (status, message) = response.StatusCode switch
                {
                    HttpStatusCode.BadRequest => (400, "Choose two different positive product IDs."),
                    HttpStatusCode.NotFound => (404, "One or both products could not be found."),
                    _ => (503, "The preview is temporarily unavailable.")
                };
            }
        }
        else if (!response.IsSuccessStatusCode)
            return AccessError(root, customer, response.StatusCode);

        var tokens = confirm && preview?.Confirmation is not null ? antiforgery.GetAndStoreTokens(context) : null;
        return new RazorComponentResult<CatalogueAdminDocument>(new
        {
            Path = root, AccountHref = AccountHref(customer), ShowPreview = true, Preview = preview,
            SourceId = sourceId ?? 200, DestinationId = destinationId ?? 219, Message = message, Error = status >= 400,
            Confirm = confirm, TokenField = tokens?.FormFieldName, TokenValue = tokens?.RequestToken
        }) { StatusCode = status };
    }

    private static async Task<IResult> ProductImageAsync(HttpContext context, bool customer, int id)
    {
        context.Response.Headers.CacheControl = "no-store";
        using var response = await SendAsync(context, customer, HttpMethod.Get, $"{ApiPath}/products/{id}/image");
        if (!response.IsSuccessStatusCode) return Results.StatusCode((int)response.StatusCode);
        if (response.Content.Headers.ContentType?.MediaType != "image/jpeg")
            return Results.StatusCode(StatusCodes.Status502BadGateway);
        return Results.File(await response.Content.ReadAsByteArrayAsync(context.RequestAborted), "image/jpeg");
    }

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response, HttpContext context) where T : class
    {
        if (!response.IsSuccessStatusCode) return null;
        try { return await response.Content.ReadFromJsonAsync<T>(context.RequestAborted); }
        catch (System.Text.Json.JsonException) { return null; }
        catch (HttpRequestException) { return null; }
    }

    private static IResult AccessError(string path, bool customer, HttpStatusCode status)
    {
        var code = status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            ? (int)status : StatusCodes.Status503ServiceUnavailable;
        return new RazorComponentResult<CatalogueAdminDocument>(new
        {
            Path = path,
            AccountHref = code == 401 ? null : AccountHref(customer),
            Error = true,
            Message = code switch
            {
                401 => "Sign in to check your Catalogue Admin access.",
                403 => "Catalogue Admin requires an active Administrator account.",
                _ => "Catalogue Admin is temporarily unavailable."
            },
            SignIn = code == 401
                ? (customer ? "/customer/signin?returnUrl=" + Uri.EscapeDataString(path) : "/operator/signin")
                : null
        }) { StatusCode = code };
    }

    private static string AccountHref(bool customer) => customer ? "/customer/account" : "/operator";

    private static async Task<HttpResponseMessage> SendAsync(HttpContext context, bool customer,
        HttpMethod method, string relativePath, object? change = null)
    {
        var principal = await AuthenticateAsync(context, customer);
        if (principal is null) return new(HttpStatusCode.Unauthorized);

        var services = context.RequestServices;
        var configuration = services.GetRequiredService<IConfiguration>();
        var environment = services.GetRequiredService<IWebHostEnvironment>();
        var apiRoot = customer ? CustomerAuthentication.ApiUri(configuration, environment)
            : OperatorAuthentication.RequiredApiBaseUri(configuration, environment);
        try
        {
            var acquisition = services.GetRequiredService<ITokenAcquisition>();
            var token = await acquisition.GetAccessTokenForUserAsync(
                [customer ? CustomerIdentity.Scope : $"api://{configuration["Authentication:ApiClientId"]}/Crater.Access"],
                authenticationScheme: customer ? CustomerAuthentication.Oidc : OpenIdConnectDefaults.AuthenticationScheme,
                user: principal);
            using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient("CatalogueAdmin");
            using var request = new HttpRequestMessage(method, new Uri(apiRoot, relativePath));
            request.Headers.Authorization = new("Bearer", token);
            if (change is not null) request.Content = JsonContent.Create(change);
            return await client.SendAsync(request, context.RequestAborted);
        }
        catch (MicrosoftIdentityWebChallengeUserException) { return new(HttpStatusCode.Unauthorized); }
        catch (HttpRequestException) { return new(HttpStatusCode.ServiceUnavailable); }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        { return new(HttpStatusCode.ServiceUnavailable); }
    }

    private static async Task<System.Security.Claims.ClaimsPrincipal?> AuthenticateAsync(HttpContext context, bool customer)
    {
        var scheme = customer ? CustomerAuthentication.Cookie : CookieAuthenticationDefaults.AuthenticationScheme;
        var auth = await context.AuthenticateAsync(scheme);
        return auth.Succeeded ? auth.Principal : null;
    }
}
