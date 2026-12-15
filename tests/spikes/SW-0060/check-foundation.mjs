// SW-0060 offline foundation checks: approved tokens, contrast records,
// locale key/placeholder parity and built superellipse CSS fallback.

import { readdir, readFile } from "node:fs/promises";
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

const en = JSON.parse(
  await readFile(path.join(WEB, "locale.en.json"), "utf8"),
);
const zh = JSON.parse(
  await readFile(path.join(WEB, "locale.zh-CN.json"), "utf8"),
);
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

const cssDirectory = path.join(WEB, "dist", "assets");
const cssFile = (await readdir(cssDirectory)).find((name) =>
  name.endsWith(".css"),
);
if (!cssFile) fail("built CSS asset is missing; run the MobileWeb build first");
const css = (await readFile(path.join(cssDirectory, cssFile), "utf8")).replace(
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
if (!css.includes(".workstation-shell{")) {
  fail("built CSS lost the workstation shell styles");
}

console.log(
  `[SW-0060] ${checks.length} contrast checks, ${cssFile} shape/focus/reduced-motion rules and ${Object.keys(en).length} locale sections verified.`,
);
