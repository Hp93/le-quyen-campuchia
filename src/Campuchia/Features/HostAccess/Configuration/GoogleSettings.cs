namespace Campuchia;

public sealed class GoogleSettings(IConfiguration configuration)
{
    public string? ClientId => configuration["Google:ClientId"]?.Trim();

    public string? AllowedEmail => configuration["Google:AllowedEmail"]?.Trim();
}
