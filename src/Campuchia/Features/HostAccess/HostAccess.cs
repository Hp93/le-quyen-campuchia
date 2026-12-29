using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Google.Apis.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Campuchia;

public class GoogleLogin(IConfiguration configuration)
{
    public string? ClientId => configuration["Google:ClientId"]?.Trim();

    public bool Configured => !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(configuration["Google:AllowedEmail"]);


    public virtual Task<GoogleJsonWebSignature.Payload> Verify(string credential) =>
        GoogleJsonWebSignature.ValidateAsync(credential,
            new GoogleJsonWebSignature.ValidationSettings { Audience = [ClientId!] });

    public virtual bool Allows(string email) =>
        Configured && string.Equals(email, configuration["Google:AllowedEmail"]?.Trim(), StringComparison.OrdinalIgnoreCase);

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


public sealed class HostAccess(Database database, GoogleLogin google, ILogger<HostAccess> logger)
{
    private const string Scheme = CookieAuthenticationDefaults.AuthenticationScheme;


    #region Host access

    public static long Account(HttpContext context) =>
        long.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    public static void Configure(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = "__Host-Campuchia";

        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;

        options.Cookie.HttpOnly = true;

        options.Cookie.SameSite = SameSiteMode.Lax;

        options.SlidingExpiration = false;

        options.Events.OnValidatePrincipal = context =>
        {
            var access = context.HttpContext.RequestServices.GetRequiredService<HostAccess>();

            if (!access.Active(context.Principal!))
                context.RejectPrincipal();

            return Task.CompletedTask;
        };

        options.Events.OnRedirectToLogin = context =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            else
                context.Response.Redirect("/sign-in");

            return Task.CompletedTask;
        };
    }

    public IResult LoginPage(string message = "", int status = 200)
    {
        var client = HtmlEncoder.Default.Encode(google.ClientId ?? "");

        var button = !google.Configured
            ? "<p>Chưa cấu hình đăng nhập Google.</p>"
            : $"""
              <div id="g_id_onload" data-client_id="{client}" data-ux_mode="redirect" data-auto_prompt="false"></div>
              <div class="g_id_signin" data-type="standard" data-locale="vi" data-size="large"></div>
              <script>document.getElementById("g_id_onload").dataset.login_uri = location.origin + "/auth/google";</script>
              <script src="https://accounts.google.com/gsi/client?hl=vi" async></script>
              """;

        return Results.Content($"""
            <!doctype html>
            <html lang="vi"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>Đăng nhập · Campuchia</title>
            <meta name="theme-color" content="#f7f8fc">
            <link rel="icon" href="/favicon.ico" sizes="16x16 32x32 48x48">
            <link rel="icon" href="/favicon.svg" type="image/svg+xml" sizes="any">
            <link rel="apple-touch-icon" href="/apple-touch-icon.png" sizes="180x180">
            <link rel="stylesheet" href="/editor.css">
            <main class="login panel">
              <div class="brand"><img src="/brand.svg" alt="">Campuchia</div>
              <h1>Đăng nhập cho chủ nhóm</h1>
              <p>Đăng nhập bằng Google để quản lý sự kiện của bạn.</p>
              <p role="alert" class="error">{HtmlEncoder.Default.Encode(message)}</p>
              {button}
            </main>
            <footer class="site-links">
              <a href="/about">Giới thiệu</a>
              <a href="/privacy">Chính sách quyền riêng tư</a>
              <a href="/terms">Điều khoản sử dụng</a>
            </footer>
            </html>
            """, "text/html; charset=utf-8", statusCode: status);
    }

