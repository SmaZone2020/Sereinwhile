// SW-0055 owner onboarding, auth/session, diagnostics and first-Agent contract.
// Uses a disposable PostgreSQL cluster and the real built Host/Admin binaries.
// No live provider, paid call, real credential, Docker volume or browser UI is
// used. Every child process and the cluster are stopped/removed in cleanup.

import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

import {
  PgCluster,
  assertDisposableDir,
  assertTools,
  pickFreePort,
  resolvePgBin,
  sanitizedEnv,
  PG_CTL_STATUS_STOPPED,
} from "../SW-0017/lib/cluster.mjs";

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = resolve(HERE, "..", "..", "..");
const HOST_PROJECT = join(ROOT, "src", "Sereinwhile.Host", "Sereinwhile.Host.csproj");
const HOST_DLL = join(ROOT, "src", "Sereinwhile.Host", "bin", "Release", "net10.0", "Sereinwhile.Host.dll");
const ADMIN_PROJECT = join(ROOT, "src", "Sereinwhile.Admin", "Sereinwhile.Admin.csproj");
const ADMIN_DLL = join(ROOT, "src", "Sereinwhile.Admin", "bin", "Release", "net10.0", "Sereinwhile.Admin.dll");
const UNIT_PROJECT = join(HERE, "OnboardingChecks.csproj");

const OWNER = "owner-sw0055";
const SECRET_NAME = "SEREINWHILE_SW0055_API_KEY";
const SECRET_VALUE = "sw0055-provider-secret-sentinel-8f3a";
const CREDENTIAL = "sw0055-owner-passphrase-SECRET";
const ENDPOINT = "http://127.0.0.1:1/v1/chat/completions";
const DATABASES = {
  fresh: "sw0055_fresh",
  existing: "sw0055_existing",
  dev: "sw0055_dev",
  admin: "sw0055_admin",
  token: "sw0055_token",
};

const children = new Set();
let cluster;
let baseDir;

function cleanedHostEnv(overrides = {}) {
  const env = sanitizedEnv();
  for (const key of Object.keys(env)) {
    if (key.startsWith("SEREINWHILE_")) {
      delete env[key];
    }
  }
  return Object.assign(env, overrides);
}

function assert(condition, message) {
  if (!condition) {
    throw new Error(message);
  }
}

function pass(label) {
  console.log(`PASS  ${label}`);
}

function run(command, args, { env, cwd = ROOT, timeout = 300_000, input } = {}) {
  return new Promise((resolveRun, reject) => {
    const child = spawn(command, args, {
      shell: false,
      windowsHide: true,
      stdio: ["pipe", "pipe", "pipe"],
      env: env ?? cleanedHostEnv(),
      cwd,
    });
    children.add(child);
    let stdout = "";
    let stderr = "";
    let timedOut = false;
    const timer = setTimeout(() => {
      timedOut = true;
      child.kill();
    }, timeout);
    child.stdout.on("data", (chunk) => {
      stdout += chunk;
    });
    child.stderr.on("data", (chunk) => {
      stderr += chunk;
    });
    child.once("error", (error) => {
      clearTimeout(timer);
      children.delete(child);
      reject(error);
    });
    child.once("close", (code) => {
      clearTimeout(timer);
      children.delete(child);
      resolveRun({ code: timedOut ? null : code, stdout, stderr, timedOut });
    });
    if (input !== undefined) {
      child.stdin.write(input);
    }
    child.stdin.end();
  });
}

async function runChecked(command, args, options, label) {
  const result = await run(command, args, options);
  if (result.timedOut || result.code !== 0) {
    throw new Error(
      `${label} failed (${result.timedOut ? "timed out" : result.code}):\n`
        + `${result.stderr || result.stdout || "no output"}`.slice(0, 2_000),
    );
  }
  return result;
}

function connectionString(database) {
  return `Host=127.0.0.1;Port=${cluster.port};Database=${database};`
    + `Username=${cluster.superuser};Password=${cluster.password};`
    + "SSL Mode=Disable;Pooling=false;Timeout=15;Command Timeout=30";
}

function hostEnv(database, port, overrides = {}) {
  return cleanedHostEnv({
    SEREINWHILE_OWNER_USER_ID: OWNER,
    SEREINWHILE_DATABASE: connectionString(database),
    SEREINWHILE_BIND_ADDRESS: "127.0.0.1",
    SEREINWHILE_PORT: String(port),
    SEREINWHILE_DEADLINE_SECONDS: "10",
    SEREINWHILE_MAX_OUTPUT_TOKENS: "64",
    ...overrides,
  });
}

function providerRouteEnv() {
  return {
    SEREINWHILE_PROVIDER: "synthetic",
    SEREINWHILE_MODEL: "fixture-model",
    SEREINWHILE_SECRET_KEY_NAME: SECRET_NAME,
    SEREINWHILE_ENDPOINT: ENDPOINT,
    SEREINWHILE_PRICE_INPUT_UNITS_PER_MILLION: "1000000",
    SEREINWHILE_PRICE_OUTPUT_UNITS_PER_MILLION: "2000000",
    [SECRET_NAME]: SECRET_VALUE,
  };
}

