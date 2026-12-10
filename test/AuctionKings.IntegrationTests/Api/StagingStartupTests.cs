using System.Net;
using System.Net.Http.Json;
using AuctionKings.API.Controllers;
using AuctionKings.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AuctionKings.IntegrationTests.Api;

/// <summary>
/// Issue #244: a deployed environment configures Cognito only, with no <c>Jwt</c> section at all, and the API
/// must still start.
/// </summary>
[Collection("AuthApi")]
public sealed class StagingStartupTests(AuthApiFactory containers)
{
    [Fact]
    public async Task The_API_starts_in_Staging_without_a_Jwt_section_and_keeps_dev_token_off()
    {
        // Not the shared factory: it sets Jwt:*, and this host must have none of it.
        await using var staging = new WebApplicationFactory<AuctionsController>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Staging");
            builder.UseSetting("ConnectionStrings:DefaultConnection", containers.PostgresConnectionString);
            builder.UseSetting("ConnectionStrings:Redis", containers.RedisConnectionString);
            builder.UseSetting("Cognito:Region", "us-east-1");
            builder.UseSetting("Cognito:UserPoolId", "us-east-1_example");
            builder.UseSetting("Cognito:ClientIds:0", "example-client-id");
        });
        using var client = staging.CreateClient();

        var response = await client.PostAsJsonAsync("/dev/token", new { UserId = Guid.NewGuid(), Role = "Admin" });

        Assert.False(staging.Services.GetRequiredService<IConfiguration>().GetSection("Jwt").Exists());
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
