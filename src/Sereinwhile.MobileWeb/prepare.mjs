// SW-0006/SW-0062 preparation: verify every pinned beUI source file and theme
// hash, then write only those files into a fresh vendor/. An existing vendor/
// is re-verified instead of overwritten so a stale checkout cannot be built.

import { createHash } from "node:crypto";
import { mkdir, readFile, readdir, writeFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";

const SCRIPT_DIR = fileURLToPath(new URL(".", import.meta.url));
const PINS_PATH = path.join(SCRIPT_DIR, "registry-pins.json");
const VENDOR_DIR = path.join(SCRIPT_DIR, "vendor");
const REGISTRIES = [
  { url: "https://beui.dev/r/prompt-input", slug: "prompt-input" },
  { url: "https://beui.dev/r/input", slug: "input" },
  { url: "https://beui.dev/r/card", slug: "card" },
];
const THEME_URL = "https://beui.dev/theme.css";
const TIMEOUT_MS = 20_000;

const sha256 = (bytes) => createHash("sha256").update(bytes).digest("hex");
const fail = (message) => {
  throw new Error(message);
};
const isSafePinPath = (file) =>
  typeof file === "string" &&
  !/[\\\0]/.test(file) &&
  !/^[A-Za-z]:/.test(file) &&
  path.posix.normalize(file) === file &&
  file.split("/").every((part) => part && part !== "." && part !== "..");

async function fetchBytes(url, accept) {
  let lastError;
  for (let attempt = 0; attempt < 3; attempt += 1) {
    const response = await fetch(url, {
      redirect: "error",
      signal: AbortSignal.timeout(TIMEOUT_MS),
      headers: { accept },
    }).catch((error) => {
      lastError = error;
      return null;
    });
    if (response === null) {
      if (attempt < 2) {
        await new Promise((resolve) => setTimeout(resolve, 500 * (attempt + 1)));
      }
      continue;
    }
    if (!response.ok) fail(`HTTP ${response.status} for ${url}`);
    return new Uint8Array(
      await response
        .arrayBuffer()
        .catch((error) => fail(`Cannot read ${url}: ${error.message}`)),
    );
  }
  fail(`Request failed for ${url}: ${lastError?.message ?? "unknown error"}`);
}

async function readPins() {
  const text = await readFile(PINS_PATH, "utf8").catch((error) =>
    fail(`Pins unreadable: ${error.message}`),
  );
  const data = JSON.parse(text);
  if (data === null || typeof data !== "object" || Array.isArray(data)) {
    fail("Pins must be an object");
  }
  const pins = new Map();
  for (const [file, digest] of Object.entries(data)) {
    if (!isSafePinPath(file) || typeof digest !== "string") {
      fail(`Invalid pin: ${file}`);
    }
    if ([...pins.keys()].some((key) => key.toLowerCase() === file.toLowerCase())) {
      fail(`Duplicate pin: ${file}`);
    }
    pins.set(file, digest.toLowerCase());
  }
  if (pins.size === 0) fail("Pins are empty");
  return pins;
}

async function collectPinnedFiles(pins) {
  const files = new Map();
  for (const { url, slug } of REGISTRIES) {
    const registry = JSON.parse(
      new TextDecoder("utf-8", { fatal: true }).decode(
        await fetchBytes(url, "application/json"),
      ),
    );
    if (!registry || registry.slug !== slug || !Array.isArray(registry.files)) {
      fail(`Registry must describe ${slug} and contain a files array`);
    }
    for (const entry of registry.files) {
      if (!pins.has(entry?.path)) continue;
      if (typeof entry.content !== "string") {
        fail(`Bad registry entry: ${entry.path}`);
      }
      const bytes = Buffer.from(entry.content, "utf8");
      const existing = files.get(entry.path);
      if (existing && !existing.equals(bytes)) {
        fail(`Conflicting registry content for pinned file: ${entry.path}`);
      }
      files.set(entry.path, bytes);
    }
  }
  if (pins.has("theme.css")) {
    files.set("theme.css", Buffer.from(await fetchBytes(THEME_URL, "text/css,*/*;q=0.1")));
  }
  for (const [file, digest] of pins) {
    const bytes = files.get(file);
    if (!bytes || sha256(bytes) !== digest) {
      fail(`Missing or mismatched pinned file: ${file}`);
    }
  }
  return files;
}

async function verifyExistingVendor(pins) {
  for (const [file, digest] of pins) {
    const target = path.join(VENDOR_DIR, ...file.split("/"));
    const bytes = await readFile(target).catch((error) =>
      fail(`Missing vendored file ${file}: ${error.message}`),
    );
    if (sha256(bytes) !== digest) fail(`Vendored file mismatch: ${file}`);
  }
  console.log(`Verified ${pins.size} pinned files in ${VENDOR_DIR}`);
}

try {
  const pins = await readPins();
  const existing = await readdir(VENDOR_DIR)
    .then(() => true)
    .catch(() => false);
  if (existing) {
    await verifyExistingVendor(pins);
  } else {
    const files = await collectPinnedFiles(pins);
    await mkdir(VENDOR_DIR).catch((error) =>
      fail(`Cannot create ${VENDOR_DIR}: ${error.message}`),
    );
    for (const [file, bytes] of [...files].sort(([a], [b]) => a.localeCompare(b))) {
      const target = path.join(VENDOR_DIR, ...file.split("/"));
      await mkdir(path.dirname(target), { recursive: true }).catch((error) =>
        fail(`Cannot create ${path.dirname(target)}: ${error.message}`),
      );
      await writeFile(target, bytes, { flag: "wx" }).catch((error) =>
        fail(`Cannot write ${target}: ${error.message}`),
      );
      console.log(`Wrote ${file}`);
    }
    console.log(`Wrote ${files.size} verified files to ${VENDOR_DIR}`);
  }
} catch (error) {
  console.error(`prepare: ${error.message}`);
  process.exitCode = 1;
}