function startHost(database, port, env) {
  const child = spawn("dotnet", [HOST_DLL], {
    shell: false,
    windowsHide: true,
    stdio: ["ignore", "pipe", "pipe"],
    env,
    cwd: ROOT,
  });
  children.add(child);
  const state = { stdout: "", stderr: "" };
  child.stdout.on("data", (chunk) => {
    state.stdout += chunk;
  });
  child.stderr.on("data", (chunk) => {
    state.stderr += chunk;
  });
  child.once("close", () => {
    children.delete(child);
  });
  return {
    child,
    state,
    output: () => state.stdout + state.stderr,
    baseUrl: `http://127.0.0.1:${port}/`,
  };
}

async function stopHost(host) {
  if (!host || host.child.exitCode !== null) {
    return;
  }
  host.child.kill();
  await new Promise((resolveWait) => {
    const timer = setTimeout(() => {
      try {
        host.child.kill("SIGKILL");
      } catch {
        // Already gone.
      }
      resolveWait();
    }, 5_000);
    host.child.once("close", () => {
      clearTimeout(timer);
      resolveWait();
    });
  });
}

async function waitForHealth(host, timeoutMs = 90_000) {
  const deadline = Date.now() + timeoutMs;
  let last = "no response";
  while (Date.now() < deadline) {
    if (host.child.exitCode !== null) {
      throw new Error(
        `Host exited before becoming healthy (exit ${host.child.exitCode}).\n${redactOutput(host.output())}`,
      );
    }
    try {
      const response = await fetch(`${host.baseUrl}api/health`, {
        redirect: "error",
        signal: AbortSignal.timeout(3_000),
      });
      if (response.ok) {
        return;
      }
      last = `HTTP ${response.status}`;
    } catch (error) {
      last = error instanceof Error ? error.message : String(error);
    }
    await new Promise((resolveWait) => setTimeout(resolveWait, 250));
  }
  throw new Error(`Host did not become healthy: ${last}`);
}

function redactOutput(text) {
  let result = text;
  for (const needle of [CREDENTIAL, SECRET_VALUE, SECRET_NAME]) {
    result = result.split(needle).join("[redacted]");
  }
  result = result.replace(/\b[0-9A-Fa-f]{32}\b/g, "[setup-code]");
  return result.slice(-2_000);
}

function setupCodeFrom(output) {
  const matches = output.match(/^[0-9A-F]{32}$/gm) ?? [];
  assert(matches.length === 1, `expected one printed setup code, found ${matches.length}`);
  return matches[0];
}

function parseJson(text) {
  try {
    return JSON.parse(text);
  } catch {
    return null;
  }
}

async function request(baseUrl, path, { method = "GET", headers = {}, body, cookie, origin } = {}) {
  const requestHeaders = { ...headers };
  if (body !== undefined) {
    requestHeaders["content-type"] = "application/json";
  }
  if (cookie) {
    requestHeaders.cookie = cookie;
  }
  if (origin) {
    requestHeaders.origin = origin;
  }
  const response = await fetch(`${baseUrl}${path}`, {
    method,
    headers: requestHeaders,
    body: body === undefined ? undefined : JSON.stringify(body),
    redirect: "error",
    signal: AbortSignal.timeout(20_000),
  });
  const text = await response.text();
  return {
    status: response.status,
    text,
    body: parseJson(text),
    headers: response.headers,
    setCookies: response.headers.getSetCookie?.() ?? [],
  };
}

function sessionCookieFrom(result) {
  const header = result.setCookies.find((value) => value.startsWith("sereinwhile_session="));
  assert(header, "the response did not set the owner session cookie");
  const value = header.slice("sereinwhile_session=".length).split(";")[0];
  return { header, value, cookie: `sereinwhile_session=${value}` };
}

function assertSessionCookieAttributes(header, { secure = false } = {}) {
  assert(/;\s*HttpOnly(?:;|$)/i.test(header), "session cookie is not HttpOnly");
  assert(/;\s*SameSite=Strict(?:;|$)/i.test(header), "session cookie is not SameSite=Strict");
  assert(/;\s*Path=\/(?:;|$)/i.test(header), "session cookie path is not /");
  if (secure) {
    assert(/;\s*Secure(?:;|$)/i.test(header), "session cookie is not Secure over HTTPS");
  } else {
    assert(!/;\s*Secure(?:;|$)/i.test(header), "HTTP session cookie should not be Secure");
  }
}

