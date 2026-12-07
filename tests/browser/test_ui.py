"""Exercise the shipped SafeVault UI against a fresh HTTPS server and SQLite file."""

import asyncio
import base64
from contextlib import contextmanager
import os
from pathlib import Path
import re
import secrets
import subprocess
import tempfile
import time

from playwright.async_api import async_playwright, expect

ROOT = Path(__file__).resolve().parents[2]
APP = ROOT / "src" / "SafeVault"
DLL = APP / "bin" / "Release" / "net10.0" / "SafeVault.dll"


@contextmanager
def live_site():
    if not DLL.is_file():
        raise SystemExit("Build the solution in Release before running the browser checks.")
    with tempfile.TemporaryDirectory(prefix="safevault-ui-") as folder:
        temp = Path(folder)
        # Kestrel reads an ephemeral PEM pair. The browser trusts only this test origin.
        cert, key = temp / "local.pem", temp / "local-key.pem"
        subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
                        "-subj", "/CN=localhost", "-addext", "subjectAltName=IP:127.0.0.1",
                        "-keyout", str(key), "-out", str(cert)],
                       check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        env = {**os.environ, "ASPNETCORE_ENVIRONMENT": "Production",
               "Jwt__SigningKey": base64.b64encode(secrets.token_bytes(32)).decode(),
               "Vault__DataDirectory": str(temp / "db"),
               "Kestrel__Certificates__Default__Path": str(cert),
               "Kestrel__Certificates__Default__KeyPath": str(key),
               "Logging__LogLevel__Microsoft.Hosting.Lifetime": "Information"}
        log = temp / "server.log"
        with log.open("w") as out:
            process = subprocess.Popen(["dotnet", str(DLL), "--urls", "https://127.0.0.1:0"],
                                       cwd=APP, env=env, stdout=out, stderr=out)
            try:
                deadline = time.monotonic() + 30
                while time.monotonic() < deadline:
                    address = re.search(r"Now listening on: (https://127\.0\.0\.1:\d+)", log.read_text())
                    if address:
                        yield address[1], env
                        break
                    if process.poll() is not None:
                        raise RuntimeError(log.read_text())
                    time.sleep(0.1)
                else:
                    raise TimeoutError("The local HTTPS test server did not start.")
            finally:
                process.terminate()
                try:
                    process.wait(5)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait()


async def register(page, name, password):
    await page.get_by_role("button", name="Create account", exact=True).click()
    form = page.locator("#register")
    await form.get_by_label("Username").fill(name)
    await form.get_by_label("Email").fill(name + "@example.test")
    await form.get_by_label("Password").fill(password)
    await form.get_by_role("button", name="Register").click()
    await expect(page.get_by_role("status")).to_contain_text("Account created.")


async def sign_in(page, name, password):
    form = page.locator("#login")
    await form.get_by_label("Username").fill(name)
    await form.get_by_label("Password").fill(password)
    await form.get_by_role("button", name="Sign in to SafeVault").click()
    await expect(page.locator("#account")).to_contain_text("Account ID:")
    await expect(page.locator("#records")).not_to_be_empty()


async def sign_out(page):
    await page.get_by_role("button", name="Sign out").click()
    await expect(page.get_by_role("status")).to_have_text("Signed out.")


async def verify(page, address, env):
    password = secrets.token_urlsafe(24)
    label, memo = "O'Brien; 50%_ [sample]", "<b title='sample'>A & B</b>"
    await page.goto(address)
    await register(page, "alice", password)
    await sign_in(page, "alice", password)
    await expect(page.locator("#admin")).to_be_hidden()
    await page.locator("#add").get_by_label("Reference").fill(label)
    await page.get_by_label("Amount in CAD cents").fill("1234")
    await page.get_by_label("Memo").fill(memo)
    await page.get_by_role("button", name="Save record").click()
    await expect(page.get_by_role("status")).to_have_text("Record saved.")
    await page.get_by_label("Exact reference").fill(label)
    await page.get_by_role("button", name="Search records").click()
    await expect(page.get_by_role("button", name="Search records")).to_be_enabled()
    row = page.locator("#records li")
    await expect(row).to_have_text(f"{label} · $12.34 · {memo}")
    assert await row.evaluate("node => node.childNodes.length === 1 && node.firstChild.nodeType === Node.TEXT_NODE")
    assert await page.evaluate("localStorage.length + sessionStorage.length") == 0
    print("PASS  Stored punctuation and markup display as one literal text node", flush=True)

    # Hold Alice's genuine response until Bob has signed in on the same tab.
    caught, release = asyncio.Event(), asyncio.Event()

    async def delay_reply(route):
        response = await route.fetch()
        body = await response.body()
        assert label in (await response.json())[0]["reference"]
        caught.set()
        await release.wait()
        await route.fulfill(response=response, body=body)

    pattern = re.compile(r"/api/records\?reference=")
    await page.route(pattern, delay_reply)
    await page.get_by_role("button", name="Search records").click()
    await asyncio.wait_for(caught.wait(), 10)
    await sign_out(page)
    await register(page, "bob", password)
    await sign_in(page, "bob", password)
    await expect(page.locator("#records")).to_have_text("No matching records.")
    release.set()
    # The submit handler re-enables the button after the delayed reply has been processed.
    await expect(page.get_by_role("button", name="Search records")).to_be_enabled()
    await expect(page.locator("#records")).to_have_text("No matching records.")
    await page.unroute(pattern, delay_reply)
    print("PASS  A delayed list from a prior account cannot appear after sign-in", flush=True)

    account_id = (await page.locator("#account").inner_text()).removeprefix("Account ID: ")
    await sign_out(page)
    subprocess.run(["dotnet", str(DLL), "grant-admin", account_id], cwd=APP, env=env,
                   check=True, stdout=subprocess.DEVNULL)
    await sign_in(page, "bob", password)
    await expect(page.locator("#admin")).to_be_visible()
    await expect(page.locator("#stats")).to_have_text("Registered accounts: 2")
    await expect(page.locator("#records")).to_have_text("No matching records.")
    print("PASS  Operator grants Admin and the dashboard still isolates private records", flush=True)


async def main():
    with live_site() as (address, env):
        async with async_playwright() as pw:
            browser = await pw.chromium.launch(executable_path=os.getenv("CHROMIUM_PATH"))
            try:
                context = await browser.new_context(ignore_https_errors=True)
                page = await context.new_page()
                await verify(page, address, env)
            finally:
                await browser.close()


if __name__ == "__main__":
    asyncio.run(main())
