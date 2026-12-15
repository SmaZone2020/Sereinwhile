// Aggregate deterministic backend contract runner. Requires PostgreSQL tools
// (PG_BIN or a standard local installation); pass --allow-missing-postgres to
// report PG-dependent runners as Not Run when the host has no PostgreSQL
// binaries. No Docker, browser, live provider or network service is used.

import { spawnSync } from "node:child_process";
import { existsSync, readdirSync } from "node:fs";
import { dirname, isAbsolute, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const root = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const allowMissing = process.argv.includes("--allow-missing-postgres");
const runners = [
  { id: "SW-0058", path: join(root, "tests", "contracts", "SW-0058", "runner.mjs") },
  { id: "SW-0057", path: join(root, "tests", "contracts", "SW-0057", "runner.mjs") },
  { id: "SW-0056", path: join(root, "tests", "contracts", "SW-0056", "runner.mjs") },
  { id: "SW-0055", path: join(root, "tests", "contracts", "SW-0055", "runner.mjs") },
];

function hasPostgresTools(dir) {
  const suffix = process.platform === "win32" ? ".exe" : "";
  return ["initdb", "pg_ctl", "psql"].every((tool) => existsSync(join(dir, tool + suffix)));
}

function safeSubdirs(dir) {
  try {
    return readdirSync(dir, { withFileTypes: true })
      .filter((entry) => entry.isDirectory())
      .map((entry) => entry.name);
  } catch {
    return [];
  }
}

function semanticDescending(a, b) {
  return b.localeCompare(a, undefined, { numeric: true });
}

function discoverPostgres() {
  const checked = [];
  const consider = (dir) => {
    if (!dir || !isAbsolute(dir)) {
      return null;
    }
    checked.push(dir);
    return hasPostgresTools(dir) ? dir : null;
  };

  if (process.env.PG_BIN) {
    const result = consider(process.env.PG_BIN);
    if (!result) {
      throw new Error(`PG_BIN is set to "${process.env.PG_BIN}" but it does not contain initdb, pg_ctl and psql.`);
    }
    return result;
  }

  if (process.platform === "win32") {
    for (const base of [
      "C:\\Program Files\\PostgreSQL",
      "C:\\Program Files (x86)\\PostgreSQL",
    ]) {
      for (const version of safeSubdirs(base).sort(semanticDescending)) {
        const found = consider(join(base, version, "bin"));
        if (found) {
          return found;
        }
      }
    }
  } else {
    for (const version of safeSubdirs("/usr/lib/postgresql").sort(semanticDescending)) {
      const found = consider(join("/usr/lib/postgresql", version, "bin"));
      if (found) {
        return found;
      }
    }
    for (const name of safeSubdirs("/usr/local")
      .filter((entry) => entry.startsWith("pgsql-"))
      .sort(semanticDescending)) {
      const found = consider(join("/usr/local", name, "bin"));
      if (found) {
        return found;
      }
    }
    const local = consider("/usr/local/pgsql/bin");
    if (local) {
      return local;
    }

    for (const parent of ["/opt/homebrew/opt", "/usr/local/opt"]) {
      for (const name of safeSubdirs(parent).filter((entry) => entry.startsWith("postgresql")).sort(semanticDescending)) {
        const found = consider(join(parent, name, "bin"));
        if (found) {
          return found;
        }
      }
    }

    const pgConfig = spawnSync("pg_config", ["--bindir"], {
      encoding: "utf8",
      shell: false,
      windowsHide: true,
      timeout: 10_000,
    });
    if (pgConfig.status === 0) {
      const found = consider(pgConfig.stdout.trim());
      if (found) {
        return found;
      }
    }
  }

  return { missing: checked };
}

const found = discoverPostgres();
if (typeof found !== "string") {
  console.error(
    "PostgreSQL tools (initdb, pg_ctl, psql) were not found. Set PG_BIN to the absolute PostgreSQL bin directory.",
  );
  if (found.missing.length > 0) {
    console.error(`Checked: ${found.missing.join(", ")}`);
  }
  if (allowMissing) {
    for (const runner of runners) {
      console.log(`NOT RUN  ${runner.id}: PostgreSQL tools are unavailable on this host.`);
    }
    process.exit(0);
  }
  process.exit(1);
}

console.log(`[backend-contracts] PG_BIN=${found}`);
const started = Date.now();
for (const runner of runners) {
  console.log(`\n[backend-contracts] ${runner.id}`);
  const result = spawnSync(process.execPath, [runner.path], {
    cwd: root,
    stdio: "inherit",
    env: { ...process.env, PG_BIN: found },
    timeout: 600_000,
  });
  if (result.error) {
    throw result.error;
  }
  if (result.status !== 0) {
    console.error(`[backend-contracts] failed: ${runner.id} (exit ${result.status ?? "unknown"})`);
    process.exit(result.status ?? 1);
  }
}

console.log(`\n[backend-contracts] all selected runners passed (${((Date.now() - started) / 1000).toFixed(1)}s)`);