async function psql(sql, database, capture = true) {
  const args = [
    "-h", "127.0.0.1",
    "-p", String(cluster.port),
    "-U", cluster.superuser,
    "-d", database,
    "-v", "ON_ERROR_STOP=1",
    "-X",
    "-q",
  ];
  if (capture) {
    args.push("-t", "-A");
  }
  args.push("-c", sql);
  const result = await run(
    cluster.pgBin.psql,
    args,
    { env: sanitizedEnv({ PGPASSWORD: cluster.password }) },
  );
  if (result.code !== 0) {
    throw new Error(`psql failed:\n${result.stderr}`);
  }
  return result.stdout.trim();
}

async function scanDatabaseFor(database, needles) {
  const tables = (await psql(
    "SELECT table_name FROM information_schema.tables "
      + "WHERE table_schema = 'sereinwhile' AND table_type = 'BASE TABLE' "
      + "ORDER BY table_name",
    database,
  ))
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter(Boolean);
  let total = 0;
  for (const table of tables) {
    for (const needle of needles) {
      assert(!needle.includes("'"), "test needles must not contain SQL quotes");
      const count = Number(
        await psql(
          `SELECT count(*) FROM sereinwhile."${table}" AS t `
            + `WHERE strpos(to_jsonb(t)::text, '${needle}') > 0`,
          database,
        ),
      );
      total += count;
    }
  }
  return total;
}

async function adminCli(database, args, { input } = {}) {
  return run(
    "dotnet",
    [ADMIN_DLL, ...args],
    {
      env: cleanedHostEnv({
        SEREINWHILE_OWNER_USER_ID: OWNER,
        SEREINWHILE_DATABASE: connectionString(database),
      }),
      input,
    },
  );
}

async function phaseAdminInit() {
  const result = await runChecked(
    "dotnet",
    [ADMIN_DLL, "init", "--check"],
    {
      env: cleanedHostEnv({
        SEREINWHILE_OWNER_USER_ID: OWNER,
        SEREINWHILE_DATABASE: connectionString(DATABASES.admin),
      }),
    },
    "Admin init --check",
  );
  const initial = parseJson(result.stdout);
  assert(
    initial?.ownerConfigured === false
      && initial?.setupRequired === true
      && initial?.existingWorkspace === false
      && initial?.created === false,
    "Admin init --check reports fresh owner setup state.",
  );

  const created = await runChecked(
    "dotnet",
    [ADMIN_DLL, "init"],
    {
      env: cleanedHostEnv({
        SEREINWHILE_OWNER_USER_ID: OWNER,
        SEREINWHILE_DATABASE: connectionString(DATABASES.admin),
      }),
      input: `${CREDENTIAL}\n`,
    },
    "Admin init",
  );
  assert(!created.stdout.includes(CREDENTIAL) && !created.stderr.includes(CREDENTIAL),
    "Admin init never echoes the credential.");
  const createdBody = parseJson(created.stdout);
  assert(
    createdBody?.ownerConfigured === true
      && createdBody?.setupRequired === false
      && createdBody?.created === true,
    "Admin init creates the owner credential.",
  );
  const hash = await psql(
    `SELECT credential_hash FROM sereinwhile.owner_credential WHERE owner_user_id = '${OWNER}'`,
    DATABASES.admin,
  );
  assert(hash.startsWith("pbkdf2-sha256$600000$"), "The owner credential is PBKDF2-SHA256 hashed.");
  assert(!hash.includes(CREDENTIAL), "The owner credential hash does not contain the plaintext.");

  const repeated = await runChecked(
    "dotnet",
    [ADMIN_DLL, "init"],
    {
      env: cleanedHostEnv({
        SEREINWHILE_OWNER_USER_ID: OWNER,
        SEREINWHILE_DATABASE: connectionString(DATABASES.admin),
      }),
      input: "",
    },
    "Admin init repeat",
  );
  const repeatedBody = parseJson(repeated.stdout);
  assert(
    repeatedBody?.ownerConfigured === true
      && repeatedBody?.created === false
      && repeatedBody?.setupRequired === false,
    "Admin init is idempotent and preserves the existing owner credential.",
  );
  const checked = parseJson(
    (await runChecked(
      "dotnet",
      [ADMIN_DLL, "init", "--check"],
      {
        env: cleanedHostEnv({
          SEREINWHILE_OWNER_USER_ID: OWNER,
          SEREINWHILE_DATABASE: connectionString(DATABASES.admin),
        }),
      },
      "Admin init --check after create",
    )).stdout,
  );
  assert(checked?.ownerConfigured === true && checked?.setupRequired === false,
    "Admin init --check reports the configured owner.");
  pass("Admin CLI init checks/creates the hashed owner credential without echoing it");
}

