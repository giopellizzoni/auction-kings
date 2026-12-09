using AuctionKings.API.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;

namespace AuctionKings.UnitTests.API.Auth;

/// <summary>Which bearer schemes exist for each combination of settings (issue #237).</summary>
public sealed class AuthenticationSetupTests
{
    private static readonly CognitoOptions CognitoOn = new()
    {
        Region = "us-east-1",
        UserPoolId = "us-east-1_pool",
        ClientIds = ["client-a"],
    };

    private static readonly JwtOptions LocalOn = new()
    {
        Enabled = true,
        Secret = new string('s', 64),
        Issuer = "auction-kings-tests",
        Audience = "auction-kings-tests",
    };

    private static async Task<string[]> SchemeNamesAsync(JwtOptions jwt, CognitoOptions cognito)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuctionKingsAuthentication(jwt, cognito);
        await using var provider = services.BuildServiceProvider();

        var schemes = await provider.GetRequiredService<IAuthenticationSchemeProvider>().GetAllSchemesAsync();
        return schemes.Select(s => s.Name).Order().ToArray();
    }

    [Fact]
    public async Task Staging_style_settings_register_only_Cognito_and_no_signing_key_scheme()
    {
        var names = await SchemeNamesAsync(new JwtOptions(), CognitoOn);

        Assert.DoesNotContain(AuthenticationSetup.LocalScheme, names);
        Assert.Contains(AuthenticationSetup.CognitoScheme, names);
    }

    [Fact]
    public async Task Local_scheme_is_registered_only_when_enabled()
    {
        var withLocal = await SchemeNamesAsync(LocalOn, CognitoOn);
        var localOnly = await SchemeNamesAsync(LocalOn, new CognitoOptions());

        Assert.Contains(AuthenticationSetup.LocalScheme, withLocal);
        Assert.Contains(AuthenticationSetup.CognitoScheme, withLocal);
        Assert.Contains(AuthenticationSetup.LocalScheme, localOnly);
        Assert.DoesNotContain(AuthenticationSetup.CognitoScheme, localOnly);
    }

    [Fact]
    public void Startup_fails_when_no_scheme_could_authenticate_anyone()
    {
        var services = new ServiceCollection();

        var failure = Assert.Throws<InvalidOperationException>(() =>
            services.AddAuctionKingsAuthentication(new JwtOptions(), new CognitoOptions()));

        Assert.Contains("Jwt:Enabled", failure.Message);
        Assert.Contains("Cognito", failure.Message);
    }
}
