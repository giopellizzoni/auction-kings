using AuctionKings.API.Auth;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace AuctionKings.UnitTests.API.Auth;

public sealed class JwtOptionsValidatorTests
{
    // The key that was committed to appsettings.Development.json before #104.
    private const string CommittedPlaceholder = "dev-only-secret-key-at-least-32-chars!!";

    private readonly JwtOptionsValidator _validator = ValidatorFor(Environments.Development);

    private static JwtOptionsValidator ValidatorFor(string environmentName)
    {
        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns(environmentName);
        return new JwtOptionsValidator(environment);
    }

    private static JwtOptions Options(
        string secret = "0123456789abcdef0123456789abcdef",
        string issuer = "auction-kings-dev",
        string audience = "auction-kings-dev",
        bool enabled = true
    ) => new()
    {
        Enabled = enabled,
        Secret = secret,
        Issuer = issuer,
        Audience = audience,
    };

    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    [InlineData("Production")]
    public void Disabled_local_scheme_needs_no_secret_issuer_or_audience_anywhere(string environmentName)
    {
        // Issue #237: with the local scheme off there is no signing key to protect, so none is required.
        var result = ValidatorFor(environmentName).Validate(null, new JwtOptions());

        Assert.True(result.Succeeded);
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    [InlineData("")]
    public void Enabled_local_scheme_fails_startup_outside_Development(string environmentName)
    {
        // Anyone who can read the signing secret could mint an Admin token with it.
        var result = ValidatorFor(environmentName).Validate(null, Options());

        Assert.True(result.Failed);
        Assert.Contains("only in Development", result.FailureMessage);
    }

    [Fact]
    public void Enabled_local_scheme_is_accepted_in_Development()
    {
        Assert.True(ValidatorFor(Environments.Development).Validate(null, Options()).Succeeded);
    }

    [Fact]
    public void Local_scheme_is_off_by_default()
    {
        Assert.False(new JwtOptions().Enabled);
    }

    [Fact]
    public void Validate_ShouldSucceed_ForGeneratedLengthSecret()
    {
        var result = _validator.Validate(null, Options(secret: new string('a', 64)));

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Validate_ShouldSucceed_ForSecretAtExactMinimumLength()
    {
        var result = _validator.Validate(null, Options(secret: new string('a', JwtOptionsValidator.MinimumSecretBytes)));

        Assert.True(result.Succeeded);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_ShouldFail_WhenSecretIsMissing_AndPointToSetupScript(string secret)
    {
        var result = _validator.Validate(null, Options(secret: secret));

        Assert.True(result.Failed);
        Assert.Contains("setup-local-env.sh", result.FailureMessage);
    }

    [Fact]
    public void Validate_ShouldFail_WhenSecretIsShorterThanHs256Minimum()
    {
        var result = _validator.Validate(null, Options(secret: new string('a', JwtOptionsValidator.MinimumSecretBytes - 1)));

        Assert.True(result.Failed);
        Assert.Contains("256 bits", result.FailureMessage);
    }

    [Fact]
    public void Validate_ShouldMeasureBytesNotCharacters()
    {
        // 16 two-byte characters = 32 bytes: long enough. 15 of them = 30 bytes: too short.
        Assert.True(_validator.Validate(null, Options(secret: new string('é', 16))).Succeeded);
        Assert.True(_validator.Validate(null, Options(secret: new string('é', 15))).Failed);
    }

    [Theory]
    [InlineData(CommittedPlaceholder)]
    [InlineData("DEV-ONLY-SECRET-KEY-AT-LEAST-32-CHARS!!")]
    [InlineData("  " + CommittedPlaceholder + "  ")]
    public void Validate_ShouldFail_ForTheCommittedPlaceholder_InAnyCasing(string secret)
    {
        var result = _validator.Validate(null, Options(secret: secret));

        Assert.True(result.Failed);
        Assert.Contains("committed to source control", result.FailureMessage);
    }

    [Fact]
    public void Validate_ShouldFail_WhenIssuerOrAudienceMissing()
    {
        var result = _validator.Validate(null, Options(issuer: "", audience: " "));

        Assert.True(result.Failed);
        Assert.Equal(2, result.Failures!.Count());
    }

    [Fact]
    public void Validate_ShouldReportEveryProblemAtOnce()
    {
        var result = _validator.Validate(null, new JwtOptions { Enabled = true });

        Assert.True(result.Failed);
        Assert.Equal(3, result.Failures!.Count());
    }

    [Fact]
    public void DevelopmentSettings_ShouldNotContainSigningSecret()
    {
        // Regression for #104: the secret must never be committed again.
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.Development.json");
        var apiAssemblyDir = Path.GetDirectoryName(typeof(JwtOptions).Assembly.Location)!;
        var candidates = new[] { path, Path.Combine(apiAssemblyDir, "appsettings.Development.json") };

        var file = candidates.FirstOrDefault(File.Exists);
        Assert.NotNull(file);

        var json = File.ReadAllText(file);
        Assert.DoesNotContain(CommittedPlaceholder, json, StringComparison.OrdinalIgnoreCase);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.False(doc.RootElement.TryGetProperty("Jwt", out var jwt) && jwt.TryGetProperty("Secret", out _));
    }

    private static string ApiSettingsFile(string fileName)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "services", "AuctionKings.API", fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"{fileName} of the API project was not found above {AppContext.BaseDirectory}.");
    }

    [Fact]
    public void DevelopmentSettings_ShouldEnableTheLocalScheme_AndTheBaseSettingsShouldNot()
    {
        // Development needs it for /dev/token; every other environment must opt out by default. Read the API's own
        // files from the source tree: the test output folder also receives the worker's appsettings.*.json, and which
        // project's copy wins depends on the platform.
        using var development = System.Text.Json.JsonDocument.Parse(File.ReadAllText(ApiSettingsFile("appsettings.Development.json")));
        using var baseline = System.Text.Json.JsonDocument.Parse(File.ReadAllText(ApiSettingsFile("appsettings.json")));

        Assert.True(development.RootElement.GetProperty("Jwt").GetProperty("Enabled").GetBoolean());
        Assert.False(baseline.RootElement.TryGetProperty("Jwt", out var jwt)
            && jwt.TryGetProperty("Enabled", out var enabled)
            && enabled.GetBoolean());
    }
}