async function phaseFreshSetup() {
  const port = await pickFreePort();
  const host = startHost(
    DATABASES.fresh,
    port,
    hostEnv(DATABASES.fresh, port, providerRouteEnv()),
  );
  try {
    await waitForHealth(host);
    const output = host.output();
    const setupCode = setupCodeFrom(output);
    assert(
      !output.includes(CREDENTIAL) && !output.includes(SECRET_VALUE),
      "Host output printed no credential or provider secret.",
    );
    assert(
      (output.split(setupCode).length - 1) === 1,
      "The one-time setup code is printed once to the Host console.",
    );
    pass("fresh Host prints a single one-time setup code and no secrets");

    const origin = `http://127.0.0.1:${port}`;
    const status = await request(host.baseUrl, "api/setup/status");
    assert(status.status === 200, `setup status returned ${status.status}`);
    assert(
      status.body?.setupRequired === true
        && status.body?.ownerConfigured === false
        && status.body?.existingWorkspace === false
        && status.body?.existingAgents === false
        && status.body?.authMode === "owner",
      "Fresh setup status reports setup required and an empty workspace.",
    );
    assert(
      status.body?.provider?.configured === true
        && status.body?.provider?.routeValid === true
        && status.body?.provider?.secretAvailable === true
        && status.body?.provider?.ready === true
        && status.body?.provider?.provider === "synthetic"
        && status.body?.provider?.model === "fixture-model"
        && status.body?.provider?.guidanceKey === "provider_ready",
      "Provider diagnostics report route/model/secret/readiness booleans.",
    );
    for (const forbidden of [ENDPOINT, SECRET_NAME, SECRET_VALUE, "http://127.0.0.1:1"]) {
      assert(!status.text.includes(forbidden), `setup status exposed '${forbidden}'`);
    }
    pass("public setup status is read-only and exposes no endpoint, key name or secret");

    for (const [method, path, body] of [
      ["GET", "api/roster"],
      ["GET", "api/auth/me"],
      ["POST", "api/setup/agent", {}],
    ]) {
      const denied = await request(host.baseUrl, path, { method, body });
      assert(denied.status === 401, `${method} ${path} without auth returned ${denied.status}`);
      assert(denied.body?.error === "Unauthorized", `${method} ${path} returned the wrong error`);
    }
    const crossOriginLogin = await request(host.baseUrl, "api/auth/login", {
      method: "POST",
      origin: "https://attacker.invalid",
      body: { credential: CREDENTIAL },
    });
    assert(crossOriginLogin.status === 403 && crossOriginLogin.body?.error === "OriginRejected",
      "cross-origin login is rejected");
    const crossOriginSetup = await request(host.baseUrl, "api/setup/complete", {
      method: "POST",
      origin: "https://attacker.invalid",
      body: { setupCode, credential: CREDENTIAL },
    });
    assert(crossOriginSetup.status === 403 && crossOriginSetup.body?.error === "OriginRejected",
      "cross-origin setup completion is rejected");
    pass("unauthenticated API access and cross-origin auth mutations fail closed");

    const wrongCode = await request(host.baseUrl, "api/setup/complete", {
      method: "POST",
      origin,
      body: { setupCode: "0".repeat(32), credential: CREDENTIAL },
    });
    assert(wrongCode.status === 400 && wrongCode.body?.error === "InvalidSetupCode",
      `wrong setup code returned ${wrongCode.status}`);
    assert(wrongCode.setCookies.length === 0, "failed setup set a cookie");

    const complete = await request(host.baseUrl, "api/setup/complete", {
      method: "POST",
      origin,
      body: { setupCode, credential: CREDENTIAL },
    });
    assert(complete.status === 200, `setup completion returned ${complete.status}`);
    assert(
      complete.body?.authenticated === true
        && complete.body?.authMode === "owner"
        && complete.body?.authMethod === "session"
        && complete.body?.ownerConfigured === true
        && complete.body?.setupRequired === false,
      "setup completion returns the owner session state.",
    );
    assert(!complete.text.includes(CREDENTIAL) && !complete.text.includes(setupCode),
      "setup completion leaked the credential or setup code");
    const firstCookie = sessionCookieFrom(complete);
    assertSessionCookieAttributes(firstCookie.header);

    const replay = await request(host.baseUrl, "api/setup/complete", {
      method: "POST",
      origin,
      body: { setupCode, credential: "another-owner-passphrase" },
    });
    assert(replay.status === 409 && replay.body?.error === "SetupAlreadyCompleted",
      "replaying setup completion fails closed");
    const afterSetupStatus = await request(host.baseUrl, "api/setup/status");
    assert(afterSetupStatus.body?.setupRequired === false
      && afterSetupStatus.body?.ownerConfigured === true,
    "setup status reports setup completed after credential creation.");
    pass("setup code exchange creates the owner credential and HttpOnly SameSite session");

    const me = await request(host.baseUrl, "api/auth/me", { cookie: firstCookie.cookie });
    assert(me.status === 200 && me.body?.authenticated === true && me.body?.authMethod === "session",
      "owner session cookie authenticates /api/auth/me");
    const rosterBefore = await request(host.baseUrl, "api/roster", { cookie: firstCookie.cookie });
    assert(rosterBefore.status === 200 && Array.isArray(rosterBefore.body?.agents)
      && rosterBefore.body.agents.length === 0,
    "the fresh authenticated roster is empty");

    const unknownField = await request(host.baseUrl, "api/setup/agent", {
      method: "POST",
      cookie: firstCookie.cookie,
      origin,
      body: { ownerUserId: "attacker", name: "Injected" },
    });
    assert(unknownField.status === 400, "first-Agent request rejects owner identity override");
    const created = await request(host.baseUrl, "api/setup/agent", {
      method: "POST",
      cookie: firstCookie.cookie,
      origin,
      body: {},
    });
    assert(created.status === 200, `first-Agent setup returned ${created.status}: ${created.text}`);
    assert(
      created.body?.name === "Lvy Ma"
        && created.body?.status === "Available"
        && created.body?.provider === "synthetic"
        && created.body?.model === "fixture-model"
        && created.body?.budgetLimitUnits === 100_000
        && Array.isArray(created.body?.grants)
        && created.body.grants.length === 1
        && created.body.grants[0]?.capability === "model.completion"
        && created.body.grants[0]?.operation === "invoke"
        && created.body.grants[0]?.revoked === false,
      "first Agent defaults to Lvy Ma, 100000 budget and an explicit model.completion grant.",
    );
    for (const forbidden of [SECRET_NAME, SECRET_VALUE, ENDPOINT, "secretKeyName", "ownerUserId"]) {
      assert(!created.text.includes(forbidden), `first-Agent response exposed '${forbidden}'`);
    }
    const rosterAfter = await request(host.baseUrl, "api/roster", { cookie: firstCookie.cookie });
    assert(
      rosterAfter.status === 200
        && rosterAfter.body?.agents?.length === 1
        && rosterAfter.body.agents[0]?.name === "Lvy Ma"
        && rosterAfter.body.agents[0]?.status === "Available",
      "the first Agent is persisted and visible in the owner roster.",
    );
    const budgetLimit = await psql(
      `SELECT limit_units FROM sereinwhile.agent_budget_allocation `
        + `WHERE owner_user_id = '${OWNER}' AND agent_id = '${created.body.agentId}' `
        + "AND category = 'UserInteraction'",
      DATABASES.fresh,
    );
    assert(budgetLimit === "100000", "the first Agent hard budget allocation is persisted.");
    const secondAgent = await request(host.baseUrl, "api/setup/agent", {
      method: "POST",
      cookie: firstCookie.cookie,
      origin,
      body: { name: "Second" },
    });
    assert(secondAgent.status === 409 && secondAgent.body?.error === "ExistingWorkspace",
      "first-Agent setup is closed once an Agent exists.");
    pass("owner-authenticated first-Agent setup is default-Lvy-Ma, explicit-grant and one-shot");

    const wrongLogin = await request(host.baseUrl, "api/auth/login", {
      method: "POST",
      origin,
      body: { credential: "wrong-owner-passphrase" },
    });
    assert(wrongLogin.status === 401 && wrongLogin.body?.error === "InvalidCredentials",
      "a wrong owner credential is rejected with a typed error");
    const login = await request(host.baseUrl, "api/auth/login", {
      method: "POST",
      origin,
      body: { credential: CREDENTIAL },
    });
    assert(login.status === 200 && login.body?.authenticated === true,
      "owner login establishes a session");
    const secondCookie = sessionCookieFrom(login);
    assertSessionCookieAttributes(secondCookie.header);
    assert(secondCookie.value !== firstCookie.value, "login issues a distinct session token");

    const logout = await request(host.baseUrl, "api/auth/logout", {
      method: "POST",
      cookie: secondCookie.cookie,
      origin,
    });
    assert(logout.status === 204, `logout returned ${logout.status}`);
    const deleted = await request(host.baseUrl, "api/auth/me", { cookie: secondCookie.cookie });
    assert(deleted.status === 401, "logout revokes the presented session");
    const stillValid = await request(host.baseUrl, "api/auth/me", { cookie: firstCookie.cookie });
    assert(stillValid.status === 200, "logout does not revoke other owner sessions");
    const unauthLogout = await request(host.baseUrl, "api/auth/logout", {
      method: "POST",
      origin,
    });
    assert(unauthLogout.status === 401, "unauthenticated logout fails closed");
    pass("login, logout, session revocation and /api/auth/me work through the cookie boundary");

    const hash = await psql(
      `SELECT credential_hash FROM sereinwhile.owner_credential WHERE owner_user_id = '${OWNER}'`,
      DATABASES.fresh,
    );
    assert(hash.startsWith("pbkdf2-sha256$600000$") && !hash.includes(CREDENTIAL),
      "the fresh database stores only the PBKDF2 credential hash.");
    const sessionHashes = await psql(
      "SELECT token_hash FROM sereinwhile.owner_session",
      DATABASES.fresh,
    );
    assert(sessionHashes.split(/\r?\n/).filter(Boolean).length === 1,
      "only the remaining active session row is stored.");
    assert(/^[0-9A-F]{64}$/m.test(sessionHashes), "session tokens are stored as SHA-256 hashes.");
    const leaked = await scanDatabaseFor(
      DATABASES.fresh,
      [CREDENTIAL, setupCode, firstCookie.value, secondCookie.value, SECRET_VALUE],
    );
    assert(leaked === 0, `the database contains ${leaked} plaintext credential/token/secret rows.`);
    pass("only credential/session hashes are persisted; no plaintext secret or setup code is stored");

    // Rate-limit the login endpoint at the end of this Host phase because the
    // per-address window then intentionally blocks further login attempts.
    let sawLimited = false;
    for (let attempt = 0; attempt < 25 && !sawLimited; attempt += 1) {
      const limited = await request(host.baseUrl, "api/auth/login", {
        method: "POST",
        origin,
        body: { credential: "x" },
      });
      assert(limited.setCookies.length === 0, "rate-limited login must not set a cookie");
      if (limited.status === 429) {
        assert(limited.body?.error === "TooManyRequests", "rate limit returns TooManyRequests");
        sawLimited = true;
      } else {
        assert(
          limited.status === 400 || limited.status === 401,
          `unexpected login failure status ${limited.status}`,
        );
      }
    }
    assert(sawLimited, "repeated login failures are rate limited with 429");
    const finalOutput = host.output();
    assert(
      (finalOutput.split(setupCode).length - 1) === 1,
      "the setup code is never logged again after startup.",
    );
    assert(!finalOutput.includes(CREDENTIAL) && !finalOutput.includes(SECRET_VALUE),
      "Host output contains no credential or provider secret after requests.");
    pass("failed login attempts are rate limited and the setup code is not logged again");
  } finally {
    await stopHost(host);
  }
}

