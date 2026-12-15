// SW-0061 real-Host browser runner.
// Builds the Host and Web client, creates a disposable PostgreSQL cluster,
// starts a loopback synthetic provider and the real Host with image input and
// reasoning-effort options enabled, runs the Playwright matrix, restarts only
// the Host to verify persisted image history, then stops and removes only the
// temp resources it created.

import { spawn } from "node:child_process";
import { existsSync } from "node:fs";
import { mkdtemp, readFile, rm } from "node:fs/promises";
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
const WEB = join(ROOT, "src", "Sereinwhile.MobileWeb");
const HOST_PROJECT = join(ROOT, "src", "Sereinwhile.Host", "Sereinwhile.Host.csproj");
const HOST_DLL = join(
  ROOT,
  "src",
  "Sereinwhile.Host",
  "bin",
  "Release",
  "net10.0",
  "Sereinwhile.Host.dll",
);
const PROVIDER = join(HERE, "synthetic-provider.mjs");
const VERIFY = join(HERE, "verify.py");
const SCREENSHOTS = join(HERE, "screenshots");
const DATABASE = "sw0061_browser";
const SECRET_VALUE = "synthetic-sw0061-browser-fixture-value";

function npmArgs(args) {
  const candidates = [
    process.env.npm_execpath,
    join(dirname(process.execPath), "node_modules", "npm", "bin", "npm-cli.js"),
    join(dirname(process.execPath), "..", "lib", "node_modules", "npm", "bin", "npm-cli.js"),
  ];
  const cli = candidates.find((value) => value?.endsWith(".js") && existsSync(value));
  return cli ? [cli, ...args] : args;
}

function run(command, args, { env, cwd = ROOT, timeout = 300_000 } = {}) {
  return new Promise((resolveRun, reject) => {
    const child = spawn(command, args, {
      shell: false,
      windowsHide: true,
      stdio: ["ignore", "pipe", "pipe"],
      env,
      cwd,
    });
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
      reject(error);
    });
    child.once("close", (code) => {
      clearTimeout(timer);
      resolveRun({ code: timedOut ? null : code, stdout, stderr, timedOut });
    });
  });
}

function assertRun(result, label) {
  if (result.timedOut || result.code !== 0) {
    const detail = result.stderr.trim() || result.stdout.trim() || "no output";
    throw new Error(
      `SW-0061: ${label} failed (${result.timedOut ? "timed out" : result.code}):\n${detail}`,
    );
  }
}

function startProcess(label, command, args, env) {
  const child = spawn(command, args, {
    shell: false,
    windowsHide: true,
    stdio: ["ignore", "pipe", "pipe"],
    env,
    cwd: ROOT,
  });
  child.stdout.on("data", (chunk) => {
    for (const line of String(chunk).split(/\r?\n/)) {
      if (line.startsWith("SW-0061")) {
        console.log(`[${label}] ${line}`);
      }
    }
  });
  child.stderr.on("data", (chunk) => {
    for (const line of String(chunk).split(/\r?\n/)) {
      if (line.length > 0 && !/password|secret|api[_-]?key/i.test(line)) {
        console.error(`[${label}] ${line}`);
      }
    }
  });
  return child;
}

async function stopProcess(child, label) {
  if (!child || child.exitCode !== null) {
    return;
  }
  child.kill();
  await new Promise((resolveStop) => {
    const timer = setTimeout(() => {
      child.kill("SIGKILL");
      resolveStop();
    }, 5000);
    child.once("close", () => {
      clearTimeout(timer);
      resolveStop();
    });
  });
  console.log(`SW-0061: stopped ${label}`);
}

async function waitForHealth(baseUrl) {
  const deadline = Date.now() + 60_000;
  while (Date.now() < deadline) {
    try {
      const response = await fetch(`${baseUrl}api/health`, { redirect: "error" });
      if (response.ok) {
        return;
      }
    } catch {
      // The Host is still starting.
    }
    await new Promise((resolveWait) => setTimeout(resolveWait, 250));
  }
  throw new Error("SW-0061: the Host did not become healthy.");
}

