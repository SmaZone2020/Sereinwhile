// SW-0017 disposable PostgreSQL cluster lifecycle.
// Node builtins only. No shell (spawn with shell:false), no inherited PG*
// environment variables, and no secrets in command arguments or logs.
// Every tool runs under a timeout. Only `pg_ctl start` is spawned with
// stdio ignored, because on Windows the postmaster inherits the parent's pipe
// handles. The ephemeral password reaches client tools only.
// Windows-primary but cross-platform.

import { spawn } from "node:child_process";
import { randomBytes } from "node:crypto";
import { stat, rm, writeFile, readFile } from "node:fs/promises";
import { basename, isAbsolute, join, relative, resolve } from "node:path";
import { tmpdir } from "node:os";
import { createServer } from "node:net";

const TOOL_NAMES =
  process.platform === "win32"
    ? { initdb: "initdb.exe", pgCtl: "pg_ctl.exe", psql: "psql.exe" }
    : { initdb: "initdb", pgCtl: "pg_ctl", psql: "psql" };

const PORT_MIN = 20000;
const PORT_MAX = 60000;
const TOOL_TIMEOUT_MS = 60_000;
const TERMINATION_GRACE_MS = 5_000;
const PG_CTL_STATUS_RUNNING = 0;
export const PG_CTL_STATUS_STOPPED = 3;
const DATABASE_NAME = /^[a-z][a-z0-9_]{0,62}$/;

export function resolvePgBin() {
  const dir = process.env.PG_BIN;
  if (!dir) {
    throw new Error(
      "SW-0017: process.env.PG_BIN is required and must be the absolute path to the PostgreSQL tool directory (initdb, pg_ctl, psql).",
    );
  }
  if (!isAbsolute(dir)) {
    throw new Error(`SW-0017: PG_BIN must be an absolute path, got "${dir}".`);
  }
  return {
    dir,
    initdb: join(dir, TOOL_NAMES.initdb),
    pgCtl: join(dir, TOOL_NAMES.pgCtl),
    psql: join(dir, TOOL_NAMES.psql),
  };
}

async function isFile(path) {
  try {
    return (await stat(path)).isFile();
  } catch (err) {
    if (err.code === "ENOENT") return false;
    throw err;
  }
}

export async function assertTools(pgBin) {
  const missing = [];
  for (const [name, path] of Object.entries(pgBin)) {
    if (name === "dir") continue;
    if (!(await isFile(path))) missing.push(path);
  }
  if (missing.length > 0) {
    throw new Error(`SW-0017: PostgreSQL tools missing in PG_BIN: ${missing.join(", ")}`);
  }
}

export function assertDisposableDir(dir, { prefix = "sw0013-", root = tmpdir() } = {}) {
  if (typeof dir !== "string" || dir.length === 0) {
    throw new Error("SW-0017: refusing cleanup of an empty path.");
  }
  if (!isAbsolute(dir)) {
    throw new Error(`SW-0017: refusing cleanup of a non-absolute path "${dir}".`);
  }
  const resolvedRoot = resolve(root);
  const resolvedDir = resolve(dir);
  const rel = relative(resolvedRoot, resolvedDir);
  if (rel === "" || rel.startsWith("..") || isAbsolute(rel)) {
    throw new Error(`SW-0017: refusing cleanup of "${resolvedDir}": it is not strictly inside ${resolvedRoot}.`);
  }
  if (!basename(resolvedDir).startsWith(prefix)) {
    throw new Error(`SW-0017: refusing cleanup of "${resolvedDir}": the name must start with "${prefix}".`);
  }
  return resolvedDir;
}

export function randomPassword(bytes = 18) {
  return randomBytes(bytes).toString("base64url");
}

function assertDatabaseName(name) {
  if (typeof name !== "string" || !DATABASE_NAME.test(name)) {
    throw new Error(`SW-0017: invalid database name "${String(name)}"; expected ${DATABASE_NAME}.`);
  }
}

function portFree(port) {
  return new Promise((resolveFree) => {
    const server = createServer();
    server.once("error", () => resolveFree(false));
    server.listen(port, "127.0.0.1", () => server.close(() => resolveFree(true)));
  });
}