async function phaseExistingProviderPending() {
  const database = DATABASES.existing;
  const create = await adminCli(database, [
    "create",
    "--agent-id", randomUUID(),
    "--command-id", "sw0055-existing-create",
    "--name", "Existing Agent",
    "--provider", "synthetic",
    "--model", "fixture-model",
    "--secret-key-name", SECRET_NAME,
    "--budget-limit", "555",
    "--expires-at", "2030-12-31T23:59:59Z",
  ]);
  assert(create.code === 0, `seeding the existing Agent failed: ${create.stderr}`);
  const seedList = await adminCli(database, ["list"]);
  const agentId = /^([0-9a-f-]{36})\s+Existing Agent/m.exec(seedList.stdout)?.[1];
  assert(agentId, "the seeded existing Agent id was not listed.");
  const resume = await adminCli(database, [
    "resume",
    "--agent", agentId,
    "--expected-version", "1",
    "--command-id", "sw0055-existing-resume",
  ]);
  assert(resume.code === 0, `resuming the seeded Agent failed: ${resume.stderr}`);

  const port = await pickFreePort();
  const host = startHost(database, port, hostEnv(database, port));
  try {
    await waitForHealth(host);
    const setupCode = setupCodeFrom(host.output());
    const origin = `http://127.0.0.1:${port}`;
    const status = await request(host.baseUrl, "api/setup/status");
    assert(
      status.status === 200
        && status.body?.setupRequired === true
        && status.body?.ownerConfigured === false
        && status.body?.existingWorkspace === true
        && status.body?.existingAgents === true,
      "existing workspace data is detected before owner setup.",
    );
    assert(
      status.body?.provider?.configured === false
        && status.body?.provider?.routeValid === false
        && status.body?.provider?.secretAvailable === false
        && status.body?.provider?.ready === false
        && status.body?.provider?.provider == null
        && status.body?.provider?.model == null
        && status.body?.provider?.guidanceKey === "provider_not_configured",
      "missing provider reports secret-free provider-pending diagnostics.",
    );
    assert(typeof status.body?.provider?.guidance === "string"
      && status.body.provider.guidance.length > 0,
    "provider-pending diagnostics include guidance.");
    for (const forbidden of [ENDPOINT, SECRET_NAME, SECRET_VALUE]) {
      assert(!status.text.includes(forbidden), `provider-pending status exposed '${forbidden}'`);
    }
    const denied = await request(host.baseUrl, "api/roster");
    assert(denied.status === 401, "existing workspace still requires owner auth");

    const complete = await request(host.baseUrl, "api/setup/complete", {
      method: "POST",
      origin,
      body: { setupCode, credential: CREDENTIAL },
    });
    assert(complete.status === 200, "owner credential setup still works with existing data");
    const cookie = sessionCookieFrom(complete).cookie;
    const roster = await request(host.baseUrl, "api/roster", { cookie });
    assert(
      roster.status === 200
        && roster.body?.agents?.length === 1
        && roster.body.agents[0]?.agentId === agentId
        && roster.body.agents[0]?.name === "Existing Agent"
        && roster.body.agents[0]?.status === "Available",
      "existing workspace data is preserved after owner setup.",
    );
    const statusAfter = await request(host.baseUrl, "api/setup/status");
    assert(
      statusAfter.body?.setupRequired === false
        && statusAfter.body?.ownerConfigured === true
        && statusAfter.body?.existingWorkspace === true
        && statusAfter.body?.provider?.ready === false,
      "setup completes while the provider remains pending.",
    );
    const blockedAgent = await request(host.baseUrl, "api/setup/agent", {
      method: "POST",
      cookie,
      origin,
      body: {},
    });
    assert(blockedAgent.status === 409 && blockedAgent.body?.error === "ExistingWorkspace",
      "first-Agent creation is skipped when workspace data already exists.");
    const rosterAfter = await request(host.baseUrl, "api/roster", { cookie });
    assert(rosterAfter.body?.agents?.length === 1, "existing Agent count is unchanged.");

    const conversation = await request(host.baseUrl, `api/agents/${agentId}/conversations`, {
      method: "POST",
      cookie,
      origin,
      body: { conversationId: randomUUID(), title: "Provider pending" },
    });
    assert(conversation.status === 200, "conversation creation succeeds in provider-pending state");
    const message = await request(
      host.baseUrl,
      `api/conversations/${conversation.body.conversationId}/messages`,
      {
        method: "POST",
        cookie,
        origin,
        body: { messageId: randomUUID(), text: "hello", idempotencyKey: randomUUID() },
      },
    );
    assert(message.status === 200 && message.text.includes('"type":"failed"'),
      "chat fails closed with a typed failure when the provider is pending.");
    assert(message.text.includes("ConfigurationUnavailable")
      && !message.text.includes('"type":"completed"'),
    "chat reports ConfigurationUnavailable with no completion.");
    pass("existing data is preserved, owner setup still completes and provider-pending chat fails closed");
  } finally {
    await stopHost(host);
  }
}

