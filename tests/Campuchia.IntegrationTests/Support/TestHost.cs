using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Google.Apis.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Campuchia.IntegrationTests;

public sealed class TestHost : IAsyncLifetime
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("CampuchiaTests-");
    private readonly X509Certificate2 certificate = CreateCertificate();
    private readonly TestSettlementReader settlements = new();
    private readonly JournalClock journalClock = new();
    private readonly ReceivingTests.BankHandler testBank = new();
    private WebApplication app = null!;

    internal HttpMessageHandler? SePayHandler { get; init; }

    internal string? SePayPublicOrigin { get; init; }

    internal bool Sandbox { get; init; }

    internal TimeProvider? ReceivingClock { get; init; }
    internal string? ReconciliationIntervalMinutes { get; init; }

    internal ILogger<Receiving>? ReceivingLogger { get; init; }

    internal LogLevel? FileLogMinimumLevel { get; init; }

    internal string LogDirectory => Path.Combine(directory.FullName, "logs");

    internal Uri Address => new UriBuilder(app.Urls.Single()) { Host = Sandbox ? "localhost" : "127.0.0.1" }.Uri;

    public string? AllowedEmail
    {
        get => app.Configuration["Google:AllowedEmail"];
        set => app.Configuration["Google:AllowedEmail"] = value;
    }


    public static async Task Main(string[] args)
    {
        if (args is not ["--serve-drafts"] and not ["--serve-qr"])
            throw new ArgumentException("Use dotnet test or pass --serve-drafts or --serve-qr for Playwright.");

        var host = new TestHost();

        try
        {
            await host.Start(50679);

            await host.app.WaitForShutdownAsync();
        }
        finally
        {
            await host.DisposeAsync();
        }
    }

    public Task InitializeAsync() => Start(0);

    public HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = Sandbox ? null : (_, presented, _, _) => certificate.Equals(presented)
        };

        return new HttpClient(handler) { BaseAddress = Address };
    }

    public async Task DisposeAsync()
    {
        if (app is not null)
        {
            await app.StopAsync();

            using var connection = app.Services.GetRequiredService<Database>().Open();

            SqliteConnection.ClearPool(connection);

            await app.DisposeAsync();
        }

        certificate.Dispose();

        testBank.Dispose();

        directory.Delete(recursive: true);
    }

    internal SqliteConnection OpenDatabase() => app.Services.GetRequiredService<Database>().Open();

    internal void SetSettlement(long eventId, SettlementFacts facts) => settlements.ByEvent[eventId] = facts;

    internal void SetJournalTimes(params DateTimeOffset[] times) => journalClock.Set(times);

    internal async Task Restart()
    {
        await app.StopAsync();

        await app.DisposeAsync();

        await Start(0);
    }


    private async Task Start(int port)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = "Development"
        });

        builder.Configuration["Google:ClientId"] = "fixture";

        builder.Configuration["Google:AllowedEmail"] = "Fixture-A@gmail.com";

        builder.Configuration["DataDirectory"] = directory.FullName;

        builder.Configuration["SePay:PublicOrigin"] = SePayPublicOrigin;

        builder.Configuration["SePay:ReconciliationIntervalMinutes"] = ReconciliationIntervalMinutes;

        if (FileLogMinimumLevel is { } level)
            builder.Configuration["Logging:File:MinimumLevel"] = level.ToString();

        builder.WebHost.ConfigureKestrel(server =>
            server.Listen(IPAddress.Loopback, port, endpoint =>
            {
                if (Sandbox)
                    endpoint.UseHttps();
                else
                    endpoint.UseHttps(certificate);
            }));

        builder.Services.AddSingleton<GoogleLogin, TestLogin>();

        builder.Services.AddSingleton<SettlementReader>(settlements);

        builder.Services.AddSingleton(new JournalTime(journalClock));

        if (ReceivingClock is not null)
            builder.Services.AddSingleton(ReceivingClock);

        if (ReceivingLogger is not null)
            builder.Services.AddSingleton(ReceivingLogger);

        if (!Sandbox)
            builder.Services.AddHttpClient<SePay>().ConfigurePrimaryHttpMessageHandler(() => new OfflineSePayHandler(SePayHandler ?? testBank));

        app = CampuchiaApp.Build(builder);

        await app.StartAsync();

        app.Configuration["SePay:LoopbackOrigin"] = Address.GetLeftPart(UriPartial.Authority);
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);

        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));

        // Import the test key through the platform provider so Windows SChannel can use it.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }


    private sealed class TestLogin(IConfiguration configuration) : GoogleLogin(configuration)
    {
        public override Task<GoogleJsonWebSignature.Payload> Verify(string credential) =>
            Task.FromResult(new GoogleJsonWebSignature.Payload
            {
                Subject = credential == "renamed" ? "fixture-a" : credential,
                Email = credential switch
                {
                    "missing" => null,
                    "unverified" => "fixture-a@gmail.com",
                    "external" => "external@example.org",
                    _ => credential + "@gmail.com"
                },
                EmailVerified = credential != "unverified",
                Name = credential switch
                {
                    "renamed" => "Hùng Nguyễn",
                    "nameless" => null,
                    _ => "Hùng"
                }
            });

        // A second admitted identity exercises isolation between different event owners.
        public override bool Allows(string email) => base.Allows(email) || email == "fixture-b@gmail.com";
    }


    private sealed class OfflineSePayHandler : HttpMessageHandler
    {
        private readonly HttpMessageInvoker? fake;


        public OfflineSePayHandler(HttpMessageHandler? handler)
        {
            fake = handler is null ? null : new HttpMessageInvoker(handler, disposeHandler: false);
        }


        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            fake?.SendAsync(request, cancellationToken) ?? throw new InvalidOperationException("Unexpected SePay request.");

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                fake?.Dispose();

            base.Dispose(disposing);
        }
    }

    private sealed class JournalClock : TimeProvider
    {
        private readonly ConcurrentQueue<DateTimeOffset> times = new();


        public override DateTimeOffset GetUtcNow() => times.TryDequeue(out var value) ? value : DateTimeOffset.UtcNow;

        public void Set(DateTimeOffset[] values)
        {
            times.Clear();

            foreach (var value in values)
                times.Enqueue(value);
        }
    }


    private sealed class TestSettlementReader : SettlementReader
    {
        public ConcurrentDictionary<long, SettlementFacts> ByEvent { get; } = new();


        public override SettlementFacts Read(SqliteTransaction transaction, long eventId) =>
            ByEvent.TryGetValue(eventId, out var facts) ? facts : base.Read(transaction, eventId);
    }
}