export async function pickFreePort() {
  for (let i = 0; i < 50; i += 1) {
    const port = PORT_MIN + (randomBytes(2).readUInt16BE(0) % (PORT_MAX - PORT_MIN + 1));
    if (await portFree(port)) return port;
  }
  throw new Error("SW-0017: could not find a free loopback port.");
}

export function sanitizedEnv(overrides = {}) {
  const env = {};
  for (const [key, value] of Object.entries(process.env)) {
    if (/^PG/i.test(key)) continue;
    env[key] = value;
  }
  Object.assign(env, overrides);
  return env;
}

function spawnTool(exe, args, { env, capture = true, timeoutMs = TOOL_TIMEOUT_MS } = {}) {
  const tool = basename(exe);
  const child = spawn(exe, args, {
    shell: false,
    windowsHide: true,
    stdio: capture ? ["ignore", "pipe", "pipe"] : "ignore",
    env: env ?? sanitizedEnv(),
  });
  let stdout = "";
  let stderr = "";
  let timedOut = false;
  let timer = null;
  let graceTimer = null;
  let settled = false;

  if (capture) {
    child.stdout.on("data", (chunk) => {
      stdout += chunk;
    });
    child.stderr.on("data", (chunk) => {
      stderr += chunk;
    });
  }

  const note = (message) => {
    stderr = stderr.length > 0 ? `${stderr}\n${message}` : message;
  };

  const settle = () => {
    settled = true;
    if (timer) clearTimeout(timer);
    if (graceTimer) clearTimeout(graceTimer);
  };

  const done = new Promise((resolveDone, reject) => {
    child.once("error", (err) => {
      if (settled) return;
      settle();
      reject(err);
    });
    child.once("close", (code) => {
      if (settled) return;
      settle();
      resolveDone({ code: timedOut && code === 0 ? null : code, stdout, stderr, timedOut });
    });
    if (timeoutMs > 0) {
      timer = setTimeout(() => {
        if (settled) return;
        timedOut = true;
        note(`SW-0017: ${tool} timed out after ${timeoutMs} ms and was terminated.`);
        child.kill();
        graceTimer = setTimeout(() => {
          if (settled) return;
          note(
            `SW-0017: ${tool} did not exit within ${TERMINATION_GRACE_MS} ms ` +
              "of the termination request; its state is unknown.",
          );
          child.stdout?.destroy();
          child.stderr?.destroy();
          child.unref();
          settle();
          resolveDone({ code: null, stdout, stderr, timedOut: true });
        }, TERMINATION_GRACE_MS);
      }, timeoutMs);
    }
  });

  return { child, done };
}

export function run(exe, args, { env, stdio = "capture", timeoutMs = TOOL_TIMEOUT_MS } = {}) {
  if (stdio !== "capture" && stdio !== "ignore") {
    throw new Error(`SW-0017: unsupported run stdio mode "${String(stdio)}"; expected "capture" or "ignore".`);
  }
  return spawnTool(exe, args, { env, capture: stdio === "capture", timeoutMs }).done;
}

function failed({ code, timedOut }) {
  return timedOut || code !== 0;
}

function exitSummary({ code, timedOut }) {
  return timedOut ? "timed out" : `${code}`;
}

async function readLog(file) {
  try {
    return await readFile(file, "utf8");
  } catch (err) {
    if (err.code === "ENOENT") return "";
    throw err;
  }
}

export class PgCluster {
  constructor({ pgBin, baseDir }) {
    this.pgBin = pgBin;
    this.baseDir = baseDir;
    this.dataDir = join(baseDir, "data");
    this.logFile = join(baseDir, "postgres.log");
    this.password = randomPassword();
    this.superuser = "postgres";
    this.database = "postgres";
    this.port = 0;
    this.initialized = false;
    this.started = false;
  }

  _clientEnv() {
    return sanitizedEnv({ PGPASSWORD: this.password });
  }

  _psqlArgs(database, ...extra) {
    assertDatabaseName(database);
    return [
      "-X",
      "-w",
      "-v",
      "ON_ERROR_STOP=1",
      "-h",
      "127.0.0.1",
      "-p",
      String(this.port),
      "-U",
      this.superuser,
      "-d",
      database,
      ...extra,
    ];
  }