async function checkCapabilities(baseUrl) {
  const response = await fetch(`${baseUrl}api/chat/capabilities`, { redirect: "error" });
  if (!response.ok) {
    throw new Error(`SW-0061: capabilities returned ${response.status}.`);
  }
  const text = await response.text();
  const body = JSON.parse(text);
  if (
    body.imageInputEnabled !== true
    || body.maxImagesPerMessage !== 4
    || body.maxImageBytes !== 1_500_000
    || body.defaultReasoningEffort !== "medium"
    || body.effortOptions?.join(",") !== "low,medium,high"
  ) {
    throw new Error(`SW-0061: unexpected capabilities: ${text}`);
  }
  for (const forbidden of ["secretKeyName", "endpoint", "price", "ownerUserId", SECRET_VALUE]) {
    if (text.includes(forbidden)) {
      throw new Error(`SW-0061: capabilities exposed '${forbidden}'.`);
    }
  }
  console.log("PASS  chat capabilities expose bounded image/effort controls without secrets");
}

async function checkProviderCapture(capturePath) {
  const capture = JSON.parse(await readFile(capturePath, "utf8"));
  if (!Number.isInteger(capture.count) || capture.count < 4) {
    throw new Error(`SW-0061: expected at least four provider requests, got ${capture.count}.`);
  }
  const requests = Array.isArray(capture.requests) ? capture.requests : [];
  const highWithImage = requests.filter(
    (request) =>
      request?.reasoningEffort === "high"
      && Array.isArray(request.imageUrls)
      && request.imageUrls.length === 1
      && request.imageUrls[0].mediaType === "image/png",
  );
  if (highWithImage.length < 4) {
    throw new Error(
      `SW-0061: expected four high-effort image requests, got ${highWithImage.length}.`,
    );
  }
  const raw = JSON.stringify(capture);
  if (raw.includes(SECRET_VALUE)) {
    throw new Error("SW-0061: provider capture contains the host secret.");
  }
  console.log(
    `PASS  provider received ${highWithImage.length} high-effort image requests without secrets`,
  );
}

function pythonCommand() {
  return process.env.SW0061_PYTHON ?? "py";
}

function pythonArgs(extra) {
  const command = pythonCommand();
  return command.toLowerCase().endsWith("py")
    ? ["-3", VERIFY, ...extra]
    : [VERIFY, ...extra];
}

