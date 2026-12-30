using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace Campuchia;

public sealed class ReceivingKeys(ReceivingKeyProtection protection)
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
            provider ??= protection.CreateProvider();

            return provider.CreateProtector("SePay credentials", owner.ToString(System.Globalization.CultureInfo.InvariantCulture),
                mode, purpose);
        }
    }
}
