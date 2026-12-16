using System.Net;
using System.Text;
using BookingService.Application;
using BookingService.Infrastructure;
using BookingService.Infrastructure.Http;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using VaultSharp;
using VaultSharp.Core;
using VaultSharp.V1.AuthMethods.Token;
using VaultSharp.V1.Commons;
using NLog;
using NLog.Web;

// Initialize NLog
var logger = NLog.LogManager.Setup()
    .LoadConfigurationFromAppSettings()
    .GetCurrentClassLogger();

logger.Info("Starting BookingService");

var builder = WebApplication.CreateBuilder(args);

// Configure NLog
builder.Logging.ClearProviders();
builder.Host.UseNLog();

// Connect to Vault
var httpClientHandler = new HttpClientHandler();

httpClientHandler.ServerCertificateCustomValidationCallback =
    (message, cert, chain, errors) => true;

string vaultToken = builder.Configuration["VAULT_TOKEN"]
    ?? throw new InvalidOperationException("VAULT_TOKEN mangler");
string vaultAddr = builder.Configuration["VAULT_ADDR"]
    ?? throw new InvalidOperationException("VAULT_ADDR mangler");

var authMethod = new TokenAuthMethodInfo(vaultToken);

var vaultSettings = new VaultClientSettings(vaultAddr, authMethod)
{
    MyHttpClientProviderFunc = handler => new HttpClient(httpClientHandler)
};

IVaultClient vaultClient = new VaultClient(vaultSettings);

// Get Issuer and Secret from Vault
Secret<SecretData> jwtSecret =
    await vaultClient.V1.Secrets.KeyValue.V2.ReadSecretAsync(
        path: "jwt",
        mountPoint: "secret");

string myIssuer = jwtSecret.Data.Data["Issuer"].ToString()!;
string mySecret = jwtSecret.Data.Data["Secret"].ToString()!;

// MongoDB: credentials hentes fra Vault (secret/mongodb, nøglen "ConnectionString").
// Findes hemmeligheden ikke, bruges miljøvariablen MONGODB_CONNECTION_STRING (lokal udvikling).
string? mongoConnectionString = builder.Configuration["MONGODB_CONNECTION_STRING"];
try
{
    Secret<SecretData> mongoSecret =
        await vaultClient.V1.Secrets.KeyValue.V2.ReadSecretAsync(
            path: "mongodb",
            mountPoint: "secret");
    mongoConnectionString = mongoSecret.Data.Data["ConnectionString"].ToString();
}
catch (VaultApiException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
{
    // Ingen hemmelighed i Vault: behold værdien fra miljøvariablen
}

string mongoDatabase = builder.Configuration["MONGODB_DATABASE"] ?? "BookingDb";

builder.Services.AddBookingPersistence(
    mongoConnectionString
        ?? throw new InvalidOperationException(
            "MongoDB mangler: læg ConnectionString i Vault (secret/mongodb) eller sæt MONGODB_CONNECTION_STRING"),
    mongoDatabase);

// RabbitMQ: lytter på MemberDeleted fra MemberService (BR11)
builder.Services.AddMemberDeletedConsumer(builder.Configuration);

// HttpClients til ClassService og MemberService (BR02, BR03). JWT sendes videre i kaldene.
builder.Services.AddServiceClients(builder.Configuration);

// Bookingprocessen, som BookingsController bruger
builder.Services.AddScoped<IBookingManager, BookingManager>();

// Add services to the container.

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters()
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = myIssuer,
            ValidAudience = "fitlife-api",
            IssuerSigningKey =
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(mySecret))
        };
    });

builder.Services.AddControllers();
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));

app.Run();