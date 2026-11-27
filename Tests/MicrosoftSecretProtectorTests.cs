using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Splitbill.Data;
using Splitbill.Models;
using Splitbill.Services;
using Splitbill.ViewModels;

namespace Splitbill.Tests;

public sealed class MicrosoftSecretProtectorTests
{
    [Fact]
    public async Task SavingCredentialsRefreshesCachedSignInOptionsWithoutRestart()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var registrations = new ServiceCollection();
        registrations.AddLogging();
        registrations.AddHttpContextAccessor();
        registrations.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(connection));
        registrations.AddSingleton<IDataProtectionProvider, EphemeralDataProtectionProvider>();
        registrations.AddSingleton<IMicrosoftSecretProtector, MicrosoftSecretProtector>();
        registrations.AddSingleton<IMicrosoftGraphIdentityService, StubMicrosoftGraphIdentityService>();
        registrations.AddScoped<IMicrosoftIntegrationService, MicrosoftIntegrationService>();
        registrations.AddAuthentication().AddOpenIdConnect(MicrosoftOidcConfiguration.Scheme, MicrosoftOidcConfiguration.Configure);
        registrations.AddSingleton<IConfigureOptions<OpenIdConnectOptions>, MicrosoftOidcNamedOptions>();
        using var services = registrations.BuildServiceProvider();
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.EnsureCreatedAsync();
        db.MicrosoftIntegrationConfigurations.Add(new MicrosoftIntegrationConfiguration { Id = 1 });
        db.MicrosoftLoginConfigurations.Add(new MicrosoftLoginConfiguration { Id = 1 });
        await db.SaveChangesAsync();
        var options = services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>();
        var integration = scope.ServiceProvider.GetRequiredService<IMicrosoftIntegrationService>();

        Assert.Equal("unconfigured", options.Get(MicrosoftOidcConfiguration.Scheme).ClientId);
        var model = new MicrosoftIntegrationSaveViewModel
        {
            TenantId = Guid.NewGuid().ToString(),
            ClientId = Guid.NewGuid().ToString(),
            ClientSecret = "fixture-first-secret",
            MicrosoftLoginEnabled = true
        };
        await integration.SaveAsync(model, null);
        var active = options.Get(MicrosoftOidcConfiguration.Scheme);
        Assert.Equal(model.ClientId, active.ClientId);
        Assert.Equal("fixture-first-secret", active.ClientSecret);
        Assert.Null(active.Configuration);

        model.ClientSecret = "fixture-rotated-secret";
        await integration.SaveAsync(model, null);
        Assert.Equal("fixture-rotated-secret", options.Get(MicrosoftOidcConfiguration.Scheme).ClientSecret);
    }

    [Fact]
    public void DedicatedPurposeRoundTripsAndRejectsOtherPurpose()
    {
        var provider = new EphemeralDataProtectionProvider();
        var protector = new MicrosoftSecretProtector(provider);
        var ciphertext = protector.Protect("secret-value");
        Assert.NotEqual("secret-value", ciphertext);
        Assert.Equal("secret-value", protector.Unprotect(ciphertext));
        var other = provider.CreateProtector("other-purpose").Protect("secret-value");
        Assert.Throws<InvalidOperationException>(() => protector.Unprotect(other));
    }

    [Fact]
    public async Task LegacySharePointCredentialMigratesOnceAndEnablesSharedMode()
    {
        var provider = new EphemeralDataProtectionProvider();
        var legacyProtector = new SharePointSecretProtector(provider);
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new ApplicationDbContext(options);
        db.MicrosoftIntegrationConfigurations.Add(new MicrosoftIntegrationConfiguration());
        db.MicrosoftLoginConfigurations.Add(new MicrosoftLoginConfiguration());
        db.SharePointConfigurations.Add(new SharePointConfiguration
        {
            Id = 1, TenantId = Guid.NewGuid().ToString(), ClientId = Guid.NewGuid().ToString(),
            ProtectedClientSecret = legacyProtector.Protect("legacy-secret")
        });
        await db.SaveChangesAsync();

        var service = new MicrosoftIntegrationService(
            db, new MicrosoftSecretProtector(provider),
            new StubMicrosoftGraphIdentityService(),
            new HttpContextAccessor(), provider, NullLogger<MicrosoftIntegrationService>.Instance,
            new OptionsCache<OpenIdConnectOptions>());
        var result = await service.MigrateLegacySharePointAsync();

        Assert.True(result.Succeeded);
        var shared = await db.MicrosoftIntegrationConfigurations.SingleAsync();
        var sharePoint = await db.SharePointConfigurations.SingleAsync();
        Assert.Equal("legacy-secret", new MicrosoftSecretProtector(provider).Unprotect(shared.ProtectedClientSecret));
        Assert.True(sharePoint.UseSharedMicrosoftCredentials);
        Assert.True(shared.LegacyMigrationCompleted);
    }

    private sealed class StubMicrosoftGraphIdentityService : IMicrosoftGraphIdentityService
    {
        public Task<MicrosoftConnectionResult> TestCredentialsAsync(string tenantId, string clientId, string clientSecret, CancellationToken cancellationToken = default) =>
            Task.FromResult(new MicrosoftConnectionResult(true, null));

        public Task<MicrosoftGraphUser?> GetUserAsync(string accessToken, CancellationToken cancellationToken = default) =>
            Task.FromResult<MicrosoftGraphUser?>(null);
    }
}
