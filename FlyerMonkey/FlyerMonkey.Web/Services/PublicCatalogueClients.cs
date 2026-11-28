using FlyerMonkey.Shared.Services;

namespace FlyerMonkey.Web.Services;

public static class PublicCatalogueClients
{
    public static void AddPublicCatalogueClients(this IServiceCollection services,
        IConfiguration configuration, IWebHostEnvironment environment)
    {
        var configured = configuration["PublicCatalogue:ApiBaseUrl"];
        var apiRoot = new Uri(PublicApiClientRegistration.ApiBaseUrl);
        if (configured is not null)
        {
            if (!Uri.TryCreate(configured, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                uri.AbsolutePath != "/" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                (environment.IsDevelopment() && !uri.IsLoopback))
                throw new InvalidOperationException("Configure PublicCatalogue:ApiBaseUrl as an HTTPS API root. Development overrides must use loopback.");
            apiRoot = uri;
        }

        services.AddHttpClient<IProductService, ProductApiService>(client => client.BaseAddress = apiRoot)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHttpClient<IOfferService, OfferApiService>(client => client.BaseAddress = apiRoot)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
    }
}