async function phaseDevNoAuth() {
  const port = await pickFreePort();
  const host = startHost(
    DATABASES.dev,
    port,
    hostEnv(DATABASES.dev, port, {
      ...providerRouteEnv(),
      SEREINWHILE_DEV_NO_AUTH: "1",
      SEREINWHILE_BOOTSTRAP_SCENARIO: "demo",
      SEREINWHILE_DEMO_INCLUDE_REVOKED: "1",
    }),
  );
  try {
    await waitForHealth(host);
    const output = host.output();
    assert(!output.includes("Owner setup is required"), "dev no-auth mode must not require owner setup.");
    assert(!/^[0-9A-F]{32}$/m.test(output), "dev no-auth mode must not print a setup code.");
    const origin = `http://127.0.0.1:${port}`;
    const roster = await request(host.baseUrl, "api/roster");
    assert(roster.status === 200 && Array.isArray(roster.body?.agents)
      && roster.body.agents.length >= 5,
    "the explicit dev no-auth demo stack still serves its roster without auth.");
    const status = await request(host.baseUrl, "api/setup/status");
    assert(
      status.status === 200
        && status.body?.setupRequired === false
        && status.body?.authMode === "dev-no-auth",
      "dev no-auth status is explicit and never asks for setup.",
    );
    const complete = await request(host.baseUrl, "api/setup/complete", {
      method: "POST",
      origin,
      body: { setupCode: "0".repeat(32), credential: CREDENTIAL },
    });
    assert(complete.status === 409 && complete.body?.error === "SetupDisabled",
      "dev no-auth mode disables setup completion.");
    const agent = await request(host.baseUrl, "api/setup/agent", {
      method: "POST",
      origin,
      body: {},
    });
    assert(agent.status === 409 && agent.body?.error === "SetupDisabled",
      "dev no-auth mode disables owner first-Agent setup.");
    const login = await request(host.baseUrl, "api/auth/login", {
      method: "POST",
      origin,
      body: { credential: CREDENTIAL },
    });
    assert(login.status === 409 && login.body?.error === "AuthDisabled",
      "dev no-auth mode disables owner login.");
    const me = await request(host.baseUrl, "api/auth/me");
    assert(me.status === 200 && me.body?.authenticated === true
      && me.body?.authMode === "dev-no-auth",
    "dev no-auth mode reports its explicit auth mode on /api/auth/me.");
    pass("explicit dev no-auth mode preserves the demo stack while setup/auth mutations stay closed");
  } finally {
    await stopHost(host);
  }
}

