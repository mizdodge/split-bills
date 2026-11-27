using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using Splitbill.Data;
using Splitbill.Models;
using Splitbill.Services;
using Xunit;

namespace Splitbill.Tests;
public sealed class MicrosoftOidcTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GlobalCredentialsUseDiscoveryOnlyWhenTheyCanBeDecrypted(bool usableSecret)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var tenant = Guid.NewGuid().ToString();
        var client = Guid.NewGuid().ToString();
        using var services = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(options => options.UseSqlite(connection))
            .AddSingleton<IDataProtectionProvider, EphemeralDataProtectionProvider>()
            .AddSingleton<IMicrosoftSecretProtector, MicrosoftSecretProtector>()
            .AddLogging()
            .BuildServiceProvider();
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.EnsureCreatedAsync();
        var protector = services.GetRequiredService<IMicrosoftSecretProtector>();
        db.MicrosoftIntegrationConfigurations.Add(new MicrosoftIntegrationConfiguration
        {
            Id = 1, TenantId = tenant, ClientId = client,
            ProtectedClientSecret = usableSecret ? protector.Protect("fixture") : "undecryptable"
        });
        await db.SaveChangesAsync();
        var options = new OpenIdConnectOptions();
        MicrosoftOidcConfiguration.Configure(options);
        new MicrosoftOidcNamedOptions(services.GetRequiredService<IServiceScopeFactory>()).Configure("MicrosoftLink", options);
        new OpenIdConnectPostConfigureOptions(services.GetRequiredService<IDataProtectionProvider>()).PostConfigure("MicrosoftLink", options);

        if (usableSecret)
        {
            Assert.Equal(client, options.ClientId);
            Assert.Equal($"https://login.microsoftonline.com/{tenant}/v2.0", options.Authority);
            Assert.IsType<ConfigurationManager<OpenIdConnectConfiguration>>(options.ConfigurationManager);
        }
        else
        {
            Assert.Equal("unconfigured", options.ClientId);
            Assert.IsType<StaticConfigurationManager<OpenIdConnectConfiguration>>(options.ConfigurationManager);
        }
    }

    [Fact]
    public async Task FreshChallengeWithoutUsableConfigurationDoesNotFetchMetadata()
    {
        using var services = CreateAuthenticationServices(options =>
            options.BackchannelHttpHandler = new UnexpectedBackchannel());
        using var scope = services.CreateScope();
        var context = CreateRequest(scope);

        await context.ChallengeAsync("MicrosoftLink");

        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
        Assert.Equal("/account/login?microsoftError=true", context.Response.Headers.Location.ToString());
    }

    [Fact]
    public async Task FreshConfiguredChallengeUsesQueryCallbackWithStateNonceAndPkce()
    {
        using var services = CreateAuthenticationServices(options =>
        {
            options.ClientId = "test-client";
            options.Configuration = new OpenIdConnectConfiguration
            {
                AuthorizationEndpoint = "https://issuer.example.com/authorize"
            };
        });
        using var scope = services.CreateScope();
        var context = CreateRequest(scope);

        await context.ChallengeAsync("MicrosoftLink");

        var redirect = new Uri(context.Response.Headers.Location.ToString());
        var query = QueryHelpers.ParseQuery(redirect.Query);
        Assert.Equal("https://issuer.example.com/authorize", redirect.GetLeftPart(UriPartial.Path));
        Assert.Equal("https://splitbill.example.com/account/microsoft/oauth-callback", query["redirect_uri"].ToString());
        // Query is the protocol default for code flow, so ASP.NET may omit it.
        Assert.False(query.TryGetValue("response_mode", out var mode) && mode != "query");
        Assert.Equal("S256", query["code_challenge_method"].ToString());
        foreach (var field in new[] { "state", "nonce", "code_challenge" })
            Assert.False(string.IsNullOrWhiteSpace(query[field]));
        Assert.Equal(2, context.Response.Headers.SetCookie.Count);
        Assert.All(context.Response.Headers.SetCookie, cookie =>
        {
            Assert.Contains("samesite=none", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task QueryCallbackRequiresStateAndCorrelationCookie(bool sendState, bool sendCookies, bool reachesCodeExchange)
    {
        var authorizationCodeReceived = false;
        using var services = CreateAuthenticationServices(options =>
        {
            options.ClientId = "test-client";
            options.Configuration = new OpenIdConnectConfiguration
            {
                AuthorizationEndpoint = "https://issuer.example.com/authorize"
            };
            options.BackchannelHttpHandler = new UnexpectedBackchannel();
            options.Events.OnAuthorizationCodeReceived = context =>
            {
                authorizationCodeReceived = true;
                context.Fail("The test stops before exchanging the code.");
                return Task.CompletedTask;
            };
        });
        using var startScope = services.CreateScope();
        var start = CreateRequest(startScope);
        await start.ChallengeAsync("MicrosoftLink");
        var state = QueryHelpers.ParseQuery(new Uri(start.Response.Headers.Location.ToString()).Query)["state"].ToString();

        using var callbackScope = services.CreateScope();
        var callback = CreateRequest(callbackScope);
        callback.Request.Method = HttpMethods.Get;
        callback.Request.Path = "/account/microsoft/oauth-callback";
        callback.Request.QueryString = QueryString.Create("code", "test-code");
        if (sendState)
            callback.Request.QueryString = callback.Request.QueryString.Add("state", state);
        if (sendCookies)
            callback.Request.Headers.Cookie = string.Join("; ", start.Response.Headers.SetCookie.Select(cookie =>
                cookie!.Split(';', 2)[0]));
        var handlers = callback.RequestServices.GetRequiredService<IAuthenticationHandlerProvider>();
        var handler = Assert.IsAssignableFrom<IAuthenticationRequestHandler>(await handlers.GetHandlerAsync(callback, "MicrosoftLink"));

        Assert.True(await handler.HandleRequestAsync());
        Assert.Equal(reachesCodeExchange, authorizationCodeReceived);
        Assert.Equal("/account/login?microsoftError=true", callback.Response.Headers.Location.ToString());
        Assert.Equal("no-store", callback.Response.Headers.CacheControl.ToString());
        Assert.Equal("no-referrer", callback.Response.Headers["Referrer-Policy"].ToString());
        Assert.DoesNotContain(callback.Response.Headers.SetCookie, cookie => cookie!.StartsWith("MicrosoftLinkCookie=", StringComparison.Ordinal));
    }

    private static ServiceProvider CreateAuthenticationServices(Action<OpenIdConnectOptions> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IDataProtectionProvider, EphemeralDataProtectionProvider>();
        services.AddAuthentication().AddCookie("MicrosoftLinkCookie")
            .AddOpenIdConnect("MicrosoftLink", options =>
            {
                MicrosoftOidcConfiguration.Configure(options);
                configure(options);
            });
        return services.BuildServiceProvider();
    }

    private static DefaultHttpContext CreateRequest(IServiceScope scope)
    {
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("splitbill.example.com");
        context.Request.Path = "/account/microsoft-signin/start";
        return context;
    }

    private sealed class UnexpectedBackchannel : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("An unavailable sign-in must not contact OIDC discovery.");
    }

    [Fact]
    public void UsesValidatedCodeFlowWithoutSavingTokens()
    {
        var options = new OpenIdConnectOptions(); MicrosoftOidcConfiguration.Configure(options);
        Assert.Equal("code", options.ResponseType); Assert.True(options.UsePkce);
        Assert.Equal(OpenIdConnectResponseMode.Query, options.ResponseMode);
        Assert.True(options.ProtocolValidator.RequireNonce); Assert.True(options.RequireHttpsMetadata);
        Assert.False(options.SaveTokens); Assert.False(options.MapInboundClaims);
        Assert.Equal("/account/microsoft/oauth-callback", options.CallbackPath);
        Assert.Equal(new[] { "email", "openid", "profile" }, options.Scope.OrderBy(x => x));
    }
    [Theory]
    [InlineData("signature")]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("expiry")]
    public void TokenValidationRejectsInvalidIdentityTokens(string defect)
    {
        var options = new OpenIdConnectOptions(); MicrosoftOidcConfiguration.Configure(options);
        var key = new SymmetricSecurityKey(new byte[64]);
        var badKeyBytes = new byte[64]; badKeyBytes[0] = 1;
        var parameters = options.TokenValidationParameters.Clone();
        parameters.ValidIssuer = "https://issuer.example.com"; parameters.ValidAudience = "client";
        parameters.IssuerSigningKey = key; parameters.ClockSkew = TimeSpan.Zero;
        var token = new JwtSecurityToken(defect == "issuer" ? "https://other.example.com" : parameters.ValidIssuer,
            defect == "audience" ? "other-client" : "client", null, DateTime.UtcNow.AddHours(-2),
            defect == "expiry" ? DateTime.UtcNow.AddHours(-1) : DateTime.UtcNow.AddMinutes(5),
            new SigningCredentials(defect == "signature" ? new SymmetricSecurityKey(badKeyBytes) : key, SecurityAlgorithms.HmacSha256));
        var handler = new JwtSecurityTokenHandler();
        Assert.ThrowsAny<SecurityTokenException>(() => handler.ValidateToken(handler.WriteToken(token), parameters, out _));
    }
}
