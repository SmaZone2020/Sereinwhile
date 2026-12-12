import { createHash } from "node:crypto";
import { readFile, stat } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = fileURLToPath(new URL(".", import.meta.url));
const DIST = path.join(ROOT, "dist");
const VENDOR = path.join(ROOT, "vendor");

const sha256 = (bytes) =>
  createHash("sha256").update(bytes).digest("hex").toUpperCase();

const html = await readFile(path.join(DIST, "index.html"), "utf8");
if (!html.includes("viewport-fit=cover")) {
  throw new Error("dist/index.html lost viewport-fit=cover");
}
if (!html.includes("interactive-widget=resizes-content")) {
  throw new Error("dist/index.html lost interactive-widget=resizes-content");
}
if (/(?:src|href)\s*=\s*["']https?:/i.test(html)) {
  throw new Error("dist/index.html contains an external asset URL");
}

const viteScript =
  /<script\b(?=[^>]*\stype\s*=\s*(["'])module\1)(?=[^>]*\ssrc\s*=\s*(["'])(\/assets\/[A-Za-z0-9_-][A-Za-z0-9._-]*\.js)\2)[^>]*>/i;
const scriptMatch = html.match(viteScript);
if (!scriptMatch) throw new Error("No Vite module entry script found");
const script = path.join(DIST, scriptMatch[3].slice(1));
const scriptInfo = await stat(script);
if (!scriptInfo.isFile() || scriptInfo.size === 0) {
  throw new Error("Expected a nonempty Vite entry file");
}

const pins = JSON.parse(await readFile(path.join(ROOT, "registry-pins.json"), "utf8"));
const pinEntries = Object.entries(pins);
if (pinEntries.length === 0) throw new Error("No registry pins recorded");
for (const [file, digest] of pinEntries) {
  const bytes = await readFile(path.join(VENDOR, ...file.split("/")));
  if (sha256(bytes) !== digest) throw new Error(`Vendored file mismatch: ${file}`);
}

console.log(
  `Verified ${pinEntries.length} pinned files and the Vite entry (${scriptInfo.size} bytes).`,
);
