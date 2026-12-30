using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;

namespace Campuchia;

public sealed class ReceivingKeyProtection(IConfiguration configuration, IWebHostEnvironment hosting)
{
    internal IDataProtectionProvider CreateProvider()
    {
        try
        {
            var data = AppConfiguration.DataDirectory(configuration, hosting);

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
                    var password = configuration["SePay:KeyCertificatePassword"];

                    var certificate = X509CertificateLoader.LoadPkcs12FromFile(certificatePath, password);

                    options.ProtectKeysWithCertificate(certificate);

                    var previous = configuration.GetSection("SePay:PreviousKeyCertificates").Get<string[]>() ?? [];

                    options.UnprotectKeysWithAnyCertificate([certificate, .. previous.Select(file =>
                        X509CertificateLoader.LoadPkcs12FromFile(file, password))]);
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
