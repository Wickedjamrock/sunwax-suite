using Sunwax.Core.Api;
using Sunwax.Modules.Finance;
using Sunwax.Modules.Hr;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Sunwax")
    ?? throw new InvalidOperationException("ConnectionStrings:Sunwax fehlt.");
var profilesDir = builder.Configuration["Sunwax:ProfilesDirectory"]
    ?? Path.Combine(AppContext.BaseDirectory, "profiles");

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddSunwaxCore(connectionString, profilesDir,
    new FinanceModule(),
    new HrModule());

// Übergangslösung bis zur Anmeldung: Mandant/Benutzer per Header. Nur in der Entwicklung erlaubt.
var allowHeaderIdentity = builder.Configuration.GetValue<bool>("Sunwax:AllowHeaderIdentity");
if (allowHeaderIdentity && !builder.Environment.IsDevelopment())
    throw new InvalidOperationException(
        "Sunwax:AllowHeaderIdentity ist nur in der Entwicklungsumgebung erlaubt (ASPNETCORE_ENVIRONMENT=Development).");

var app = builder.Build();

await app.Services.InitializeSunwaxAsync();

app.UseExceptionHandler();
app.UseSunwaxCore(allowHeaderIdentity);
app.MapOpenApi();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapSunwaxApi();

app.Run();

public partial class Program;
