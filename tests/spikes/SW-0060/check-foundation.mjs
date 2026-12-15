// SW-0060/SW-0073 offline foundation checks: approved tokens, contrast
// records, strict locale parity/duplicates/references, supported locale
// metadata and built asset budgets.

import { readdir, readFile } from "node:fs/promises";
import { gzipSync } from "node:zlib";
import path from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
  "..",
  "..",
);
const WEB = path.join(ROOT, "src", "Sereinwhile.MobileWeb");

const fail = (message) => {
  throw new Error(`SW-0060 foundation: ${message}`);
};

function luminance(hex) {
  const value = hex.replace("#", "");
  const channels = [0, 2, 4]
    .map((offset) => Number.parseInt(value.slice(offset, offset + 2), 16) / 255)
    .map((channel) =>
      channel <= 0.03928
        ? channel / 12.92
        : Math.pow((channel + 0.055) / 1.055, 2.4),
    );
  return 0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2];
}

function contrast(foreground, background) {
  const lighter = Math.max(luminance(foreground), luminance(background));
  const darker = Math.min(luminance(foreground), luminance(background));
  return (lighter + 0.05) / (darker + 0.05);
}

function duplicateJsonKeys(text, label) {
  const duplicates = [];
  const stack = [];
  let index = 0;
  while (index < text.length) {
    const character = text[index];
    if (character === '"') {
      let end = index + 1;
      let value = "";
      while (end < text.length) {
        if (text[end] === "\\") {
          value += text.slice(end, end + 2);
          end += 2;
          continue;
        }
        if (text[end] === '"') {
          end += 1;
          break;
        }
        value += text[end];
        end += 1;
      }
      let next = end;
      while (next < text.length && /\s/.test(text[next])) next += 1;
      if (text[next] === ":") {
        const top = stack[stack.length - 1];
        if (top?.kind === "object") {
          if (top.keys.has(value)) {
            duplicates.push(`${label}:${value}`);
          }
          top.keys.add(value);
        }
      }
      index = end;
      continue;
    }
    if (character === "{") {
      stack.push({ kind: "object", keys: new Set() });
    } else if (character === "[") {
      stack.push({ kind: "array" });
    } else if (character === "}" || character === "]") {
      stack.pop();
    }
    index += 1;
  }
  return duplicates;
}

async function readLocale(file, label) {
  const text = await readFile(path.join(WEB, file), "utf8");
  let data;
  try {
    data = JSON.parse(text);
  } catch (error) {
    fail(`${label} is not valid JSON: ${error.message}`);
  }
  const duplicates = duplicateJsonKeys(text, label);
  if (duplicates.length > 0) {
    fail(`${label} has duplicate keys: ${duplicates.slice(0, 5).join(", ")}`);
  }
  return data;
}

function collectPaths(value, trail, paths, leaves) {
  if (Array.isArray(value)) {
    value.forEach((item, index) =>
      collectPaths(item, `${trail}[${index}]`, paths, leaves),
    );
    return;
  }
  if (value !== null && typeof value === "object") {
    for (const key of Object.keys(value)) {
      const next = trail ? `${trail}.${key}` : key;
      paths.add(next);
      collectPaths(value[key], next, paths, leaves);
    }
    return;
  }
  leaves.add(trail);
}

const tokens = JSON.parse(
  await readFile(path.join(ROOT, "config", "design-tokens.json"), "utf8"),
);
if (tokens.status !== "approved-v1") {
  fail(`design tokens are not approved-v1 (${tokens.status})`);
}
if (tokens.approvedAt !== "2026-12-15") {
  fail("design tokens approvedAt is missing or unexpected");
}
for (const [name, value] of Object.entries({
  moss: "#78966B",
  forest: "#151D19",
  warm: "#F6F7F2",
  sage: "#B6C9A5",
  gold: "#C9A76C",
})) {
  if (tokens.palette[name]?.toUpperCase() !== value) {
    fail(`brand palette ${name} drifted`);
  }
}
for (const theme of ["light", "dark"]) {
  if (!tokens.semantic?.[theme]) fail(`missing semantic theme ${theme}`);
}
const checks = tokens.contrastChecks;
if (!Array.isArray(checks) || checks.length < 12) {
  fail("contrastChecks must record the reviewed light/dark pairs");
}
for (const check of checks) {
  const palette = tokens.semantic[check.theme];
  const foreground = palette?.[check.foreground];
  const background = palette?.[check.background];
  if (!foreground?.startsWith("#") || !background?.startsWith("#")) {
    fail(`contrast check ${check.id} must reference solid hex tokens`);
  }
  const actual = contrast(foreground, background);
  if (actual < check.min || check.result !== "pass") {
    fail(
      `contrast check ${check.id} failed: ${actual.toFixed(2)} < ${check.min}`,
    );
  }
  if (Math.abs(actual - check.ratio) > 0.02) {
    fail(
      `contrast check ${check.id} recorded ${check.ratio}, actual ${actual.toFixed(2)}`,
    );
  }
}

