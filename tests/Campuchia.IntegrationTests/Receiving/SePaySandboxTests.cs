using System.Diagnostics;
using System.Text.RegularExpressions;
using static Campuchia.IntegrationTests.ReceivingTests;

namespace Campuchia.IntegrationTests;

public sealed class SePaySandboxTests
{
    [SePaySandboxFact]
    public async Task ReceivesARealSignedSandboxSimulation()
    {
        var webhook = RequiredGuid("CAMP_SP_SANDBOX_WEBHOOK_XID");

        var account = RequiredGuid("CAMP_SP_SANDBOX_ACCOUNT_XID");

        var number = Required("CAMP_SP_SANDBOX_ACCOUNT_NUMBER");

        var holder = Required("CAMP_SP_SANDBOX_BENEFICIARY");

        var token = Required("CAMP_SP_SANDBOX_API_TOKEN");

        var secret = Required("CAMP_SP_SANDBOX_WEBHOOK_SECRET");

        var executable = FindCli();

        await using var host = new TestHost { Sandbox = true };

        await host.InitializeAsync();

        using var owner = await Owner(host);

        var endpoint = new Uri(host.Address, Webhook).AbsoluteUri;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(105));

        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var listener = Start(executable,
            ["webhook", "listen", "--webhook", webhook, "--forward", endpoint, "--env", "sandbox"],
            line =>
            {
                if (line.Contains("Listening for sandbox events", StringComparison.OrdinalIgnoreCase))
                    ready.TrySetResult();
            });

        try
        {
            var listening = await Task.WhenAny(ready.Task, listener.WaitForExitAsync(timeout.Token))
                .WaitAsync(TimeSpan.FromSeconds(20), timeout.Token);

            Assert.True(listening == ready.Task && !listener.HasExited,
                "SePay CLI listener did not start. Verify the CLI login, sandbox profile, and webhook xid.");

            var revision = await Configure(owner, number, holder, token, secret);

            Assert.Equal("passed", State(await Post(owner, "/checks/recipient", Input(revision)), "recipient"));

            var pending = await Post(owner, "/checks/sepay", Input(revision));

            Assert.Equal("passed", State(pending, "api"));

            Assert.Equal("pending", State(pending, "webhook"));

            var attempt = (string)pending["webhook"]!["attemptId"]!;

            var code = (string)pending["webhook"]!["code"]!;

            Assert.Matches(new Regex("^CPC[A-Z0-9]{4}000[A-Z0-9]{2}$"), code);

            using var simulation = Start(executable, ["sandbox", "simulate", "payment_in", "--bank-account",
                account, "--amount", "1000", "--override", "content=" + code, "--env", "sandbox"]);

            try
            {
                await simulation.WaitForExitAsync(timeout.Token).WaitAsync(TimeSpan.FromSeconds(20), timeout.Token);

                Assert.True(simulation.ExitCode == 0, $"SePay CLI simulation exited with code {simulation.ExitCode}.");
            }
            finally
            {
                await Stop(simulation);
            }

            var until = Stopwatch.StartNew();

            while (until.Elapsed < TimeSpan.FromSeconds(60) && !listener.HasExited)
            {
                var current = await Settings(owner);

                Assert.Equal(attempt, (string?)current["webhook"]!["attemptId"]);

                if (State(current, "webhook") == "passed")
                {
                    Assert.True((bool)current["verified"]!);

                    await VerifyStoredResult(host, attempt);

                    return;
                }

                await Task.Delay(TimeSpan.FromSeconds(1), timeout.Token);
            }

            Assert.Fail("Campuchia did not verify the signed SePay sandbox probe within 60 seconds.");
        }
        finally
        {
            await Stop(listener);
        }
    }


    private static async Task VerifyStoredResult(TestHost host, string attempt)
    {
        using var reopened = await Owner(host);

        var saved = await Settings(reopened);

        Assert.Equal(attempt, (string?)saved["webhook"]!["attemptId"]);

        Assert.Equal("passed", State(saved, "webhook"));

        using var db = host.OpenDatabase();

        using var query = db.CreateCommand();

        query.CommandText = "SELECT count(*) FROM WebhookProbes WHERE AttemptId=$attempt AND SePayId IS NOT NULL";

        query.Parameters.AddWithValue("$attempt", attempt);

        Assert.Equal(1L, await query.ExecuteScalarAsync());

        query.CommandText = "SELECT (SELECT count(*) FROM Events) + (SELECT count(*) FROM PaymentEntries) + (SELECT count(*) FROM MemberDues)";

        Assert.Equal(0L, await query.ExecuteScalarAsync());
    }

    private static string Required(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
        ? value : throw new InvalidOperationException($"Set {name} for the opt-in sandbox test.");

    private static string RequiredGuid(string name) => Guid.TryParseExact(Required(name), "D", out var value)
        ? value.ToString("D") : throw new InvalidOperationException($"{name} must be a SePay xid.");

    private static string FindCli()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "sepay.exe", "sepay.cmd" } : ["sepay"];

        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator,
            StringSplitOptions.RemoveEmptyEntries);

        return paths.SelectMany(directory => names.Select(name => System.IO.Path.Combine(directory.Trim('"'), name)))
            .FirstOrDefault(File.Exists) ?? throw new InvalidOperationException("Install the official SePay CLI and put it on PATH.");
    }

    private static Process Start(string executable, string[] args, Action<string>? output = null)
    {
        var commandShim = OperatingSystem.IsWindows() && executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);

        var info = new ProcessStartInfo
        {
            FileName = commandShim ? "powershell.exe" : executable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        info.Environment["SEPAY_LANG"] = "en";

        foreach (var key in info.Environment.Keys.Where(key => key.StartsWith("CAMP_SP_SANDBOX_", StringComparison.Ordinal)).ToArray())
            info.Environment.Remove(key);

        if (commandShim)
        {
            foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand" })
                info.ArgumentList.Add(argument);

            var script = "& " + string.Join(" ", new[] { executable }.Concat(args).Select(arg => "'" + arg.Replace("'", "''") + "'"))
                + "\nexit $LASTEXITCODE";

            info.ArgumentList.Add(Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)));
        }
        else
        {
            foreach (var argument in args)
                info.ArgumentList.Add(argument);
        }

        var process = new Process { StartInfo = info };

        process.OutputDataReceived += (_, e) => { if (e.Data is { } line) output?.Invoke(line); };

        process.ErrorDataReceived += (_, e) => { if (e.Data is { } line) output?.Invoke(line); };

        process.Start();

        process.BeginOutputReadLine();

        process.BeginErrorReadLine();

        return process;
    }

    private static async Task Stop(Process process)
    {
        if (process.HasExited)
            return;

        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
            return;
        }

        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }
}

public sealed class SePaySandboxFactAttribute : FactAttribute
{
    public SePaySandboxFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("CAMP_SP_SANDBOX_RUN") != "1")
            Skip = "Opt in with CAMP_SP_SANDBOX_RUN=1 on a machine configured for SePay Test mode.";
    }
}
