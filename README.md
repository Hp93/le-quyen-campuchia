# Campuchia

Campuchia is a Vietnamese bill-sharing app. The host records expenses in VND, chooses who shared each one and can publish the current bill at a permanent event link.

## Build and run locally

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Open [Campuchia.slnx](Campuchia.slnx) in Visual Studio or run the following PowerShell commands from the repository root. The solution build restores NuGet packages and builds the app and both test projects. ASP.NET Core serves the browser files and creates the database on startup.

```powershell
dotnet dev-certs https --trust
dotnet build Campuchia.slnx -c Debug
dotnet run --project src/Campuchia/Campuchia.csproj --no-build --no-launch-profile -- --urls "https://localhost:56241;http://localhost:56242"
```

Open [Campuchia](https://localhost:56241/) over HTTPS. The first command trusts the local development certificate and normally needs to run only once. Use **Ctrl+C** to stop the server. After editing code, repeat the build and run commands.

You can check startup before setting up Google. In a second PowerShell window, the following command should print `200`.

```powershell
(Invoke-WebRequest http://localhost:56242/healthz -UseBasicParsing).StatusCode
```

## Enable Google sign-in

The host editor admits one verified Google email address. If you see **Chưa cấu hình đăng nhập Google**, complete both settings below. The [automated checks](#run-the-checks) run without Google credentials.

1. Create a Google OAuth client of type **Web application**. Register the exact values below. [Google setup guide](https://developers.google.com/identity/gsi/web/guides/get-google-api-clientid)

   | Google setting | Local value |
   | --- | --- |
   | Authorized JavaScript origin | `https://localhost:56241` |
   | Authorized redirect URI | `https://localhost:56241/auth/google` |

2. Open [src/Campuchia/appsettings.json](src/Campuchia/appsettings.json). Enter your web client ID and the primary Gmail address shown on your Google account. Keep your personal values local.

   ```json
   {
     "Google": {
       "ClientId": "YOUR_CLIENT_ID.apps.googleusercontent.com",
       "AllowedEmail": "your.address@gmail.com"
     }
   }
   ```

3. Reload [Sign in](https://localhost:56241/sign-in) and choose that account. The email comparison ignores case and keeps dots and plus tags significant. Google supplies its stable account identifier (`sub`) automatically, so signing in with the same account reopens its existing drafts.

Both Google settings can come directly from the JSON file. ASP.NET Core gives environment variables precedence. If you previously set `Google__ClientId` or `Google__AllowedEmail`, clear the override and restart the app to use the file value.

Choose **Sự kiện → Tạo sự kiện**. Campuchia uses your Google profile name for the host of each new draft. The local database is `src/Campuchia/App_Data/campuchia.db`. To use another directory, set the top-level `DataDirectory` property in `appsettings.json` to its absolute path and restart the app.

See the [database schema reference](document/database-schema.md) for tables, relationships and payment retry behavior.

### Reset the development database

Development databases use the latest schema. After a schema change, point `DataDirectory` to a fresh directory or stop the app and rename the old SQLite file to preserve it. The fresh database starts with empty accounts, events and payment history. A database created before E05 can display pending refunds and will reject recording them because its payment amount constraint permits only positive entries.

```powershell
Rename-Item -LiteralPath 'src/Campuchia/App_Data/campuchia.db' -NewName 'campuchia.before-schema-change.db'
```

If you configured `DataDirectory`, use the database file in that directory. In Docker, use a fresh data volume. Restart the app to create the database from the current schema.

## Run the checks

Run both xUnit projects from the repository root, or open **Test → Test Explorer** in Visual Studio and choose **Run All**.

```powershell
dotnet test Campuchia.slnx
```

To run a single suite, use the corresponding command.

| Project | Coverage | Command |
| --- | --- | --- |
| [Campuchia.UnitTests](tests/Campuchia.UnitTests) | Calculation, rounding and validation | `dotnet test tests/Campuchia.UnitTests` |
| [Campuchia.IntegrationTests](tests/Campuchia.IntegrationTests) | HTTP contracts, authentication, SQLite persistence, retries and account isolation | `dotnet test tests/Campuchia.IntegrationTests` |

The integration suite starts its own HTTPS server on a free loopback port with a temporary database and test identities. It runs independently of the local app.

### Browser checks

These checks use Python, Playwright and an installed Edge browser. The C# test server listens at `https://127.0.0.1:50679` and uses two test identities and a fresh SQLite database for each launch.

In one terminal, start the test server from the repository root.

```powershell
dotnet run --project tests/Campuchia.IntegrationTests -c Release -- --serve-drafts
```

Once it is listening, run the following in another terminal. Install Playwright once per Python environment.

```powershell
python -m pip install playwright
python tests/browser_check.py
```

For installed Chrome, use `python tests/browser_check.py --channel chrome`. Stop the test server with **Ctrl+C** and restart it before repeating the suite.

See the [E02 acceptance criteria](document/E02/acceptance.md) for the remaining checks, including live Google sign-in.
