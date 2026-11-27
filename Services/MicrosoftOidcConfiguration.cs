using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Splitbill.Data;

namespace Splitbill.Services;

public static class MicrosoftOidcConfiguration
{
    public const string Scheme = "MicrosoftLink";

    public static void Configure(OpenIdConnectOptions options)
    {
        options.SignInScheme = "MicrosoftLinkCookie";
        options.Authority = "https://login.microsoftonline.com/00000000-0000-0000-0000-000000000000/v2.0";
        options.ClientId = "unconfigured";
        // Skip metadata discovery until usable Entra credentials are loaded.
        options.Configuration = new OpenIdConnectConfiguration();
        options.CallbackPath = "/account/microsoft/oauth-callback";
        options.ResponseType = "code";
        // A top-level GET preserves the existing Lax session and account-binding cookies.
        options.ResponseMode = OpenIdConnectResponseMode.Query;
        options.UsePkce = true;
        options.MapInboundClaims = false;
        options.SaveTokens = false;
        options.GetClaimsFromUserInfoEndpoint = false;
        options.RequireHttpsMetadata = true;
        options.Scope.Clear();
        options.Scope.Add("openid"); options.Scope.Add("profile"); options.Scope.Add("email");
        options.TokenValidationParameters.NameClaimType = "name";
        options.TokenValidationParameters.ValidateIssuer = true;
        options.TokenValidationParameters.ValidateAudience = true;
        options.TokenValidationParameters.ValidateLifetime = true;
        options.TokenValidationParameters.RequireSignedTokens = true;
        options.Events.OnRedirectToIdentityProvider = context =>
        {
            if (context.Options.ClientId == "unconfigured")
            {
                context.HttpContext.RequestServices.GetRequiredService<ILogger<MicrosoftOidcNamedOptions>>()
                    .LogWarning("Microsoft sign-in challenge stopped because usable Entra credentials were unavailable.");
                context.Response.Redirect(context.Properties.Items.ContainsKey("security-intent") ? "/account/settings?verificationError=true" : "/account/login?microsoftError=true");
                context.HandleResponse();
                return Task.CompletedTask;
            }
            context.ProtocolMessage.Prompt = context.Properties.Items.ContainsKey("security-intent") ? "login" : "select_account";
            if (context.Properties.Items.ContainsKey("link-intent") || context.Properties.Items.ContainsKey("security-intent"))
                context.ProtocolMessage.MaxAge = "0";
            return Task.CompletedTask;
        };
        options.Events.OnMessageReceived = context =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            return Task.CompletedTask;
        };
        options.Events.OnTokenValidated = async context =>
        {
            var db = context.HttpContext.RequestServices.GetRequiredService<ApplicationDbContext>();
            var config = await db.MicrosoftIntegrationConfigurations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1);
            var login = await db.MicrosoftLoginConfigurations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == 1);
            if (config is null || login?.Enabled != true || MicrosoftIdentity.Read(context.Principal, config.TenantId) is null)
                context.Fail("Microsoft identity is not allowed.");
        };
        options.Events.OnRemoteFailure = context =>
        {
            // Provider errors may contain personal data or protocol details. Keep them off the URL.
            context.HttpContext.RequestServices.GetRequiredService<ILogger<MicrosoftOidcNamedOptions>>()
                .LogWarning("Microsoft sign-in callback failed ({FailureType}).", context.Failure?.GetType().Name ?? "Unknown");
            context.Response.Redirect(context.Properties?.Items.ContainsKey("security-intent") == true ? "/account/settings?verificationError=true" : "/account/login?microsoftError=true");
            context.HandleResponse();
            return Task.CompletedTask;
        };
    }
}

public sealed class MicrosoftOidcNamedOptions(IServiceScopeFactory scopeFactory) : IConfigureNamedOptions<OpenIdConnectOptions>
{
    public void Configure(string? name, OpenIdConnectOptions options)
    {
        if (name != MicrosoftOidcConfiguration.Scheme) return;
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var config = db.MicrosoftIntegrationConfigurations.AsNoTracking().SingleOrDefault(x => x.Id == 1);
        if (config is null || !Guid.TryParse(config.TenantId, out var tenant) ||
            !Guid.TryParse(config.ClientId, out _) || string.IsNullOrWhiteSpace(config.ProtectedClientSecret)) return;
        try
        {
            var secret = scope.ServiceProvider.GetRequiredService<IMicrosoftSecretProtector>().Unprotect(config.ProtectedClientSecret);
            options.Authority = $"https://login.microsoftonline.com/{tenant:D}/v2.0";
            options.ClientId = config.ClientId;
            options.ClientSecret = secret;
            options.Configuration = null;
        }
        catch (InvalidOperationException)
        {
            // A moved or damaged DPAPI key must not block local recovery login.
            scope.ServiceProvider.GetRequiredService<ILogger<MicrosoftOidcNamedOptions>>()
                .LogWarning("Microsoft credentials cannot be decrypted; local login remains available.");
        }
    }
    public void Configure(OpenIdConnectOptions options) => Configure(MicrosoftOidcConfiguration.Scheme, options);
}
