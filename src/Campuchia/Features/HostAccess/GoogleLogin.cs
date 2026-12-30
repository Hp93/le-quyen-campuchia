using Google.Apis.Auth;

namespace Campuchia;

public class GoogleLogin(GoogleSettings settings)
{
    public string? ClientId => settings.ClientId;

    public bool Configured => !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(settings.AllowedEmail);


    public virtual Task<GoogleJsonWebSignature.Payload> Verify(string credential) =>
        GoogleJsonWebSignature.ValidateAsync(credential,
            new GoogleJsonWebSignature.ValidationSettings { Audience = [ClientId!] });

    public virtual bool Allows(string email) =>
        Configured && string.Equals(email, settings.AllowedEmail, StringComparison.OrdinalIgnoreCase);

    public bool CanSignIn(GoogleJsonWebSignature.Payload identity)
    {
        if (string.IsNullOrWhiteSpace(identity.Subject) || string.IsNullOrWhiteSpace(identity.Email) || !identity.EmailVerified)
            return false;

        // Google controls Gmail and hosted Workspace addresses. Other mailboxes can change owners independently.
        var hostedByGoogle = identity.Email.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrWhiteSpace(identity.HostedDomain);

        return hostedByGoogle && Allows(identity.Email);
    }
}