    public async Task<IResult> SignIn(HttpContext context)
    {
        var request = context.Request;

        if (!google.Configured)
            return LoginPage("Chưa cấu hình tài khoản chủ nhóm.", 403);

        if (!request.HasFormContentType)
            return LoginPage("Không thể đăng nhập.", 400);

        var form = await request.ReadFormAsync(context.RequestAborted);

        var csrf = request.Cookies["g_csrf_token"];

        var token = form["credential"].ToString();

        if (string.IsNullOrEmpty(csrf) || csrf != form["g_csrf_token"].ToString() || string.IsNullOrWhiteSpace(token))
            return LoginPage("Phiên đăng nhập không hợp lệ. Hãy thử lại.", 400);

        GoogleJsonWebSignature.Payload identity;

        try
        {
            identity = await google.Verify(token);
        }
        catch (Exception error) when (error is InvalidJwtException or FormatException or ArgumentException)
        {
            return LoginPage("Không thể xác minh tài khoản Google.", 401);
        }
        catch (HttpRequestException error)
        {
            logger.LogWarning("Google sign-in verification request failed. HTTP request error {RequestError}, status {StatusCode}.",
                error.HttpRequestError, error.StatusCode);

            return LoginPage("Không thể kết nối Google. Hãy thử lại.", 503);
        }
        catch (TaskCanceledException)
        {
            logger.LogWarning("Google sign-in verification request timed out or was canceled.");

            return LoginPage("Không thể kết nối Google. Hãy thử lại.", 503);
        }

        if (!google.CanSignIn(identity))
            return LoginPage("Tài khoản này không có quyền truy cập. Hãy chọn tài khoản khác.", 403);

        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

        var expires = DateTime.UtcNow.AddDays(7);

        var account = StartSession(identity, key, expires);

        var claims = new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, account.ToString()),
            new Claim(ClaimTypes.Email, identity.Email),
            new Claim("session", key)
        ], Scheme);

        await context.SignInAsync(Scheme, new ClaimsPrincipal(claims), new AuthenticationProperties { ExpiresUtc = expires });

        return Results.Redirect("/");
    }

    public async Task<IResult> SignOut(HttpContext context)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction();

        tx.Execute("DELETE FROM HostSessions WHERE SessionKeyHash = @p0", Hash(context.User.FindFirstValue("session")!));

        tx.Commit();

        await context.SignOutAsync(Scheme);

        return Results.NoContent();
    }

    #endregion


    #region Sessions

    private long StartSession(GoogleJsonWebSignature.Payload identity, string key, DateTime expires)
    {
        using var connection = database.Open();

        using var tx = connection.BeginTransaction();

        var now = Database.Timestamp(DateTime.UtcNow);

        var name = string.IsNullOrWhiteSpace(identity.Name) ? null : identity.Name.Trim().Normalize();

        var account = tx.Number("""
            INSERT INTO Accounts (Provider, ProviderUserId, Email, Name, CreatedAt)
            VALUES ('Google', @p0, @p1, @p2, @p3)
            ON CONFLICT (Provider, ProviderUserId) DO UPDATE SET
                Email = excluded.Email,
                Name = COALESCE(excluded.Name, Accounts.Name)
            RETURNING AccountId
            """, identity.Subject, identity.Email, (object?)name ?? DBNull.Value, now)!.Value;

        tx.Execute("DELETE FROM HostSessions WHERE ExpiresAt <= @p0", now);

        tx.Execute("INSERT INTO HostSessions (SessionKeyHash, AccountId, ExpiresAt) VALUES (@p0, @p1, @p2)",
            Hash(key), account, Database.Timestamp(expires));

        tx.Commit();

        return account;
    }

    private bool Active(ClaimsPrincipal user)
    {
        if (user.FindFirstValue(ClaimTypes.Email) is not string email || !google.Allows(email))
            return false;

        if (user.FindFirstValue("session") is not string key || user.FindFirstValue(ClaimTypes.NameIdentifier) is not string account)
            return false;

        using var connection = database.Open();

        using var tx = connection.BeginTransaction(deferred: true);

        return tx.Number("""
            SELECT AccountId FROM HostSessions JOIN Accounts USING (AccountId)
            WHERE SessionKeyHash = @p0 AND AccountId = @p1 AND ExpiresAt > @p2
              AND Email = @p3 COLLATE NOCASE
            """, Hash(key), account, Database.Timestamp(DateTime.UtcNow), email).HasValue;
    }

    private static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    #endregion
}