async function main() {
  const pgBin = resolvePgBin();
  await assertTools(pgBin);

  console.log("SW-0061: building Host and Web client");
  assertRun(await run("dotnet", ["build", HOST_PROJECT, "-c", "Release"]), "Host build");
  const npm = npmArgs(["run", "build"]);
  assertRun(await run(process.execPath, npm, { cwd: WEB }), "Web build");

  const hostPort = await pickFreePort();
  const providerPort = await pickFreePort();
  const baseUrl = `http://127.0.0.1:${hostPort}/`;
  const baseDir = await mkdtemp(join(tmpdir(), "sw0061-browser-"));
  const cluster = new PgCluster({ pgBin, baseDir });
  const resumeFile = join(baseDir, "resume.json");
  const capturePath = join(baseDir, "provider-capture.json");
  let provider;
  let host;
  let cleaned = false;

  try {
    await cluster.init();
    await cluster.start();
    await cluster.createDatabase(DATABASE);
    const connectionString =
      `Host=127.0.0.1;Port=${cluster.port};Database=${DATABASE};` +
      `Username=${cluster.superuser};Password=${cluster.password};` +
      "SSL Mode=Disable;Pooling=false;Timeout=15;Command Timeout=30";

    provider = startProcess(
      "provider",
      process.execPath,
      [PROVIDER],
      sanitizedEnv({
        SW0061_PROVIDER_PORT: String(providerPort),
        SW0061_PROVIDER_CAPTURE: capturePath,
      }),
    );
    await new Promise((resolveWait) => setTimeout(resolveWait, 500));

    const hostEnv = sanitizedEnv({
      SEREINWHILE_OWNER_USER_ID: "owner-sw0061-browser",
      SEREINWHILE_DATABASE: connectionString,
      SEREINWHILE_BIND_ADDRESS: "127.0.0.1",
      SEREINWHILE_PORT: String(hostPort),
      SEREINWHILE_WEB_ROOT: join(WEB, "dist"),
      SEREINWHILE_PROVIDER: "openai-compatible",
      SEREINWHILE_MODEL: "fixture-model",
      SEREINWHILE_SECRET_KEY_NAME: "SEREINWHILE_SW0061_BROWSER_API_KEY",
      SEREINWHILE_ENDPOINT: `http://127.0.0.1:${providerPort}/v1/chat/completions`,
      SEREINWHILE_PRICE_INPUT_UNITS_PER_MILLION: "1000000",
      SEREINWHILE_PRICE_OUTPUT_UNITS_PER_MILLION: "2000000",
      SEREINWHILE_MAX_OUTPUT_TOKENS: "100",
      SEREINWHILE_DEADLINE_SECONDS: "30",
      SEREINWHILE_DEV_NO_AUTH: "1",
      SEREINWHILE_BOOTSTRAP_SCENARIO: "demo",
      SEREINWHILE_IMAGE_INPUT: "1",
      SEREINWHILE_REASONING_EFFORT: "medium",
      SEREINWHILE_EFFORT_OPTIONS: "low,medium,high",
      SEREINWHILE_SW0061_BROWSER_API_KEY: SECRET_VALUE,
    });

    console.log("SW-0061: starting the real Host");
    host = startProcess("host", "dotnet", [HOST_DLL], hostEnv);
    await waitForHealth(baseUrl);
    await checkCapabilities(baseUrl);

    const browserEnv = sanitizedEnv({
      SW0061_BASE_URL: baseUrl,
      SW0061_SCREENSHOTS: SCREENSHOTS,
      SW0061_RESUME_FILE: resumeFile,
    });
    console.log("SW-0061: browser matrix");
    const matrix = await run(pythonCommand(), pythonArgs(["--phase", "matrix"]), {
      env: browserEnv,
      timeout: 600_000,
    });
    process.stdout.write(matrix.stdout);
    process.stderr.write(matrix.stderr);
    assertRun(matrix, "browser matrix");
    await checkProviderCapture(capturePath);

    console.log("SW-0061: restarting only the Host");
    await stopProcess(host, "Host");
    host = startProcess("host", "dotnet", [HOST_DLL], hostEnv);
    await waitForHealth(baseUrl);

    console.log("SW-0061: persisted image history after Host restart");
    const resume = await run(pythonCommand(), pythonArgs(["--phase", "resume"]), {
      env: browserEnv,
      timeout: 300_000,
    });
    process.stdout.write(resume.stdout);
    process.stderr.write(resume.stderr);
    assertRun(resume, "resume verification");

    await stopProcess(host, "Host");
    host = undefined;
    await stopProcess(provider, "synthetic provider");
    provider = undefined;
    await cluster.stop();
    const status = await cluster.status();
    if (status.timedOut || status.code !== PG_CTL_STATUS_STOPPED) {
      throw new Error(
        `SW-0061: cluster did not report stopped after cleanup (exit ${status.timedOut ? "timeout" : status.code}).`,
      );
    }

    const disposable = assertDisposableDir(baseDir, { prefix: "sw0061-browser-" });
    await rm(disposable, { recursive: true, force: true });
    cleaned = true;
    console.log("SW-0061: disposable cluster stopped and removed");
    console.log("SW-0061 browser checks passed.");
  } finally {
    if (!cleaned) {
      await stopProcess(host, "Host");
      await stopProcess(provider, "synthetic provider");
      try {
        await cluster.stop();
      } catch (error) {
        console.error(
          `SW-0061: cleanup stop failed; leaving ${baseDir} for inspection: ${error.message}`,
        );
      }
    }
  }
}

main().catch((error) => {
  console.error(error instanceof Error ? error.stack ?? error.message : String(error));
  process.exit(1);
});