const localeMetadata = JSON.parse(
  await readFile(path.join(ROOT, "config", "locales.json"), "utf8"),
);
if (
  localeMetadata.default !== "en" ||
  !Array.isArray(localeMetadata.locales) ||
  localeMetadata.locales.length !== 2
) {
  fail("config/locales.json must declare default en and two locales");
}
const localeTags = localeMetadata.locales.map((locale) => locale.tag).sort();
if (localeTags.join("|") !== "en|zh-CN") {
  fail(`config/locales.json tags drifted: ${localeTags.join(",")}`);
}
if (
  JSON.stringify([...localeMetadata.htmlLangValues].sort()) !==
  JSON.stringify(localeTags)
) {
  fail("config/locales.json htmlLangValues must match supported tags");
}
for (const locale of localeMetadata.locales) {
  if (locale.direction !== "ltr") {
    fail(`config/locales.json locale ${locale.tag} must declare ltr`);
  }
  await readFile(path.join(ROOT, locale.resource), "utf8").catch(() =>
    fail(`config/locales.json resource missing: ${locale.resource}`),
  );
}

const en = await readLocale("locale.en.json", "locale.en.json");
const zh = await readLocale("locale.zh-CN.json", "locale.zh-CN.json");
const placeholders = (text) =>
  [...text.matchAll(/\{[a-zA-Z]+\}/g)].map((match) => match[0]).sort().join(",");

function compareLocales(left, right, trail) {
  if (Array.isArray(left)) {
    if (!Array.isArray(right)) fail(`${trail}: locale shape differs`);
    if (left.length !== right.length) {
      fail(`${trail}: array length ${left.length} vs ${right.length}`);
    }
    left.forEach((item, index) =>
      compareLocales(item, right[index], `${trail}[${index}]`),
    );
    return;
  }
  if (left !== null && typeof left === "object") {
    if (right === null || typeof right !== "object" || Array.isArray(right)) {
      fail(`${trail}: locale shape differs`);
    }
    const leftKeys = Object.keys(left).sort();
    const rightKeys = Object.keys(right).sort();
    if (leftKeys.join("|") !== rightKeys.join("|")) {
      fail(`${trail}: locale keys differ (${leftKeys} vs ${rightKeys})`);
    }
    for (const key of leftKeys) {
      compareLocales(left[key], right[key], `${trail}.${key}`);
    }
    return;
  }
  if (typeof left !== "string" || typeof right !== "string") {
    fail(`${trail}: locale leaf must be a string`);
  }
  if (left.trim().length === 0 || right.trim().length === 0) {
    fail(`${trail}: locale string is empty`);
  }
  if (placeholders(left) !== placeholders(right)) {
    fail(`${trail}: placeholder mismatch (${placeholders(left)} vs ${placeholders(right)})`);
  }
}
compareLocales(en, zh, "locale");

const enPaths = new Set();
const enLeaves = new Set();
const zhPaths = new Set();
const zhLeaves = new Set();
collectPaths(en, "", enPaths, enLeaves);
collectPaths(zh, "", zhPaths, zhLeaves);
if (enLeaves.size !== zhLeaves.size) {
  fail(`locale leaf count differs: ${enLeaves.size} vs ${zhLeaves.size}`);
}
for (const leaf of enLeaves) {
  if (!zhLeaves.has(leaf)) fail(`locale zh-CN is missing key ${leaf}`);
}
for (const leaf of zhLeaves) {
  if (!enLeaves.has(leaf)) fail(`locale en is missing key ${leaf}`);
}

async function listSourceFiles(directory) {
  const entries = await readdir(directory, { withFileTypes: true });
  const files = [];
  for (const entry of entries) {
    const full = path.join(directory, entry.name);
    if (entry.isDirectory()) {
      files.push(...(await listSourceFiles(full)));
    } else if (
      (entry.name.endsWith(".ts") || entry.name.endsWith(".tsx")) &&
      entry.name !== "i18n.ts"
    ) {
      files.push(full);
    }
  }
  return files;
}

