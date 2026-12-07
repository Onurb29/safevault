const el = id => document.getElementById(id);
const status = message => { el("status").textContent = message; };
let session;
let renewing;
let generation = 0;
let latestList = 0;
const money = new Intl.NumberFormat("en-CA", { style: "currency", currency: "CAD" });

function clearSession() {
  generation++;
  latestList++;
  session = undefined;
  el("records").replaceChildren();
  el("stats").textContent = el("account").textContent = "";
  el("add").reset();
  el("search").reset();
  el("admin").hidden = el("vault").hidden = true;
  el("auth").hidden = false;
}

async function send(url, data, token) {
  const headers = {};
  if (token) headers.Authorization = "Bearer " + token;
  if (data !== undefined) headers["Content-Type"] = "application/json";
  return fetch(url, { method: data === undefined ? "GET" : "POST", headers,
    body: data === undefined ? undefined : JSON.stringify(data), credentials: "omit", cache: "no-store" });
}

async function refresh(original) {
  const response = await send("/api/refresh", { refreshToken: original.refreshToken });
  if (!response.ok) {
    if (session === original) clearSession();
    throw new Error("Please sign in again.");
  }
  const updated = await response.json();
  if (session === original) session = updated;
}

async function api(url, data) {
  const original = session;
  const started = generation;
  if (!original) throw new Error("Please sign in.");
  let response = await send(url, data, original.accessToken);
  if (generation !== started) throw new DOMException("Session changed.", "AbortError");
  if (response.status === 401 && session) {
    if (session === original) {
      renewing ??= refresh(original).finally(() => { renewing = undefined; });
      await renewing;
    }
    if (!session || generation !== started) throw new DOMException("Session changed.", "AbortError");
    response = await send(url, data, session.accessToken);
  }
  if (generation !== started) throw new DOMException("Session changed.", "AbortError");
  if (!response.ok) throw new Error("Request failed (" + response.status + ").");
  const result = await response.json();
  if (generation !== started) throw new DOMException("Session changed.", "AbortError");
  return result;
}

function onForm(id, action) {
  const form = el(id);
  form.addEventListener("submit", async event => {
    event.preventDefault();
    const button = form.querySelector("button");
    button.disabled = true;
    try { await action(Object.fromEntries(new FormData(form))); }
    catch (error) { if (error.name !== "AbortError") status(error.message); }
    finally { button.disabled = false; }
  });
}

async function list() {
  const request = ++latestList;
  const reference = el("search").elements.reference.value;
  const rows = await api("/api/records" + (reference ? "?" + new URLSearchParams({ reference }) : ""));
  if (request !== latestList || !session || el("vault").hidden) return;
  const items = rows.map(row => {
    const item = document.createElement("li");
    item.textContent = row.reference + " · " + money.format(row.amountCents / 100) + " · " + row.memo;
    return item;
  });
  el("records").replaceChildren(...items);
  if (!rows.length) el("records").textContent = "No matching records.";
}

function showRegister(show) {
  el("login").hidden = show;
  el("register").hidden = !show;
  status("");
}
el("show-register").onclick = () => showRegister(true);
el("show-login").onclick = () => showRegister(false);
onForm("register", async values => {
  const r = await send("/submit", values);
  if (!r.ok) throw new Error("Registration failed. Check the fields or choose another account name.");
  el("register").reset(); showRegister(false);
  el("login").elements.username.value = values.username;
  status("Account created. Sign in to continue.");
});
onForm("login", async values => {
  const r = await send("/api/login", values);
  if (!r.ok) throw new Error(r.status === 429 ? "Too many requests. Try again later." : "Sign-in failed.");
  session = await r.json(); generation++; el("login").reset();
  const me = await api("/api/me");
  el("account").textContent = "Account ID: " + me.id;
  el("auth").hidden = true; el("vault").hidden = false; status("");
  if (me.roles.includes("Admin")) {
    const stats = await api("/api/admin");
    el("stats").textContent = "Registered accounts: " + stats.accounts; el("admin").hidden = false;
  }
  await list();
});
onForm("search", list);
onForm("add", async values => {
  await api("/api/records", { ...values, amountCents: Number(values.amountCents) });
  el("add").reset(); el("search").reset(); await list(); status("Record saved.");
});
el("logout").onclick = async () => {
  try {
    if (renewing) await renewing;
    if (session) {
      const r = await send("/api/logout", { refreshToken: session.refreshToken });
      if (!r.ok) throw new Error("Sign-out could not be confirmed. Please retry.");
    }
    clearSession(); status("Signed out.");
  } catch (error) { status(error.message); }
};
