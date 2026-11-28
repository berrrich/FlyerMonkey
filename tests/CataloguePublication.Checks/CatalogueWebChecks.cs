using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using FlyerMonkey.Shared.Pages;
using FlyerMonkey.Shared.Services;
using FlyerMonkey.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Web;
using Microsoft.JSInterop;

internal static class CatalogueWebChecks
{
    public static async Task RunAsync(Uri apiUri, string adminToken, string readerToken, Action<bool, string> check)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Warning);
        builder.Configuration["CustomerAuthentication:ApiBaseUrl"] = "https://127.0.0.1/";
        builder.Services.AddAuthentication(CustomerAuthentication.Cookie)
            .AddScheme<AuthenticationSchemeOptions, FixtureCookie>(CustomerAuthentication.Cookie, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddRazorComponents();
        var acquisition = DispatchProxy.Create<ITokenAcquisition, FixtureTokenAcquisition>();
        ((FixtureTokenAcquisition)acquisition).Tokens = new Dictionary<string, string>
        { ["admin"] = adminToken, ["reader"] = readerToken };
        builder.Services.AddSingleton(acquisition);
        builder.Services.AddHttpClient("CatalogueAdmin")
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler(() => new FixtureApiHandler(apiUri));
        await using var web = builder.Build();
        web.UseAuthentication();
        web.UseAuthorization();
        web.UseAntiforgery();
        web.MapCatalogueAdmin(operatorEnabled: false, customerEnabled: true);
        await web.StartAsync();

        using var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { BaseAddress = new Uri(web.Urls.Single()) };
        const string route = "/catalogue-admin";
        using var anonymous = await browser.GetAsync(route);
        check(anonymous.StatusCode == HttpStatusCode.Unauthorized, "Web denies anonymous access to Catalogue Admin");
        browser.DefaultRequestHeaders.Add("X-Fixture-User", "reader");
        using var reader = await browser.GetAsync(route);
        check(reader.StatusCode == HttpStatusCode.Forbidden, $"Web denies Reader access to Catalogue Admin ({(int)reader.StatusCode})");
        browser.DefaultRequestHeaders.Remove("X-Fixture-User");
        browser.DefaultRequestHeaders.Add("X-Fixture-User", "admin");

        var list = await browser.GetStringAsync(route);
        check(new[] { "Published Offers", "Unpublished Offers", "Published Products", "Unpublished Products" }.All(list.Contains),
            "Web renders all four publication sections");
        var unpublishConfirmation = await browser.GetStringAsync(route + "/offers/208?confirm=true");
        check(unpublishConfirmation.Contains("Confirm unpublish") && unpublishConfirmation.Contains("offer #208"),
            "Web asks for confirmation before unpublishing a published offer");
        using var confirmation = await browser.GetAsync(route + "/offers/10?confirm=true");
        var confirmationHtml = await confirmation.Content.ReadAsStringAsync();
        check(confirmationHtml.Contains("Confirm publish") && confirmationHtml.Contains("offer #10"),
            "Web confirmation identifies the offer and the action");
        var token = Regex.Match(confirmationHtml, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        check(token.Length > 0, "Web confirmation includes an antiforgery token");

        async Task<HttpResponseMessage> Publish(string kind, string id, string? csrf = null)
        {
            var fields = new Dictionary<string, string> { ["published"] = "true" };
            if (csrf is not null) fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(csrf);
            using var content = new FormUrlEncodedContent(fields);
            return await browser.PostAsync($"{route}/{kind}/{id}", content);
        }
        using var rejected = await Publish("products", "1");
        check(rejected.StatusCode == HttpStatusCode.BadRequest, "Web rejects a publication POST without antiforgery");
        using var conflict = await Publish("offers", "10", token);
        check(conflict.StatusCode == HttpStatusCode.Conflict &&
            (await conflict.Content.ReadAsStringAsync()).Contains("Publish the product before publishing this offer."),
            "Web shows the API publication conflict");

        using var publicClient = new HttpClient { BaseAddress = apiUri };
        using var services = new ServiceCollection().AddLogging()
            .AddSingleton<IOfferService>(new OfferApiService(publicClient))
            .AddSingleton<IProductService>(new ProductApiService(publicClient))
            .AddSingleton(new ImageGenerationApiService(publicClient))
            .AddSingleton(new CraterArtworkApiService(publicClient))
            .AddSingleton<IJSRuntime, FixtureJsRuntime>()
            .BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        Task<string> Render<T>(ParameterView parameters) where T : IComponent =>
            renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<T>(parameters)).ToHtmlString());
        var previous = await Render<PreviousOffers>(ParameterView.Empty);
        var offer = await Render<OfferDetail>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Id"] = 10 }));
        var hiddenSibling = await Render<OfferDetail>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Id"] = 228 }));
        var publicSibling = await Render<OfferDetail>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Id"] = 208 }));
        var products = await Render<Products>(ParameterView.Empty);
        var product = await Render<ProductDetail>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Id"] = 1 }));
        check(previous.Contains("No previous offers found.") && offer.Contains("Offer not found.") &&
            hiddenSibling.Contains("Offer not found.") && publicSibling.Contains("Current product") &&
            products.Contains("Current product") && !products.Contains("Historical product") &&
            product.Contains("Product not found."),
            "Web previous offers, product list and both direct details hide unpublished records");

        using var published = await Publish("products", "1", token);
        check(published.StatusCode == HttpStatusCode.Redirect &&
            (await browser.GetStringAsync(published.Headers.Location)).Contains("Record published."),
            "Successful Web publication refreshes the lists and confirms the change");
        await web.StopAsync();
    }

    private sealed class FixtureJsRuntime : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) =>
            throw new NotSupportedException(identifier);

        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            throw new NotSupportedException(identifier);
    }

    private sealed class FixtureCookie(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var user = Request.Headers["X-Fixture-User"].ToString();
            if (user is not ("admin" or "reader")) return Task.FromResult(AuthenticateResult.NoResult());
            var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user)], Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
    }

    private sealed class FixtureApiHandler(Uri apiUri) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri = new Uri(apiUri, request.RequestUri!.PathAndQuery);
            return base.SendAsync(request, cancellationToken);
        }
    }
}

public class FixtureTokenAcquisition : DispatchProxy
{
    public Dictionary<string, string> Tokens { get; set; } = [];

    protected override object Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name != nameof(ITokenAcquisition.GetAccessTokenForUserAsync))
            throw new NotSupportedException(targetMethod?.Name);
        var principal = args!.OfType<ClaimsPrincipal>().Single();
        return Task.FromResult(Tokens[principal.FindFirstValue(ClaimTypes.NameIdentifier)!]);
    }
}
