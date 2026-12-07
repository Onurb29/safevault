# Verification

The release build, API tests and browser scenarios ran locally on November 19, 2026. NUnit used a fresh SQLite database and genuine ASP.NET Core Identity accounts. Playwright started a separate Kestrel process on a loopback HTTPS port with its own temporary database, signing key and certificate.

| Check | Result |
| --- | --- |
| .NET 10.0.404 SDK, Release build | 0 warnings, 0 errors |
| NUnit through the ASP.NET Core host | 26 passed, 0 failed, 0 skipped |
| Chromium via Playwright 1.62.0 | 3 scenarios passed |
| NuGet audit, direct and transitive dependencies | No known vulnerable packages reported for either project at the time of the run |
| SQLite schema snapshot | Replayed into an empty database and created all nine application and Identity tables |

The individual NUnit results and browser output are captured in [test-results.json](test-results.json).

## What the tests prove

| Boundary | Assertion |
| --- | --- |
| HTTP to application | Bad registration fields and client-supplied roles are rejected. Invalid financial amounts produce no record. Cleartext HTTP is rejected. |
| Application to SQLite | The actual command receives the caller ID and the punctuated reference as separate parameters. A second owner's record with the same reference is excluded. |
| Database to browser | A saved memo containing angle brackets, quotes and an ampersand round-trips as a single DOM text node. The browser keeps no tokens in local or session storage. |
| Authentication and authorization | Equal passwords produce different stored hashes. Lockout activates after five failures. Guests and regular users receive different dashboard denials. A second user and an admin cannot read the owner's record. |
| Session lifecycle | Expired or incorrectly signed/issued/addressed test tickets are rejected. Only one simultaneous refresh succeeds. Logout invalidates access and refresh tokens for that session. |
| Account changes on a shared tab | A delayed result requested by the old account cannot populate the new account's list. A local operator can grant Admin and see the dashboard after the next login. |

## Repeat the checks

From the project root, use the .NET 10 SDK to restore, build and test. The test fixture supplies its own secrets. Record the result in a TRX file when a reviewer needs a test-run artifact.

```sh
dotnet restore SafeVault.slnx --locked-mode
dotnet build SafeVault.slnx -c Release --no-restore
dotnet test SafeVault.slnx -c Release --no-build --logger "trx;LogFileName=safevault.trx" --results-directory TestResults
dotnet package list --project SafeVault.slnx --no-restore --vulnerable --include-transitive
```

For the browser suite, install Python 3.10 or newer and OpenSSL. The following commands use Bash or zsh. In PowerShell, activate the environment with `.venv/Scripts/Activate.ps1`.

```sh
python -m venv .venv
source .venv/bin/activate
python -m pip install -r tests/browser/requirements.txt
python -m playwright install chromium
python tests/browser/test_ui.py
```

On a fresh Linux CI worker, use `python -m playwright install --with-deps chromium`. To use an existing compatible Chromium executable, set `CHROMIUM_PATH` to its path. The browser test uses a temporary, self-signed certificate for its own loopback server.

## Publish the archive to GitHub

If you downloaded a ZIP, extract it and open a terminal in the folder containing `SafeVault.slnx`. The following commands publish it as a new public repository when signed into the intended GitHub account.

```sh
git init -b main
git add .
git commit -m "Implement and verify the SafeVault security capstone"
gh auth status
gh repo create Onurb29/safevault --public --source=. --remote=origin --push
gh repo view --json url --jq .url
```

If the GitHub CLI needs a session, use `gh auth login` first. After the push, open the **Actions** tab and verify the **Verify SafeVault** run. Submit the repository URL printed by the last command for peer review.
