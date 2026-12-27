using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace Campuchia;

public sealed class ReceivingKeys(IConfiguration configuration, IWebHostEnvironment hosting)
{
    private IDataProtectionProvider? provider;


    public byte[] Protect(long owner, string mode, string purpose, string value) =>
        Protector(owner, mode, purpose).Protect(Encoding.UTF8.GetBytes(value));

    public string? Open(long owner, string mode, string purpose, byte[]? value) =>
        value is null ? null : Encoding.UTF8.GetString(Protector(owner, mode, purpose).Unprotect(value));

    public string? TryOpen(long owner, string mode, string purpose, byte[]? value)
    {
        try
        {
            return Open(owner, mode, purpose, value);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public bool IsReadable(long owner, string mode, string purpose, byte[]? value) =>
        TryOpen(owner, mode, purpose, value) is not null;


    private IDataProtector Protector(long owner, string mode, string purpose)
    {
        lock (this)
        {
            provider ??= CreateProvider();

            return provider.CreateProtector("SePay credentials", owner.ToString(System.Globalization.CultureInfo.InvariantCulture),
                mode, purpose);
        }
    }

    private IDataProtectionProvider CreateProvider()
    {
        try
        {
            var data = configuration["DataDirectory"] ?? Path.Combine(hosting.ContentRootPath, "App_Data");

            var path = configuration["SePay:KeyDirectory"] ?? Path.Combine(data, "receiving-keys");

            var certificatePath = configuration["SePay:KeyCertificate"];

            var development = hosting.IsDevelopment() || hosting.IsEnvironment("Testing");

            if (string.IsNullOrEmpty(certificatePath) && !development)
                throw new CryptographicException("Receiving key protection is unavailable.");

            return DataProtectionProvider.Create(new DirectoryInfo(path), options =>
            {
                options.SetApplicationName("Campuchia.Receiving." + hosting.EnvironmentName);

                if (!string.IsNullOrEmpty(certificatePath))
                {
                    var certificate = X509CertificateLoader.LoadPkcs12FromFile(certificatePath,
                        configuration["SePay:KeyCertificatePassword"]);

                    options.ProtectKeysWithCertificate(certificate);

                    var previous = configuration.GetSection("SePay:PreviousKeyCertificates").Get<string[]>() ?? [];

                    options.UnprotectKeysWithAnyCertificate([certificate, .. previous.Select(file =>
                        X509CertificateLoader.LoadPkcs12FromFile(file, configuration["SePay:KeyCertificatePassword"]))]);
                }
                else if (OperatingSystem.IsWindows())
                {
                    options.ProtectKeysWithDpapi();
                }
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            throw new CryptographicException("Receiving key protection is unavailable.");
        }
    }
}
