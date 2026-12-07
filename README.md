# SafeVault

SafeVault is an ASP.NET Core security capstone. Two people can keep private financial records in the same SQLite database. An administrator can see the account count. Each person, including the administrator, can read only their own records.

## Run locally

Install the .NET 10 SDK. From the project root, restore the locked packages and run the .NET tests.

```sh
dotnet restore SafeVault.slnx --locked-mode
dotnet test SafeVault.slnx -c Release --no-restore
```

Generate a local signing key **once**. Choose the command for your shell.

**Bash or zsh**

```sh
dotnet user-secrets set "Jwt:SigningKey" "$(openssl rand -base64 48)" --project src/SafeVault
```

**PowerShell 7**

```powershell
$key = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
dotnet user-secrets set "Jwt:SigningKey" $key --project src/SafeVault
Remove-Variable key
```

Trust the local ASP.NET development certificate and start the application.

```sh
dotnet dev-certs https --trust
dotnet run --project src/SafeVault --launch-profile https
```

Open [SafeVault on localhost](https://localhost:7184). Registration creates a `User` account. Use synthetic credentials and records for this exercise. The app creates its database and record-protection keys under `src/SafeVault/vault-data/` on first run.

## Try the access rules

1. Create an account and sign in. Add a record with reference `O'Brien; 50%_`, amount `1234` cents and memo `<b>Receipt</b>`. Search the exact reference. The page shows $12.34 and both tags as ordinary text.
2. Sign out. Create a second account and search the same reference. The result is empty because the owner is different.
3. Copy the second account's **Account ID** from the page. In another terminal in the project root, run the command below with that ID. Then sign out and sign in again. The dashboard shows the account count. The first account's record stays private.

```sh
dotnet run --project src/SafeVault --launch-profile https -- grant-admin YOUR_ACCOUNT_ID
```

## Find the implementation

| Course requirement | Code and evidence |
| --- | --- |
| Validate registration and submit secure queries | [Field rules](src/SafeVault/Contracts.cs), [bound SQLite lookup](src/SafeVault/Records.cs), [SQL and validation tests](tests/SafeVault.Tests/TestInputValidation.cs) |
| Authenticate users and enforce roles | [Identity handlers and Admin policy setup](src/SafeVault/Accounts.cs), [policy definition](src/SafeVault/Program.cs), [session tokens](src/SafeVault/Sessions.cs), [access tests](tests/SafeVault.Tests/TestAccess.cs) |
| Protect browser output and debug security issues | [Web form](src/SafeVault/wwwroot/webform.html), [text rendering](src/SafeVault/wwwroot/vault.js), [browser regression checks](tests/browser/test_ui.py) |
| Reproduce and review the tests | [Verification record](docs/verification.md), [GitHub Actions workflow](.github/workflows/verify.yml) |
| Review findings, fixes and AI assistance | [Security review and contribution record](docs/security-review.md) |

## Design choices

- **Identity and roles.** ASP.NET Core Identity stores salted PBKDF2 password hashes and checks credentials. Registration assigns the `User` role on the server. The local operator command grants `Admin` to an existing account by immutable ID. Five failed password checks trigger a five-minute account lockout. Account endpoints also share a per-client-IP limit of 60 requests per minute.
- **Sessions.** The API issues signed access JWTs for ten minutes. Each refresh rotates a random token within the session's original 24-hour lifetime. The database stores a digest of the refresh token. Protected endpoints check that the corresponding session is still active, so sign-out invalidates its access tokens immediately. The browser keeps tokens in memory and a page reload requires sign-in.
- **Record privacy.** SQLite persists accounts, session grants and financial records between runs. The server derives ownership from the verified token. ASP.NET Core Data Protection encrypts and authenticates each record's amount and memo. The searchable reference, owner ID, username and email remain readable to the database process. [Schema snapshot](database.sql)
- **Scope.** This single-instance capstone uses local HTTPS, a local JWT issuer and a local Data Protection key ring. Someone who obtains both the database and its key ring can decrypt record details. A deployment handling real financial data needs separately protected keys, managed secrets, a backup/restore plan and an account recovery process. [Security review](docs/security-review.md)
