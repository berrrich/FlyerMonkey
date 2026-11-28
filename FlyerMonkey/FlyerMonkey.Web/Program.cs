using FlyerMonkey.Shared.Services;
using FlyerMonkey.Web.Components;
using Syncfusion.Blazor;
using FlyerMonkey.Web.Services;
using Microsoft.AspNetCore.Components.Web;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddScoped<WebsiteCraterSession>();
builder.Services.AddScoped<IWebsiteCraterSession>(sp => sp.GetRequiredService<WebsiteCraterSession>());
builder.Services.AddScoped<ICustomerSession>(sp => sp.GetRequiredService<WebsiteCraterSession>());
builder.Services.AddScoped<ILocalDevelopmentGeneration, LocalDevelopmentGeneration>();
var operatorAuthentication = FlyerMonkey.Web.Services.OperatorAuthentication.AddOperatorAuthentication(
    builder.Services, builder.Configuration, builder.Environment);
var customerAuthentication = builder.Services.AddCustomerAuthentication(builder.Configuration, builder.Environment);
if (builder.Environment.IsDevelopment() && customerAuthentication)
    builder.Services.AddSingleton(new ClassicCraterImages(CustomerAuthentication.ApiUri(builder.Configuration, builder.Environment)));

// Add services to the container.
builder.Services.AddRazorComponents()
    .RegisterPersistentService<WebsiteCraterSession>(RenderMode.InteractiveServer)
    .AddInteractiveServerComponents();

builder.Services.AddSyncfusionBlazor();
builder.Services.AddHttpClient("CatalogueAdmin", client => client.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddApprovedArtworkClient(builder.Configuration.GetValue<bool>("ApprovedArtwork:Enabled"),
    builder.Configuration["ApprovedArtwork:ApiBaseUrl"]);

builder.Services.AddWebCraterClients(builder.Environment.IsDevelopment(),
    builder.Configuration.GetValue<bool>("CraterIt:Enabled"), builder.Configuration["CraterIt:ApiBaseUrl"]);

builder.Services.AddPublicCatalogueClients(builder.Configuration, builder.Environment);

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

if (operatorAuthentication || customerAuthentication)
{
    app.UseAuthentication();
}
// Authenticate the separate customer cookie before any endpoint can start rendering.
// The scoped service persists presentation booleans into the interactive circuit.
app.Use(async (context, next) =>
{
    await context.RequestServices.GetRequiredService<WebsiteCraterSession>().CaptureCustomerAsync(context);
    await next(context);
});
if (operatorAuthentication || customerAuthentication)
{
    app.UseAuthorization();
    if (operatorAuthentication) app.MapOperatorAuthentication();
    if (customerAuthentication)
    {
        app.MapCustomerAuthentication();
        app.MapCustomerCrater();
    }
}
app.UseAntiforgery();
app.MapCatalogueAdmin(operatorAuthentication, customerAuthentication);

app.MapStaticAssets();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddAdditionalAssemblies(
        typeof(FlyerMonkey.Shared._Imports).Assembly);

app.Run();