const referenced = new Set();
for (const file of await listSourceFiles(path.join(WEB, "app"))) {
  const source = await readFile(file, "utf8");
  for (const match of source.matchAll(/\blocale((?:\.[A-Za-z0-9_$]+)+)/g)) {
    const parts = match[1].slice(1).split(".");
    let resolved = null;
    for (let length = parts.length; length > 0; length -= 1) {
      const candidate = parts.slice(0, length).join(".");
      if (enPaths.has(candidate)) {
        resolved = candidate;
        break;
      }
    }
    if (resolved === null) {
      fail(
        `${path.relative(ROOT, file)} references missing locale key ${match[0]}`,
      );
    }
    referenced.add(resolved);
  }
}
if (referenced.size === 0) {
  fail("no locale references found in app sources");
}

const budgets = JSON.parse(
  await readFile(path.join(ROOT, "config", "performance-budgets.json"), "utf8"),
);
if (budgets.status !== "approved-v1") {
  fail(`performance budgets are not approved-v1 (${budgets.status})`);
}
for (const group of ["assets", "browser", "soak"]) {
  if (budgets[group] === null || typeof budgets[group] !== "object") {
    fail(`performance budgets missing ${group}`);
  }
  for (const [key, value] of Object.entries(budgets[group])) {
    if (!Number.isFinite(value) || value <= 0) {
      fail(`performance budget ${group}.${key} must be positive`);
    }
  }
}

const distDirectory = path.join(WEB, "dist");
const assetsDirectory = path.join(distDirectory, "assets");
const assetFiles = await readdir(assetsDirectory);
const cssFile = assetFiles.find((name) => name.endsWith(".css"));
if (!cssFile) fail("built CSS asset is missing; run the MobileWeb build first");
const css = (await readFile(path.join(assetsDirectory, cssFile), "utf8")).replace(
  /\s+/g,
  "",
);
if (!/@supports\(corner-shape:squircle\)/.test(css)) {
  fail("built CSS is missing @supports (corner-shape: squircle)");
}
const radiusUtilities = {
  small: 8,
  control: 12,
  input: 14,
  message: 18,
  card: 20,
  surface: 24,
  dialog: 28,
  sheet: 32,
};
for (const [name, value] of Object.entries(radiusUtilities)) {
  if (!css.includes(`--radius-${name}:${value}px`)) {
    fail(`built CSS lost --radius-${name}: ${value}px`);
  }
  if (!css.includes(`.shape-${name}{border-radius:var(--radius-${name})}`)) {
    fail(`built CSS lost fallback radius for .shape-${name}`);
  }
}
if (!/button:focus-visible|\.composer-surface:focus-within/.test(css)) {
  fail("built CSS lost the token focus ring rules");
}
if (!css.includes("prefers-reduced-motion:reduce")) {
  fail("built CSS lost reduced-motion rules");
}
if (!css.includes("forced-colors:active")) {
  fail("built CSS lost forced-colors rules");
}
if (!css.includes(".workstation-shell{")) {
  fail("built CSS lost the workstation shell styles");
}

const measured = {
  indexHtmlRawBytes: 0,
  javascriptRawBytes: 0,
  javascriptGzipBytes: 0,
  cssRawBytes: 0,
  cssGzipBytes: 0,
  totalRawBytes: 0,
};
for (const name of await readdir(distDirectory)) {
  if (name.endsWith(".html")) {
    const bytes = await readFile(path.join(distDirectory, name));
    measured.indexHtmlRawBytes += bytes.length;
  }
}
for (const name of assetFiles) {
  const bytes = await readFile(path.join(assetsDirectory, name));
  measured.totalRawBytes += bytes.length;
  if (name.endsWith(".js")) {
    measured.javascriptRawBytes += bytes.length;
    measured.javascriptGzipBytes += gzipSync(bytes).length;
  } else if (name.endsWith(".css")) {
    measured.cssRawBytes += bytes.length;
    measured.cssGzipBytes += gzipSync(bytes).length;
  }
}
measured.totalRawBytes += measured.indexHtmlRawBytes;
for (const [key, ceiling] of Object.entries(budgets.assets)) {
  if (measured[key] === undefined) {
    fail(`performance budget asset key unknown: ${key}`);
  }
  if (measured[key] > ceiling) {
    fail(
      `asset budget exceeded ${key}: ${measured[key]} > ${ceiling} bytes`,
    );
  }
}

console.log(
  `[SW-0060/SW-0073] ${checks.length} contrast checks, ${Object.keys(en).length} locale sections / ${enLeaves.size} leaf keys (en+zh-CN, 0 duplicates, ${referenced.size} source references), 2 locales metadata, ${Object.keys(budgets.assets).length} asset budgets (js ${measured.javascriptRawBytes}/${measured.javascriptGzipBytes} raw/gzip B, css ${measured.cssRawBytes}/${measured.cssGzipBytes} B, total ${measured.totalRawBytes} B), ${cssFile} shape/focus/reduced-motion/forced-colors rules verified.`,
);
