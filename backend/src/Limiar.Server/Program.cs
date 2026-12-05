using Limiar.Server.Auth;
using Limiar.Server.Config;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

// Config de jogo: falha rápida no startup se ausente/inválida.
var configDir = builder.Configuration["Limiar:ConfigDir"] ?? Path.Combine(AppContext.BaseDirectory, "config");
builder.Services.AddSingleton(LimiarConfig.Load(configDir));
builder.Services.AddSingleton(sp => sp.GetRequiredService<LimiarConfig>().Economy);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.Section));
var jwt = builder.Configuration.GetSection(JwtOptions.Section).Get<JwtOptions>() ?? new JwtOptions();
var signingKey = jwt.SigningKey(); // falha rápida se a chave faltar/for curta
builder.Services.AddSingleton<ITokenIssuer, DevTokenIssuer>();

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = false;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = signingKey,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ClockSkew = TimeSpan.FromSeconds(30),
        };
    });
builder.Services.AddAuthorization();

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

// Token de dev: só existe em Development (fora dele a rota não é mapeada -> 404).
if (app.Environment.IsDevelopment())
{
    app.MapPost("/dev/token", (DevTokenRequest? req, ITokenIssuer issuer) =>
    {
        var userId = string.IsNullOrWhiteSpace(req?.UserId) ? Guid.NewGuid().ToString("N") : req.UserId.Trim();
        var name = string.IsNullOrWhiteSpace(req?.DisplayName) ? $"dev-{userId[..Math.Min(6, userId.Length)]}" : req.DisplayName.Trim();
        return Results.Ok(issuer.Issue(userId, name));
    });
}

app.Run();

internal sealed record DevTokenRequest(string? UserId, string? DisplayName);

public partial class Program;