async function phaseDecisionBToken() {
  const token = "sw0055-decision-b-token-0123456789abcdef";
  const port = await pickFreePort();
  const host = startHost(
    DATABASES.token,
    port,
    hostEnv(DATABASES.token, port, {
      ...providerRouteEnv(),
      SEREINWHILE_ACCESS_TOKEN: token,
    }),
  );
  try {
    await waitForHealth(host);
    const setupCode = setupCodeFrom(host.output());
    const origin = `http://127.0.0.1:${port}`;
    const denied = await request(host.baseUrl, "api/roster");
    assert(denied.status === 401, "token profile still rejects unauthenticated API access");
    assert(
      /basic realm="sereinwhile"/i.test(denied.headers.get("www-authenticate") ?? ""),
      "decision-B token profile preserves the Basic challenge header.",
    );
    const bearer = await request(host.baseUrl, "api/roster", {
      headers: { authorization: `Bearer ${token}` },
    });
    assert(bearer.status === 200, "decision-B Bearer token remains accepted.");
    const basic = await request(host.baseUrl, "api/roster", {
      headers: {
        authorization: `Basic ${Buffer.from(`owner:${token}`).toString("base64")}`,
      },
    });
    assert(basic.status === 200, "decision-B Basic token remains accepted.");
    const me = await request(host.baseUrl, "api/auth/me", {
      headers: { authorization: `Bearer ${token}` },
    });
    assert(
      me.status === 200
        && me.body?.authenticated === true
        && me.body?.authMethod === "access-token"
        && me.body?.ownerConfigured === false
        && me.body?.setupRequired === true,
      "decision-B token /api/auth/me reports token auth and pending owner setup.",
    );
    const crossOrigin = await request(host.baseUrl, "api/setup/complete", {
      method: "POST",
      headers: { authorization: `Bearer ${token}` },
      origin: "https://attacker.invalid",
      body: { setupCode, credential: CREDENTIAL },
    });
    assert(crossOrigin.status === 403 && crossOrigin.body?.error === "OriginRejected",
      "decision-B token mutations still reject cross-origin requests.");
    const complete = await request(host.baseUrl, "api/setup/complete", {
      method: "POST",
      origin,
      body: { setupCode, credential: CREDENTIAL },
    });
    assert(complete.status === 200, "owner setup can complete alongside a configured access token.");
    const after = await request(host.baseUrl, "api/auth/me", {
      headers: { authorization: `Bearer ${token}` },
    });
    assert(after.body?.ownerConfigured === true && after.body?.setupRequired === false,
      "owner setup status updates while token auth remains compatible.");
    const logout = await request(host.baseUrl, "api/auth/logout", {
      method: "POST",
      headers: { authorization: `Bearer ${token}` },
      origin,
    });
    assert(logout.status === 204, "token-authenticated logout is accepted without disabling the token.");
    pass("decision-B Bearer/Basic token compatibility is preserved with owner session auth");
  } finally {
    await stopHost(host);
  }
}

