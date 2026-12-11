using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using AuctionKings.IntegrationTests.Infrastructure;
using Microsoft.IdentityModel.Tokens;

namespace AuctionKings.IntegrationTests.Api;

/// <summary>
/// Issue #237: where the local HS256 scheme is off (staging, production) a token signed with the shared secret
/// is worthless. The host here has no <c>Jwt</c> secret at all, so there is nothing to sign with or to leak.
/// </summary>
[Collection("AuthApi")]
public sealed class LocalSchemeDisabledTests(AuthApiFactory factory)
{
    private static readonly Guid UserId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private HttpClient ClientWithoutLocalScheme(string? bearer)
    {
        var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Jwt:Enabled", "false");
            builder.UseSetting("Jwt:Secret", "");
            builder.UseSetting("Jwt:Issuer", "");
            builder.UseSetting("Jwt:Audience", "");
        });
        var client = host.CreateClient();
        if (bearer is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return client;
    }

    private static string SignedWith(string secret, string issuer, string audience, string role) =>
        new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer,
            audience,
            [new Claim(JwtRegisteredClaimNames.Sub, UserId.ToString()), new Claim(ClaimTypes.Role, role)],
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)), SecurityAlgorithms.HmacSha256)));

    [Fact]
    public async Task A_token_signed_with_the_old_shared_secret_is_rejected_when_the_local_scheme_is_off()
    {
        // Exactly what someone who read Jwt__Secret from Secrets Manager could build.
        var forged = factory.CreateToken(UserId, "Admin");
        using var client = ClientWithoutLocalScheme(forged);

        var response = await client.PostAsync($"api/v1/auctions/{Guid.NewGuid()}/close", content: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_token_that_claims_the_Cognito_issuer_is_rejected_too()
    {
        var cognitoIssuer = $"https://cognito-idp.{MotoCognito.Region}.amazonaws.com/{factory.Cognito.UserPoolId}";
        var forged = SignedWith(AuthApiFactory.TestJwtSecret, cognitoIssuer, "anything", "Admin");
        using var client = ClientWithoutLocalScheme(forged);

        var response = await client.PostAsync($"api/v1/auctions/{Guid.NewGuid()}/close", content: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_real_Cognito_access_token_still_works_when_the_local_scheme_is_off()
    {
        var email = $"local-off-{Guid.NewGuid():N}@example.com";
        var sub = await factory.Cognito.CreateUserAsync(email, "Correct-horse-42", "Bidder");
        var (accessToken, _) = await factory.Cognito.SignInAsync(email, "Correct-horse-42");
        using var client = ClientWithoutLocalScheme(accessToken);

        var own = await client.GetAsync($"api/v1/users/{sub}/bids");
        var admin = await client.PostAsync($"api/v1/auctions/{Guid.NewGuid()}/close", content: null);

        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, admin.StatusCode);
    }
}
