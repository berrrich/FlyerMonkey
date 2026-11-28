using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using FlyerMonkey.Api.Controllers;
using FlyerMonkey.Api.Services;
using FlyerMonkey.Shared.Model;
using FlyerMonkey.Shared.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Data.SqlClient;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using SQLServerConnection.Data;

const string local = @"Data Source=(localdb)\MSSQLLocalDB;Initial Catalog=master;Integrated Security=True;Encrypt=False;Connect Timeout=10;Pooling=False";
const string admin = "11111111-1111-4111-8111-111111111111";
const string reader = "22222222-2222-4222-8222-222222222222";
const string disabled = "33333333-3333-4333-8333-333333333333";
const string operatorTenant = "44444444-4444-4444-8444-444444444444";
const string operatorId = "55555555-5555-4555-8555-555555555555";
const string operatorClient = "66666666-6666-4666-8666-666666666666";
const string operatorApi = "77777777-7777-4777-8777-777777777777";
const string operatorIssuer = $"https://login.microsoftonline.com/{operatorTenant}/v2.0";
const string path = "api/catalogue-admin";
var database = "CataloguePublicationFixture_" + Guid.NewGuid().ToString("N");
var artworkFixture = Directory.CreateTempSubdirectory("catalogue-merge-");
var artworkRoot = Path.Combine(artworkFixture.FullName, "DATA", "CustomerCraterArt");
var artwork = new CustomerCraterStore(artworkRoot);
var owner = Guid.NewGuid();
var checks = 0;
void Check(bool pass, string description)
{
    if (!pass) throw new InvalidOperationException(description);
    Console.WriteLine("PASS " + description);
    checks++;
}