async function main() {
  const unit = await runChecked(
    "dotnet",
    ["run", "--project", UNIT_PROJECT, "-c", "Release"],
    {},
    "SW-0055 unit checks",
  );
  for (const line of unit.stdout.split(/\r?\n/)) {
    if (line.startsWith("PASS ") || line.startsWith("SW-0055 ")) {
      console.log(line);
    }
  }

  const pgBin = resolvePgBin();
  await assertTools(pgBin);
  await runChecked(
    "dotnet",
    ["build", HOST_PROJECT, "-c", "Release", "--nologo"],
    {},
    "Host build",
  );
  await runChecked(
    "dotnet",
    ["build", ADMIN_PROJECT, "-c", "Release", "--nologo"],
    {},
    "Admin build",
  );

  baseDir = await mkdtemp(join(tmpdir(), "sw0055-"));
  assertDisposableDir(baseDir, { prefix: "sw0055-" });
  cluster = new PgCluster({ pgBin, baseDir });
  let started = false;
  try {
    await cluster.init();
    await cluster.start();
    started = true;
    for (const database of Object.values(DATABASES)) {
      await cluster.createDatabase(database);
    }

    await phaseAdminInit();
    await phaseFreshSetup();
    await phaseExistingProviderPending();
    await phaseDecisionBToken();
    await phaseDevNoAuth();

    await cluster.stop();
    const status = await cluster.status();
    if (status.timedOut || status.code !== PG_CTL_STATUS_STOPPED) {
      throw new Error(`SW-0055: cluster did not report stopped (exit ${status.code}).`);
    }
    const disposable = assertDisposableDir(baseDir, { prefix: "sw0055-" });
    await rm(disposable, { recursive: true, force: true });
    console.log("SW-0055 owner onboarding/auth/diagnostics/first-Agent checks passed.");
  } finally {
    for (const child of [...children]) {
      try {
        child.kill();
      } catch {
        // Already exited.
      }
    }
    if (started) {
      try {
        await cluster.stop();
      } catch (error) {
        console.error(`SW-0055: cluster stop failed: ${error.message}`);
      }
    }
    if (baseDir) {
      try {
        await rm(baseDir, { recursive: true, force: true });
      } catch (error) {
        console.error(`SW-0055: temp cleanup failed: ${error.message}`);
      }
    }
  }
}

main().catch((error) => {
  console.error(`SW-0055 failed: ${error instanceof Error ? error.stack ?? error.message : String(error)}`);
  process.exit(1);
});
