namespace AuctionKings.API.Auth;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    /// <summary>
    /// Turns on the local HS256 scheme: tokens signed with <see cref="Secret"/>, minted by <c>/dev/token</c> and by
    /// tests. Off by default and refused outside Development (<see cref="JwtOptionsValidator"/>): whoever can read the
    /// secret could otherwise sign a token for any user and role, <c>Admin</c> included. While it is off, no secret,
    /// issuer or audience is needed and Cognito is the only way in.
    /// </summary>
    public bool Enabled { get; init; }

    public string Secret { get; init; } = string.Empty;
    public string Issuer { get; init; } = string.Empty;
    public string Audience { get; init; } = string.Empty;
    public int ExpiresInMinutes { get; init; } = 60;
}