await using var db = new SqlConnection(local);
await db.OpenAsync();
async Task<object?> Sql(string sql)
{
    await using var command = new SqlCommand(sql, db);
    return await command.ExecuteScalarAsync();
}
await Sql($"CREATE DATABASE [{database}];");
try
{
    db.ChangeDatabase(database);
    await Sql($"""
        CREATE TABLE dbo.Products (
            ID int PRIMARY KEY, Name nvarchar(100) NOT NULL, Brand nvarchar(100), Variant nvarchar(100),
            PackSizeText nvarchar(100), Barcode nvarchar(100), Category nvarchar(100), ImageBlobPath nvarchar(100), UpdatedUtc datetime2);
        CREATE TABLE dbo.Retailers (ID int PRIMARY KEY, Name nvarchar(100));
        CREATE TABLE dbo.RetailerLocations (ID int PRIMARY KEY, StoreName nvarchar(100), Suburb nvarchar(100));
        CREATE TABLE dbo.Offers (
            ID bigint PRIMARY KEY, ProductID int NOT NULL REFERENCES dbo.Products(ID), RetailerID int NOT NULL,
            RetailerLocationID int NULL, AdvertisedPrice decimal(10,2), RegularPrice decimal(10,2),
            AdvertisedSaving decimal(10,2), PromoText nvarchar(100), UnitPriceText nvarchar(100), ValidFrom date, ValidTo date);
        CREATE TABLE dbo.Categories (ID int PRIMARY KEY, Name nvarchar(100), IsActive bit NOT NULL);
        CREATE TABLE dbo.ProductCategories (ProductID int REFERENCES dbo.Products(ID),
            CategoryID int REFERENCES dbo.Categories(ID), IsPrimary bit NOT NULL, PRIMARY KEY (ProductID, CategoryID));
        CREATE TABLE dbo.ProviderListings (ID int PRIMARY KEY, ProductID int REFERENCES dbo.Products(ID),
            DeliveryProviderID int, RetailerID int, RetailerLocationID int);
        CREATE TABLE dbo.OfferPromotionTypes (OfferID bigint REFERENCES dbo.Offers(ID), PromotionTypeID int);
        CREATE TABLE dbo.Users (UserId int PRIMARY KEY, ExternalTenantId uniqueidentifier, ExternalUserId uniqueidentifier, Status nvarchar(16));
        CREATE TABLE dbo.Roles (RoleId smallint PRIMARY KEY, Name nvarchar(64));
        CREATE TABLE dbo.UserRoles (UserId int, RoleId smallint, PRIMARY KEY (UserId, RoleId));
        CREATE TABLE dbo.ArtworkFixture (ID int PRIMARY KEY,
            ProductID int CONSTRAINT FK_ArtworkFixture_Product REFERENCES dbo.Products(ID), Bytes varbinary(4));
        INSERT dbo.Products (ID, Name, ImageBlobPath) VALUES (1, N'Historical product', N'original/image.jpg'), (2, N'Current product', NULL);
        INSERT dbo.Retailers VALUES (1, N'Fixture shop');
        INSERT dbo.Offers (ID, ProductID, RetailerID, ValidFrom, ValidTo) VALUES
            (10, 1, 1, '2000-01-01', '2000-02-01'),
            (208, 2, 1, '2000-01-01', '2099-12-31');
        INSERT dbo.ArtworkFixture VALUES (3, 1, 0x12345678);
        INSERT dbo.Categories VALUES (1, N'Produce', 1), (2, N'Fruit', 1), (3, N'Legacy', 0);
        INSERT dbo.ProductCategories VALUES (1, 1, 1), (1, 3, 0), (2, 1, 1);
        INSERT dbo.ProviderListings VALUES (12, 1, 5, 1, NULL);
        INSERT dbo.OfferPromotionTypes VALUES (10, 1);
        INSERT dbo.Users VALUES
            (1, '{CustomerIdentity.TenantId}', '{admin}', 'Active'),
            (2, '{CustomerIdentity.TenantId}', '{reader}', 'Active'),
            (3, '{CustomerIdentity.TenantId}', '{disabled}', 'Disabled'),
            (4, '{operatorTenant}', '{operatorId}', 'Active');
        INSERT dbo.Roles VALUES (1, 'Administrator'), (2, 'Reader');
        INSERT dbo.UserRoles VALUES (1, 1), (2, 2), (3, 1), (4, 1);
        """);
    var migration = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "014_001_CataloguePublication.review.sql"));
    try { await Sql(migration); throw new InvalidOperationException("Migration guard failed"); }
    catch (SqlException ex) when (ex.Number == 50200) { }
    Check(await Sql("SELECT COL_LENGTH('dbo.Products', 'IsPublished');") is null or DBNull, "Default migration guard leaves catalogue schema untouched");
    await Sql(migration.Replace("DECLARE @Apply bit = 0;", "DECLARE @Apply bit = 1;"));
    Check((int)(await Sql("SELECT (SELECT COUNT(*) FROM dbo.Products WHERE IsPublished=1) + (SELECT COUNT(*) FROM dbo.Offers WHERE IsPublished=1);"))! == 4,
        "Migration keeps every existing record published");
    await Sql("""
        INSERT dbo.Products (ID, Name) VALUES (3, 'New default product');
        INSERT dbo.Offers (ID, ProductID, RetailerID) VALUES (12, 3, 1);
        """);
    Check((bool)(await Sql("SELECT IsPublished FROM dbo.Offers WHERE ID=12;"))! &&
        (bool)(await Sql("SELECT IsPublished FROM dbo.Products WHERE ID=3;"))!, "Legacy inserts retain published defaults");
    try
    {
        await Sql("UPDATE dbo.Offers SET RequiredProductPublication = NULL WHERE ID=12;");
        throw new InvalidOperationException("Offer publication constraint failed");
    }
    catch (SqlException ex) when (ex.Number == 547)
    { Check(true, "Direct SQL cannot bypass a published offer's product requirement"); }

    var catalogueSql = new SqlConnectionStringBuilder(local) { InitialCatalog = database }.ConnectionString;
    using var rsa = RSA.Create(2048);
    var signingKey = new RsaSecurityKey(rsa) { KeyId = "catalogue-test" };
    var apiRoot = Directory.CreateDirectory(Path.Combine(artworkFixture.FullName, "FlyerMonkey.Api")).FullName;
    var sharedRoot = Directory.CreateDirectory(Path.Combine(artworkFixture.FullName, "FlyerMonkey", "FlyerMonkey.Shared")).FullName;
    await File.WriteAllTextAsync(Path.Combine(apiRoot, "FlyerMonkey.Api.csproj"), "");
    await File.WriteAllTextAsync(Path.Combine(sharedRoot, "FlyerMonkey.Shared.csproj"), "");
    await File.WriteAllTextAsync(Path.Combine(apiRoot, "approved-artwork.json"), """{"SchemaVersion":1,"Entries":[]}""");
    var classicRoot = Directory.CreateDirectory(Path.Combine(artworkRoot, "classic-public")).FullName;
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", ContentRootPath = apiRoot });
    builder.Logging.ClearProviders();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Authentication:Enabled"] = "true", ["Authentication:TenantId"] = operatorTenant,
        ["Authentication:OperatorObjectId"] = operatorId, ["Authentication:ApiClientId"] = operatorApi,
        ["Authentication:AllowedClientIds:0"] = operatorClient, ["CustomerAuthentication:Enabled"] = "true",
        ["ApprovedArtwork:Enabled"] = "true", ["CatalogueMerge:Enabled"] = "true",
        ["CraterIt:Enabled"] = "true", ["CustomerCrater:Enabled"] = "true",
        ["CustomerCrater:AllowedCustomerId"] = owner.ToString()
    });
    builder.Services.AddFlyerMonkeyAuthentication(builder.Configuration);
    builder.Services.AddCustomerAuthentication(builder.Configuration);
    foreach (var (scheme, issuer) in new[] { (JwtBearerDefaults.AuthenticationScheme, operatorIssuer),
                 (CustomerAuthentication.Scheme, CustomerIdentity.Issuer) })
    {
        builder.Services.PostConfigure<JwtBearerOptions>(scheme, options =>
        {
            var metadata = new OpenIdConnectConfiguration { Issuer = issuer };
            metadata.SigningKeys.Add(signingKey);
            options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
        });
    }
    builder.Services.AddControllers().AddApplicationPart(typeof(CatalogueAdminController).Assembly);
    builder.Services.AddSingleton(new CataloguePublication(catalogueSql));
    builder.Services.AddSingleton<IProductRepository>(new ProductRepository(catalogueSql, publishedOnly: true));
    builder.Services.AddSingleton<FlyerMonkey.Shared.Services.IOfferRepository>(new OfferRepository(catalogueSql));
    builder.Services.AddSingleton<ProductService>();
    builder.Services.AddSingleton<ICustomerCraterStore>(artwork);
    builder.Services.AddSingleton(new ClassicCraterArtwork(classicRoot, artwork));
    builder.Services.AddSingleton<ICraterArtworkStore>(sp => new LocalCraterArtworkStore(
        Path.Combine(artworkFixture.FullName, "DATA", "CraterArt"), sp.GetRequiredService<ILogger<LocalCraterArtworkStore>>()));
    builder.Services.AddSingleton<ICustomerRepository>(new MergeFixtureCustomers(Guid.Parse(admin), owner));
    builder.Services.AddSingleton(new ProductImageService(new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { ["ConnectionStrings:BlobStorage"] = "UseDevelopmentStorage=true" }).Build()));
    await using var app = builder.Build();
    // Emulate HTTPS for the fixture's loopback-only artwork route without a machine certificate.
    app.Use(async (context, next) => { context.Request.Scheme = "https"; await next(); });
    app.UseAuthentication();
    app.UseAuthorization();
    app.MapControllers();
    await app.StartAsync();
    using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    string Token(string subject, string scope = "Customer.Access", bool isOperator = false)
    {
        var claims = new Claim[]
        {
            new("tid", isOperator ? operatorTenant : CustomerIdentity.TenantId), new("oid", subject),
            new("azp", isOperator ? operatorClient : CustomerIdentity.WebClientId), new("ver", "2.0"),
            new("scp", scope), new("roles", "Administrator")
        };
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            isOperator ? operatorIssuer : CustomerIdentity.Issuer, isOperator ? operatorApi : CustomerIdentity.ApiClientId,
            claims, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5),
            new SigningCredentials(signingKey, SecurityAlgorithms.RsaSha256)));
    }
    var adminToken = Token(admin);
    async Task<HttpResponseMessage> Call(string url, string? token = null, bool? publish = null)
    {
        using var request = new HttpRequestMessage(publish.HasValue ? HttpMethod.Put : HttpMethod.Get, url);
        if (token is not null) request.Headers.Authorization = new("Bearer", token);
        if (publish.HasValue) request.Content = JsonContent.Create(new CataloguePublicationChange(publish.Value));
        return await http.SendAsync(request);
    }
    async Task Status(string url, HttpStatusCode expected, string description, string? token = null, bool? publish = null)
    {
        using var response = await Call(url, token, publish);
        Check(response.StatusCode == expected, $"{description} ({(int)response.StatusCode}, expected {(int)expected})");
    }
    async Task<long[]> Offered(string suffix) =>
        (await http.GetFromJsonAsync<List<OfferSummary>>($"api/offers{suffix}"))!.Select(row => (long)row.OfferID).Order().ToArray();
    async Task<int[]> Products() =>
        (await http.GetFromJsonAsync<List<Product>>("api/products"))!.Select(row => row.ID).Order().ToArray();

    await Status(path, HttpStatusCode.Unauthorized, "Anonymous admin list denied");
    await Status(path + "/offers/10", HttpStatusCode.Unauthorized, "Anonymous admin write denied", publish: false);
    await Status(path, HttpStatusCode.Unauthorized, "Invalid bearer denied", "invalid-token");
    await Status(path + "/offers/10", HttpStatusCode.Forbidden, "Reader with Administrator token claim cannot write", Token(reader), false);
    await Status(path, HttpStatusCode.Forbidden, "Disabled Administrator denied", Token(disabled));
    await Status(path, HttpStatusCode.Forbidden, "Missing SQL identity denied", Token(Guid.NewGuid().ToString()));
    await Status(path, HttpStatusCode.Forbidden, "Wrong delegated scope denied", Token(admin, "Wrong.Scope"));
    await Status(path + "/access", HttpStatusCode.NoContent, "Valid operator with SQL Administrator granted", Token(operatorId, "Crater.Access", true));
    await Status(path + "/access", HttpStatusCode.NoContent, "Valid customer with SQL Administrator granted", adminToken);
    var editUrl = path + "/products/1/details";
    var detailUrl = path + "/products/1";
    var previewUrl = path + "/products/duplicate-preview";
    var pair = previewUrl + "?sourceId=1&destinationId=2";
    var edit = new CatalogueProductEdit("  Edited name  ", "  Brand ", " ", "1 kg", [2, 3], 2);
    async Task Edit(CatalogueProductEdit body, HttpStatusCode expected, string description, string? bearer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, editUrl) { Content = JsonContent.Create(body) };
        if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
        using var response = await http.SendAsync(request);
        Check(response.StatusCode == expected, $"{description} ({(int)response.StatusCode}, expected {(int)expected})");
    }
    await Edit(edit, HttpStatusCode.Unauthorized, "Anonymous product edit denied", null);
    await Edit(edit, HttpStatusCode.Forbidden, "Reader product edit denied", Token(reader));
    await Edit(edit, HttpStatusCode.Forbidden, "Disabled administrator product edit denied", Token(disabled));
    await Edit(edit with { Name = " " }, HttpStatusCode.BadRequest, "Blank product name rejected", adminToken);
    await Edit(edit with { Variant = new string('x', 151) }, HttpStatusCode.BadRequest, "Oversize variant rejected", adminToken);
    await Edit(edit with { PrimaryCategoryId = 1 }, HttpStatusCode.BadRequest, "Primary category must be selected", adminToken);
    await Edit(edit with { CategoryIds = [2, 2] }, HttpStatusCode.BadRequest, "Duplicate categories rejected", adminToken);
    await Edit(edit with { CategoryIds = [2, 999] }, HttpStatusCode.BadRequest, "Unknown category rejected", adminToken);
    Check((string?)await Sql("SELECT Name FROM dbo.Products WHERE ID=1") == "Historical product" &&
        (int)(await Sql("SELECT COUNT(*) FROM dbo.ProductCategories WHERE ProductID=1 AND CategoryID=1 AND IsPrimary=1"))! == 1,
        "Invalid edits leave both product and category assignments intact");
    await Edit(edit, HttpStatusCode.NoContent, "Administrator edits product and category assignments", adminToken);
    using (var response = await Call(detailUrl, adminToken))
    {
        var detail = (await response.Content.ReadFromJsonAsync<CatalogueProductInspection>())!.Product;
        Check(detail.Name == "Edited name" && detail.Brand == "Brand" && detail.Variant is null &&
            detail.PackSizeText == "1 kg" && detail.LegacyCategory == "Fruit" && detail.IsPublished &&
            detail.ImageReference == "original/image.jpg" &&
            detail.Categories.Where(c => c.Assigned).Select(c => c.Id).Order().SequenceEqual([2, 3]) &&
            detail.Categories.Single(c => c.Primary).Id == 2 &&
            detail.Offers.Single() is { Id: 10, IsPublished: true, PromotionLinks: 1 },
            "Detail returns persisted identity, primary and inactive category, original image, and the published offer");
    }
    using (var publicProduct = await http.GetAsync("api/products/1"))
        Check((await publicProduct.Content.ReadFromJsonAsync<Product>())?.Name == "Edited name",
            "Public product detail shows the saved identity");
    await Status(pair, HttpStatusCode.Unauthorized, "Anonymous duplicate preview denied");
    await Status(pair, HttpStatusCode.Forbidden, "Reader duplicate preview denied", Token(reader));
    await Status(previewUrl + "?sourceId=1&destinationId=1", HttpStatusCode.BadRequest, "Identical IDs rejected", adminToken);
    await Status(previewUrl + "?sourceId=1&destinationId=999", HttpStatusCode.NotFound, "Missing destination rejected", adminToken);
    using (var response = await Call(pair, adminToken))
    {
        var preview = (await response.Content.ReadFromJsonAsync<CatalogueDuplicatePreview>())!;
        Check(preview.Source.Product.Id == 1 && preview.Destination.Product.Id == 2 &&
            preview.Source.Product.ProviderListings.Single().Id == 12 &&
            preview.ProposedActions.Any(action => action.Contains("Offer #10")) &&
            preview.Conflicts.Any(conflict => conflict.Contains("Primary category")) &&
            preview.ForeignKeys.Any(key => key.Contains("ArtworkFixture")) &&
            (int)(await Sql("SELECT ProductID FROM dbo.Offers WHERE ID=10"))! == 1,
            "Duplicate preview compares both records, flags unknown dependents and leaves the offer assigned");
    }
    await Status(path + "/products/999", HttpStatusCode.NotFound, "Missing record returns 404", adminToken, false);
    await Sql("""
        INSERT dbo.Offers (ID, ProductID, RetailerID, ValidFrom, ValidTo, IsPublished, RequiredProductPublication)
        VALUES (228, 2, 1, '2000-01-01', '2099-12-31', 0, NULL);
        """);
    Check((await Offered("")).SequenceEqual([10L, 12L, 208L]) &&
        (await Offered("/current")).SequenceEqual([208L]) &&
        (await Offered("/previous")).SequenceEqual([10L]) &&
        (await Products()).SequenceEqual([1, 2, 3]), "Public lists retain their date and catalogue semantics");
    await Status("api/offers/10", HttpStatusCode.OK, "Published historical offer has a direct API detail");
    using (var response = await Call("api/offers/current"))
    {
        var sameProduct = (await response.Content.ReadFromJsonAsync<List<OfferSummary>>())!
            .Where(offer => offer.ProductID == 2).Select(offer => offer.OfferID);
        Check(sameProduct.SequenceEqual([208]) && response.Headers.CacheControl?.NoStore == true,
            "Current offers expose only the published sibling for the same product and cannot be cached");
    }
    await Status("api/offers/228", HttpStatusCode.NotFound, "Hidden sibling cannot be fetched by public ID");
    await Status("api/offers/208", HttpStatusCode.OK, "Published sibling remains accessible by public ID");
    await Status(path + "/offers/208", HttpStatusCode.NoContent, "Current offer can be unpublished", adminToken, false);
    Check((await Offered("/current")).Length == 0, "Hidden current offer disappears from current offers");
    await Status(path + "/offers/208", HttpStatusCode.NoContent, "Current offer can be republished", adminToken, true);
    await Status(path + "/products/1", HttpStatusCode.Conflict, "Published historical offer blocks product unpublish", adminToken, false);
    await Status(path + "/offers/10", HttpStatusCode.NoContent, "Offer can be unpublished", adminToken, false);
    Check((await Products()).Contains(1), "Unpublishing offer leaves product visible");
    Check((await Offered("/previous")).Length == 0 && !(await Offered("")).Contains(10), "Hidden offer disappears from previous and all offers");
    await Status("api/offers/10", HttpStatusCode.NotFound, "Unpublished offer detail returns 404");
    await Status(path + "/products/1", HttpStatusCode.NoContent, "Product can be unpublished after offer", adminToken, false);
    Check(!(await Products()).Contains(1), "Unpublished product disappears from public catalogue");
    await Status("api/products/1", HttpStatusCode.NotFound, "Unpublished product detail returns 404");
    await Status("api/products/1/image", HttpStatusCode.NotFound, "Unpublished product original image returns 404");
    await Status(path + "/offers/10", HttpStatusCode.Conflict, "Unpublished product blocks offer publication", adminToken, true);
    using (var response = await Call(path, adminToken))
    {
        var snapshot = await response.Content.ReadFromJsonAsync<CataloguePublicationSnapshot>();
        Check(snapshot!.Products.Single(row => row.Id == 1).IsPublished == false &&
            snapshot.Offers.Single(row => row.Id == 10).IsPublished == false &&
            snapshot.Offers.Single(row => row.Id == 208).IsPublished &&
            !snapshot.Offers.Single(row => row.Id == 228).IsPublished, "Administrator sees both siblings with their actual publication states");
    }
    await CatalogueWebChecks.RunAsync(http.BaseAddress!, adminToken, Token(reader), Check);
    await Status(path + "/products/1", HttpStatusCode.NoContent, "Product can be republished", adminToken, true);
    Check((await Products()).Contains(1) && (await Offered("/previous")).Length == 0, "Publishing product leaves its offers unpublished");

    var publishOffer = Call(path + "/offers/10", adminToken, true);
    var unpublishProduct = Call(path + "/products/1", adminToken, false);
    using var offerOutcome = await publishOffer;
    using var productOutcome = await unpublishProduct;
    var outcomes = new[] { offerOutcome.StatusCode, productOutcome.StatusCode };
    Check(outcomes.Count(code => code == HttpStatusCode.NoContent) == 1 &&
        outcomes.Any(code => code is HttpStatusCode.Conflict or HttpStatusCode.ServiceUnavailable),
        "Concurrent conflicting publications admit one change");
    // SQL can choose a deadlock victim while both foreign-key checks are in flight.
    // Recheck the losing request once the winner has committed.
    if (offerOutcome.StatusCode == HttpStatusCode.ServiceUnavailable)
        await Status(path + "/offers/10", HttpStatusCode.Conflict, "Offer retry observes the committed product state", adminToken, true);
    if (productOutcome.StatusCode == HttpStatusCode.ServiceUnavailable)
        await Status(path + "/products/1", HttpStatusCode.Conflict, "Product retry observes the committed offer state", adminToken, false);
    Check((int)(await Sql("SELECT COUNT(*) FROM dbo.Offers o JOIN dbo.Products p ON p.ID=o.ProductID WHERE o.IsPublished=1 AND p.IsPublished=0;"))! == 0,
        "Concurrent writes cannot introduce an invalid combination");

    Check((string?)await Sql("SELECT ImageBlobPath FROM dbo.Products WHERE ID=1;") == "original/image.jpg" &&
        (await Sql("SELECT Bytes FROM dbo.ArtworkFixture WHERE ID=3 AND ProductID=1;") as byte[])!.SequenceEqual(new byte[] { 0x12, 0x34, 0x56, 0x78 }) &&
        (int)(await Sql("SELECT COUNT(*) FROM dbo.Offers WHERE ID=10 AND ProductID=1 AND ValidTo='2000-02-01';"))! == 1,
        "Publication preserves product image reference, artwork bytes, and offer ID and history");
    await ProductMergeChecks.RunAsync(Sql, http, adminToken, Token(reader), owner, artwork, classicRoot, Check);
    await Sql("DELETE dbo.UserRoles WHERE UserId=1 AND RoleId=1;");
    await Status(path + "/offers/10", HttpStatusCode.Forbidden, "Role revocation is enforced on the next mutation", adminToken, false);
    await app.StopAsync();
}
finally
{
    db.ChangeDatabase("master");
    await Sql($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];");
    artworkFixture.Delete(recursive: true);
}
Console.WriteLine($"{checks} catalogue publication checks passed.");

sealed class MergeFixtureCustomers(Guid ownerSubject, Guid owner) : ICustomerRepository
{
    public Task<CustomerAccount?> GetAsync(Guid tenant, Guid user, CancellationToken token) =>
        Task.FromResult<CustomerAccount?>(new(user == ownerSubject ? owner : Guid.Empty, "Active", false));

    public Task<CustomerAccount> ProvisionAsync(Guid tenant, Guid user, CancellationToken token) =>
        throw new NotSupportedException();
}
