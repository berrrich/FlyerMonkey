using FlyerMonkey.Api.Services;
using FlyerMonkey.Shared.Services;
using SQLServerConnection.Data;
using Microsoft.Data.SqlClient;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddFlyerMonkeyAuthentication(builder.Configuration);
var customerAuthentication = builder.Services.AddCustomerAuthentication(builder.Configuration);

var rawConnectionString =
    Environment.GetEnvironmentVariable(
        "FLYERMONKEY_SQL_CONNECTION")
    ?? throw new InvalidOperationException(
        "FLYERMONKEY_SQL_CONNECTION is not set.");

var connectionStringBuilder =
    new SqlConnectionStringBuilder(rawConnectionString)
    {
        ConnectTimeout = 5
    };

var sqlConnectionString =
    connectionStringBuilder.ConnectionString;

if (customerAuthentication)
    builder.Services.AddSingleton<ICustomerRepository>(new CustomerRepository(sqlConnectionString));

builder.Services.AddSingleton<IProductRepository>(
    new ProductRepository(sqlConnectionString, publishedOnly: true));

builder.Services.AddScoped<ProductService>();
builder.Services.AddSingleton(new CataloguePublication(sqlConnectionString));

builder.Services.AddScoped<ProductImageService>();

builder.Services.AddScoped<ImageGenerationService>();
builder.Services.AddSingleton<ICustomerCraterStore>(sp =>
    new CustomerCraterStore(CustomerCraterStore.Root(sp.GetRequiredService<IWebHostEnvironment>())));
builder.Services.AddTransient<ICustomerCraterProvider, CustomerCraterProvider>();
builder.Services.AddSingleton(sp => new ClassicCraterArtwork(
    Path.Combine(CustomerCraterStore.Root(sp.GetRequiredService<IWebHostEnvironment>()), "classic-public"),
    sp.GetRequiredService<ICustomerCraterStore>()));
builder.Services.AddSingleton(sp => new ApprovedArtworkReader(ApprovedArtworkReader.CreateContainer(
    sp.GetRequiredService<IConfiguration>()["ApprovedArtwork:ServiceUri"], managedIdentityOnly: true),
    sp.GetRequiredService<ILogger<ApprovedArtworkReader>>()));
builder.Services.AddSingleton<ICraterArtworkStore>(sp => CraterArtworkStoreFactory.Create(
    sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<IWebHostEnvironment>(),
    sp.GetRequiredService<ILoggerFactory>()));

// Add services to the container.

builder.Services.AddControllers();

builder.Services.AddOpenApi();

builder.Services.AddScoped<
    FlyerMonkey.Shared.Services.IOfferRepository>(sp =>
        new SQLServerConnection.Data.OfferRepository(sqlConnectionString));

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();