  async init() {
    const pwFile = join(this.baseDir, "pwfile.tmp");
    await writeFile(pwFile, `${this.password}\n`, { mode: 0o600 });
    try {
      const res = await run(
        this.pgBin.initdb,
        [
          "-D",
          this.dataDir,
          "--locale=C",
          "--encoding=UTF8",
          "--auth=scram-sha-256",
          "-U",
          this.superuser,
          "--pwfile",
          pwFile,
        ],
        { env: sanitizedEnv() },
      );
      if (failed(res)) {
        throw new Error(`SW-0017: initdb failed (${exitSummary(res)}):\n${res.stderr}`);
      }
    } finally {
      await rm(pwFile, { force: true });
    }
    this.initialized = true;
  }

  async start() {
    if (!this.initialized) {
      throw new Error("SW-0017: refusing to start before initdb has completed.");
    }
    if (this.started) return;
    this.port = await pickFreePort();
    const opts = `-p ${this.port} -c listen_addresses=127.0.0.1`;
    const outcome = await run(
      this.pgBin.pgCtl,
      ["-D", this.dataDir, "-l", this.logFile, "-o", opts, "-w", "start"],
      { env: sanitizedEnv(), stdio: "ignore" },
    );
    if (failed(outcome)) {
      let log;
      try {
        log = await readLog(this.logFile);
      } catch (err) {
        log = `<server log unreadable: ${err.message}>`;
      }
      let cleanupNote = "";
      let status = null;
      try {
        status = await this.status();
      } catch (err) {
        cleanupNote = `\npg_ctl status after the failed start also failed: ${err.message}`;
      }
      if (status && status.timedOut) {
        cleanupNote += `\npg_ctl status after the failed start timed out:\n${status.stderr}`;
      }
      if (status && status.code === PG_CTL_STATUS_RUNNING) {
        const stopped = await run(
          this.pgBin.pgCtl,
          ["-D", this.dataDir, "-m", "immediate", "-w", "stop"],
          { env: sanitizedEnv() },
        );
        cleanupNote = failed(stopped)
          ? `\npg_ctl stop after the failed start also failed (${exitSummary(stopped)}):\n${stopped.stderr}`
          : "\npg_ctl stop after the failed start succeeded.";
      }
      throw new Error(
        `SW-0017: pg_ctl start failed (${exitSummary(outcome)}); server log ${this.logFile}:\n${log}${cleanupNote}`,
      );
    }
    this.started = true;
  }

  async stop() {
    if (!this.started) return;
    const res = await run(
      this.pgBin.pgCtl,
      ["-D", this.dataDir, "-m", "fast", "-w", "stop"],
      { env: sanitizedEnv() },
    );
    if (failed(res)) {
      throw new Error(`SW-0017: pg_ctl stop failed (${exitSummary(res)}):\n${res.stderr}`);
    }
    this.started = false;
  }

  async status() {
    return run(this.pgBin.pgCtl, ["-D", this.dataDir, "status"], { env: sanitizedEnv() });
  }

  async restart() {
    await this.stop();
    await this.start();
  }

  async psql(sql, { expectZero = true, quiet = false, database = this.database } = {}) {
    const args = this._psqlArgs(database, ...(quiet ? ["-A", "-t", "-q"] : []), "-c", sql);
    const res = await run(this.pgBin.psql, args, { env: this._clientEnv() });
    if (expectZero && failed(res)) {
      throw new Error(`SW-0017: psql failed (${exitSummary(res)}):\n${res.stderr}`);
    }
    return { code: res.code, stdout: res.stdout, stderr: res.stderr, timedOut: res.timedOut };
  }

  async createDatabase(name) {
    assertDatabaseName(name);
    const res = await this.psql(`CREATE DATABASE ${name}`, { database: "postgres", expectZero: false });
    if (failed(res)) {
      throw new Error(`SW-0017: CREATE DATABASE ${name} failed (${exitSummary(res)}):\n${res.stderr}`);
    }
  }
}
