using System.Globalization;

namespace Campuchia;

internal sealed class ReconciliationOptions
{
    public TimeSpan Interval { get; }
    public int LookbackHours { get; }


    public ReconciliationOptions(IConfiguration configuration)
    {
        var interval = configuration["SePay:ReconciliationIntervalMinutes"];

        var minutes = interval is null ? 480 : int.TryParse(interval, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            && parsed is > 0 and <= (int)(uint.MaxValue / 60_000) ? parsed : throw new InvalidOperationException("Invalid SePay reconciliation interval.");

        Interval = TimeSpan.FromMinutes(minutes);

        var lookback = configuration["SePay:ReconciliationLookbackHours"];

        LookbackHours = lookback is null ? 48 : int.TryParse(lookback, NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            && hours is > 0 and <= 876000 ? hours : throw new InvalidOperationException("Invalid SePay reconciliation lookback.");
    }
}
