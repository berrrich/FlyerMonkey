using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using FlyerMonkey.Shared.Model;
using FlyerMonkey.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Web;

internal static class CatalogueAdminUiChecks
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Configuration["CustomerAuthentication:ApiBaseUrl"] = "https://127.0.0.1/";
        builder.Configuration["Authentication:ApiBaseUrl"] = "https://127.0.0.1/";
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddScheme<AuthenticationSchemeOptions, FixtureCookie>(CustomerAuthentication.Cookie, _ => { })
            .AddScheme<AuthenticationSchemeOptions, FixtureCookie>(CookieAuthenticationDefaults.AuthenticationScheme, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddRazorComponents();
        builder.Services.AddSingleton(DispatchProxy.Create<ITokenAcquisition, CatalogueUiTokens>());
        var api = new FixtureApi();
        builder.Services.AddHttpClient("CatalogueAdmin").ConfigurePrimaryHttpMessageHandler(() => api);
        await using var web = builder.Build();
        web.UseAuthentication();
        web.UseAuthorization();
        web.UseAntiforgery();
        web.MapCatalogueAdmin(operatorEnabled: true, customerEnabled: true);
        await web.StartAsync();

        using var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { BaseAddress = new Uri(web.Urls.Single()) };
        const string root = "/catalogue-admin";
        const string operatorRoot = "/operator/catalogue-admin";
        string[] lists = ["published-products", "unpublished-products", "published-offers", "unpublished-offers"];
        async Task Status(string path, HttpStatusCode expected)
        {
            using var response = await browser.GetAsync(path);
            check(response.StatusCode == expected, $"{path} returns {(int)expected} (actual {(int)response.StatusCode})");
        }
        foreach (var path in new[] { root, root + "/unpublished-offers", root + "/offers/12",
                     root + "/products/duplicate-preview", root + "/products/2/image" })
            await Status(path, HttpStatusCode.Unauthorized);
        browser.DefaultRequestHeaders.Add("X-Fixture-User", "reader");
        await Status(root + "/products/2", HttpStatusCode.Forbidden);
        await Status(root + "/products/duplicate-preview?sourceId=200&destinationId=219", HttpStatusCode.Forbidden);
        await Status(root + "/products/2/image", HttpStatusCode.Forbidden);
        browser.DefaultRequestHeaders.Remove("X-Fixture-User");
        browser.DefaultRequestHeaders.Add("X-Fixture-User", "admin");

        var overview = await browser.GetStringAsync(root);
        check(lists.All(slug => overview.Contains($"href=\"{root}/{slug}\"")) &&
            Counts(overview).SequenceEqual(["1", "1", "1", "1"]) && !overview.Contains("<table"),
            "Overview links to the four lists and displays live counts without list rows");
        check(overview.Contains("class=\"fm-topbar\"") && overview.Contains("class=\"fm-bottom-nav\"") &&
            overview.Contains("Previous Offers") && overview.Contains("href=\"/customer/account\"") &&
            overview.Contains("data-bs-theme=\"dark\""), "Shared navigation, customer account and dark theme are retained");

        string[] detailPaths = ["/products/1", "/products/2", "/offers/11", "/offers/12"];
        for (int i = 0; i < lists.Length; i++)
        {
            var html = await browser.GetStringAsync(root + "/" + lists[i]);
            check(html.Contains("Catalogue Admin navigation") && html.Contains($"href=\"{root}{detailPaths[i]}\"") &&
                detailPaths.Where((_, j) => j != i).All(path => !html.Contains($"href=\"{root}{path}\"")),
                $"{lists[i]} has admin navigation and links only its matching records");
        }
        var detail = await browser.GetStringAsync(root + "/offers/12");
        check(detail.Contains("<h1>Hidden offer</h1>") && detail.Contains("Fixture shop") && detail.Contains("Catalogue Admin navigation") &&
            detail.Contains($"href=\"{root}/products/2\"") && detail.Contains("?confirm=true") && !detail.Contains("<form"),
            "Offer detail shows existing information, related admin product and a confirmation link");
        var product = await browser.GetStringAsync(root + "/products/2");
        check(product.Contains("<h1>Hidden product</h1>") && product.Contains("Unpublished") && product.Contains("?confirm=true") &&
            product.Contains("Save product details") && product.Contains("Classic Crater artwork present") &&
            product.Contains($"href=\"{root}/offers/12\"") && product.Contains($"src=\"{root}/products/2/image\""),
            "Unpublished product detail shows the editor, artwork and linked offer");
        using (var image = await browser.GetAsync(root + "/products/2/image"))
            check(image.IsSuccessStatusCode && image.Content.Headers.ContentType?.MediaType == "image/jpeg" &&
                image.Headers.CacheControl?.NoStore == true, "Admin image is served through the authorized image route");
        var comparison = await browser.GetStringAsync(root + "/products/duplicate-preview?sourceId=200&destinationId=219");
        check(comparison.Contains("Canonical destination") && comparison.Contains("Fixture conflict") &&
            comparison.Contains("Fixture proposal") && !comparison.Contains("method=\"post\""),
            "Duplicate preview renders both products, conflicts and proposals on a GET-only page");
        var mergePreview = await browser.GetStringAsync(root + "/products/duplicate-preview?sourceId=40&destinationId=41");
        check(mergePreview.Contains("Recommended destination #40") && mergePreview.Contains("Use recommended destination") &&
            mergePreview.Contains("Merge products") && !mergePreview.Contains("method=\"post\""),
            "Merge preview recommends a destination but permits choosing the other direction");
        var mergeConfirmation = await browser.GetStringAsync(root + "/products/duplicate-preview?sourceId=40&destinationId=41&confirm=true");
        var mergeToken = Regex.Match(mergeConfirmation, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        check(mergeConfirmation.Contains("Confirm merge of #40 into #41") && mergeConfirmation.Contains("Fixture proposal") &&
            mergeToken.Length > 0, "Merge confirmation displays the selected IDs, dependent changes and antiforgery token");
        async Task<HttpResponseMessage> ConfirmMerge(bool includeToken)
        {
            var fields = new Dictionary<string, string>
            {
                ["sourceId"] = "40", ["destinationId"] = "41", ["confirmation"] = new string('f', 64)
            };
            if (includeToken) fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(mergeToken);
            using var content = new FormUrlEncodedContent(fields);
            return await browser.PostAsync(root + "/products/merge", content);
        }
        using (var rejectedMerge = await ConfirmMerge(false))
            check(rejectedMerge.StatusCode == HttpStatusCode.BadRequest && api.LastMerge is null,
                "Merge POST without antiforgery does not reach the API");
        using (var merged = await ConfirmMerge(true))
            check(merged.StatusCode == HttpStatusCode.Redirect && api.LastMerge is { SourceId: 40, DestinationId: 41 } &&
                merged.Headers.Location?.OriginalString == root + "/products/40?result=merged",
                "Merge confirmation forwards the chosen direction and redirects to the retired source");
        var editToken = Regex.Match(product, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        async Task<HttpResponseMessage> SaveDetails(string name, bool includeToken = true)
        {
            var fields = new Dictionary<string, string>
            {
                ["action"] = "save-details", ["name"] = name, ["brand"] = "Fixture brand", ["variant"] = "Fixture variant",
                ["pack"] = "1 kg", ["primary"] = "1", ["category"] = "1"
            };
            if (includeToken) fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(editToken);
            using var content = new FormUrlEncodedContent(fields);
            return await browser.PostAsync(root + "/products/2", content);
        }
        using (var rejectedEdit = await SaveDetails("Edited product", false))
            check(rejectedEdit.StatusCode == HttpStatusCode.BadRequest && api.DetailWrites == 0, "Edit form requires antiforgery");
        using (var invalidEdit = await SaveDetails(""))
            check(invalidEdit.StatusCode == HttpStatusCode.BadRequest &&
                (await invalidEdit.Content.ReadAsStringAsync()).Contains("Fixture variant"), "Invalid edit preserves submitted fields");
        using (var saved = await SaveDetails("Edited product"))
            check(saved.StatusCode == HttpStatusCode.Redirect && api.LastEdit is { Name: "Edited product", PrimaryCategoryId: 1 } &&
                (await browser.GetStringAsync(saved.Headers.Location)).Contains("Product details saved."),
                "Authenticated edit posts identity and categories and redirects to the product detail");
        await Status(root + "/offers/999", HttpStatusCode.NotFound);
        var operatorDetail = await browser.GetStringAsync(operatorRoot + "/products/2");
        check(operatorDetail.Contains("href=\"/operator\"") && lists.All(slug => operatorDetail.Contains($"href=\"{operatorRoot}/{slug}\"")),
            "Operator admin paths preserve operator account access and sub-navigation");

        var confirmation = await browser.GetStringAsync(root + "/offers/12?confirm=true");
        var token = Regex.Match(confirmation, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        check(confirmation.Contains("Confirm publish") && token.Length > 0, "Detail confirmation uses antiforgery");
        async Task<HttpResponseMessage> Publish(string path, bool includeToken)
        {
            var form = new Dictionary<string, string> { ["published"] = "true" };
            if (includeToken) form["__RequestVerificationToken"] = WebUtility.HtmlDecode(token);
            using var content = new FormUrlEncodedContent(form);
            return await browser.PostAsync(root + path, content);
        }
        using var rejected = await Publish("/products/2", false);
        check(rejected.StatusCode == HttpStatusCode.BadRequest && api.Writes == 0, "Missing antiforgery blocks the API write");
        using var conflict = await Publish("/offers/12", true);
        check(conflict.StatusCode == HttpStatusCode.Conflict &&
            (await conflict.Content.ReadAsStringAsync()).Contains("Publish the product before publishing this offer."),
            "Publication conflict is shown on the offer detail");
        using var published = await Publish("/products/2", true);
        check(published.StatusCode == HttpStatusCode.Redirect &&
            published.Headers.Location?.OriginalString == root + "/products/2?result=published" &&
            (await browser.GetStringAsync(published.Headers.Location)).Contains("Record published."),
            "Publication confirmation redirects to the same detail with feedback");
        check(Counts(await browser.GetStringAsync(root)).SequenceEqual(["2", "0", "1", "1"]),
            "Returning to the overview fetches updated counts");
    }

    private static IEnumerable<string> Counts(string html) =>
        Regex.Matches(html, @"<span>(\d+)</span>").Select(match => match.Groups[1].Value);

    private sealed class FixtureCookie(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var customerRoute = Request.Path.StartsWithSegments("/catalogue-admin");
            if (customerRoute != (Scheme.Name == CustomerAuthentication.Cookie))
                return Task.FromResult(AuthenticateResult.NoResult());
            var user = Request.Headers["X-Fixture-User"].ToString();
            if (user is not ("admin" or "reader")) return Task.FromResult(AuthenticateResult.NoResult());
            var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user)], Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
    }

    private sealed class FixtureApi : HttpMessageHandler
    {
        public int Writes { get; private set; }
        public int DetailWrites { get; private set; }
        public CatalogueProductEdit? LastEdit { get; private set; }
        public CatalogueProductMerge? LastMerge { get; private set; }
        private CataloguePublicationRow hidden = new(2, "Hidden product", false, null, null, null);

        private CatalogueProductInspection Product(int id, string name) =>
            new(new(id, name, null, null, null, null, null, "product-images/fixture.jpg", hidden.IsPublished,
                [new(1, "Fruit", true, true, true)],
                [new(12, 1, null, "Fixture shop", 2.9m, new(2026, 11, 25), new(2026, 11, 28), false, 0)], []), true);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Parameter != "admin") return new(HttpStatusCode.Forbidden);
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path == "/api/catalogue-admin/products/2")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(Product(2, hidden.Name)) };
            if (request.Method == HttpMethod.Get && path == "/api/catalogue-admin/products/2/image")
            {
                var content = new ByteArrayContent([0xff, 0xd8, 0xff]);
                content.Headers.ContentType = new("image/jpeg");
                return new(HttpStatusCode.OK) { Content = content };
            }
            if (request.Method == HttpMethod.Get && path == "/api/catalogue-admin/products/duplicate-preview")
            {
                var ready = request.RequestUri.Query == "?sourceId=40&destinationId=41";
                return new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new CatalogueDuplicatePreview(Product(ready ? 40 : 200, "Source"),
                        Product(ready ? 41 : 219, "Destination"), ["Fixture conflict"], ["Fixture proposal"], [],
                        ready ? 40 : null, Confirmation: ready ? new string('f', 64) : null))
                };
            }
            if (request.Method == HttpMethod.Post && path == "/api/catalogue-admin/products/merge")
            {
                LastMerge = await request.Content!.ReadFromJsonAsync<CatalogueProductMerge>(cancellationToken);
                return new(HttpStatusCode.NoContent);
            }
            if (request.Method == HttpMethod.Get && path == "/api/catalogue-admin")
                return new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new CataloguePublicationSnapshot(
                        [new(1, "Visible product", true, null, null, null), hidden],
                        [new(11, "Visible offer", true, 1, "Fixture shop", null),
                         new(12, "Hidden offer", false, 2, "Fixture shop", new DateTime(2026, 11, 28))]))
                };

            if (request.Method != HttpMethod.Put) throw new InvalidOperationException("Unexpected fixture request");
            if (path == "/api/catalogue-admin/products/2/details")
            {
                DetailWrites++;
                LastEdit = await request.Content!.ReadFromJsonAsync<CatalogueProductEdit>(cancellationToken);
                if (string.IsNullOrWhiteSpace(LastEdit?.Name)) return new(HttpStatusCode.BadRequest);
                return new(HttpStatusCode.NoContent);
            }
            Writes++;
            var change = await request.Content!.ReadFromJsonAsync<CataloguePublicationChange>(cancellationToken);
            if (change?.IsPublished != true) throw new InvalidOperationException("Unexpected fixture change");
            if (path == "/api/catalogue-admin/offers/12") return new(HttpStatusCode.Conflict);
            if (path != "/api/catalogue-admin/products/2") throw new InvalidOperationException("Unexpected fixture record");
            hidden = hidden with { IsPublished = true };
            return new(HttpStatusCode.NoContent);
        }
    }
}

public class CatalogueUiTokens : DispatchProxy
{
    protected override object Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod?.Name != nameof(ITokenAcquisition.GetAccessTokenForUserAsync))
            throw new NotSupportedException(targetMethod?.Name);
        return Task.FromResult(args!.OfType<ClaimsPrincipal>().Single().FindFirstValue(ClaimTypes.NameIdentifier)!);
    }
}
