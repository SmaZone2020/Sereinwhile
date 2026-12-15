// SW-0074 deterministic release-candidate repository check.
// No network, Docker, database, model or secrets are used. Verifies required
// release files/links, version consistency, release notes/changelog, Docker and
// Compose version markers, migration 18, and tracked artifact hygiene.

import { spawnSync } from "node:child_process";
import { existsSync, readFileSync } from "node:fs";
import { dirname, isAbsolute, join, normalize, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = resolve(dirname(fileURLToPath(import.meta.url)), "..", "..", "..");
const VERSION = "0.1.0-rc.1";
const failures = [];
const passes = [];

const fail = (message) => failures.push(message);
const pass = (message) => passes.push(message);
const read = (relative) => readFileSync(join(ROOT, relative), "utf8");
const exists = (relative) => existsSync(join(ROOT, relative));
const expect = (condition, message) => (condition ? pass(message) : fail(message));

const requiredFiles = [
  "VERSION",
  "README.md",
  "README.zh-CN.md",
  "CHANGELOG.md",
  "TODO.md",
  "USER_ATTENTION.md",
  "SECURITY.md",
  "CONTRIBUTING.md",
  "NOTICE.md",
  "LICENSE",
  "VALIDATION.md",
  "ROADMAP.md",
  "ARCHITECTURE.md",
  "Dockerfile",
  "compose.yaml",
  "compose.dev.yaml",
  ".env.example",
  ".dockerignore",
  ".github/workflows/quality.yml",
  ".github/ISSUE_TEMPLATE/bug_report.md",
  ".github/ISSUE_TEMPLATE/feature_request.md",
  ".github/ISSUE_TEMPLATE/config.yml",
  ".github/PULL_REQUEST_TEMPLATE.md",
  "docs/releases/v0.1.0-rc.1.md",
  "docs/architecture/API_CONTRACT.md",
  "docs/architecture/DATABASE_SCHEMA.md",
  "docs/architecture/WEB_CLIENT.md",
  "docs/design-system/ASSET_LICENSES.md",
  "docs/design-system/VISUAL_TESTING.md",
  "docs/platform/PLATFORM_MATRIX.md",
  "src/Sereinwhile.Persistence/Sql/0009-communication-workspace-radar.sql",
  "src/Sereinwhile.Schema/HostSchemaMigrations.cs",
];
for (const file of requiredFiles) {
  if (!exists(file)) {
    fail(`missing required release file: ${file}`);
    continue;
  }
  const ignored = spawnSync("git", ["check-ignore", "-q", "--", file], { cwd: ROOT });
  if (ignored.status === 0) fail(`required release file is git-ignored: ${file}`);
}
if (requiredFiles.every(exists)) pass(`required release files present and not git-ignored (${requiredFiles.length})`);

const version = exists("VERSION") ? read("VERSION").trim() : "";
expect(version === VERSION, `VERSION is ${VERSION} (got "${version}")`);

if (exists("Dockerfile")) {
  const dockerfile = read("Dockerfile");
  expect(dockerfile.includes(`ARG VERSION=${VERSION}`), "Dockerfile default VERSION build arg");
  expect(
    dockerfile.includes('org.opencontainers.image.version="${VERSION}"')
      && dockerfile.includes('org.opencontainers.image.licenses="Apache-2.0"'),
    "Dockerfile OCI version/license labels",
  );
  expect(
    dockerfile.includes("USER $APP_UID")
      && dockerfile.includes("COPY prompts/ /app/prompts/")
      && dockerfile.includes("COPY --from=web /web/dist ./wwwroot"),
    "Dockerfile non-root user, prompts and built Web client",
  );
}

if (exists("compose.yaml") && exists("compose.dev.yaml")) {
  const compose = read("compose.yaml");
  const dev = read("compose.dev.yaml");
  expect(
    compose.includes(`SEREINWHILE_HOST_IMAGE:-sereinwhile-host:${VERSION}`)
      && compose.includes(`VERSION: \${SEREINWHILE_VERSION:-${VERSION}}`),
    "compose host image tag and version build arg defaults",
  );
  expect(
    compose.includes("SEREINWHILE_DEV_NO_AUTH: ${SEREINWHILE_DEV_NO_AUTH:-0}")
      && dev.includes('SEREINWHILE_DEV_NO_AUTH: "1"'),
    "compose default requires owner auth; dev override is explicit",
  );
  expect(
    !compose.includes("sk-live-") && compose.includes("read_only: true"),
    "compose has no live secret literal and keeps Host read-only",
  );
}

if (exists("CHANGELOG.md")) {
  const changelog = read("CHANGELOG.md");
  expect(
    changelog.includes("## 0.1.0-rc.1 — 2026-12-15")
      && !/^## Unreleased\b/m.test(changelog),
    "CHANGELOG has v0.1.0-rc.1 release-candidate section and no Unreleased placeholder",
  );
}

if (exists("README.md") && exists("README.zh-CN.md")) {
  const readme = read("README.md");
  const zh = read("README.zh-CN.md");
  expect(readme.includes(VERSION) && zh.includes(VERSION), "bilingual READMEs state the release-candidate version");
  expect(
    readme.includes("design specification archive v0.3.0")
      && zh.includes("v0.3.0 设计规范档案"),
    "bilingual READMEs keep the v0.3.0 design-spec version distinct",
  );
  for (const stale of ["primarily a design archive", "not a complete product or software release", "Avatar rights and font redistribution require clearance"]) {
    expect(!readme.includes(stale), `README removed stale claim: ${stale}`);
  }
  expect(
    readme.includes("Not Implemented / Not Run") && zh.includes("Not Implemented / Not Run"),
    "bilingual READMEs declare the web-only platform boundary honestly",
  );
}

if (exists("docs/releases/v0.1.0-rc.1.md")) {
  const notes = read("docs/releases/v0.1.0-rc.1.md");
  expect(notes.includes(VERSION), "release notes name the release-candidate version");
  expect(
    /pending\s+explicit\s+owner\s+authorization/i.test(notes),
    "release notes state tag/push/publish pending explicit owner authorization",
  );
  for (const topic of ["Upgrade", "Security", "Known limitations", "License", "Not Run"]) {
    expect(notes.toLowerCase().includes(topic.toLowerCase()), `release notes cover ${topic}`);
  }
}

expect(
  exists("src/Sereinwhile.Schema/HostSchemaMigrations.cs")
    && read("src/Sereinwhile.Schema/HostSchemaMigrations.cs").includes(
      '18, "communication-workspace-radar"',
    )
    && exists("src/Sereinwhile.Persistence/Sql/0009-communication-workspace-radar.sql"),
  "tracked migration 18 communication-workspace-radar is present in catalog and SQL",
);

if (exists("docs/architecture/DATABASE_SCHEMA.md")) {
  const schema = read("docs/architecture/DATABASE_SCHEMA.md");
  expect(
    schema.includes("catalog order 1-18")
      && schema.includes("0.1.0-rc.1")
      && !schema.includes("SW-0072 working tree"),
    "DATABASE_SCHEMA reflects release candidate and 18 migrations",
  );
}
if (exists("docs/architecture/API_CONTRACT.md")) {
  const api = read("docs/architecture/API_CONTRACT.md");
  expect(
    api.includes("0.1.0-rc.1") && !api.includes("after SW-0072 working tree"),
    "API_CONTRACT reflects release candidate status",
  );
}
if (exists("docs/architecture/WEB_CLIENT.md")) {
  const web = read("docs/architecture/WEB_CLIENT.md");
  expect(
    web.includes("0.1.0-rc.1") && !web.includes("uncommitted review"),
    "WEB_CLIENT reflects release candidate status",
  );
}

const linkCheckFiles = [
  "README.md",
  "README.zh-CN.md",
  "docs/releases/v0.1.0-rc.1.md",
  "SECURITY.md",
  "CONTRIBUTING.md",
  "NOTICE.md",
];
let brokenLinks = 0;
for (const file of linkCheckFiles) {
  if (!exists(file)) continue;
  const text = read(file);
  const withoutCode = text.replace(/```[\s\S]*?```/g, "");
  for (const match of withoutCode.matchAll(/\[[^\]]*\]\(([^)\s]+)(?:\s+"[^"]*")?\)/g)) {
    const target = match[1];
    if (/^(https?:|mailto:|#)/i.test(target)) continue;
    const clean = decodeURIComponent(target.split("#")[0]);
    if (!clean || isAbsolute(clean)) continue;
    const resolved = normalize(join(ROOT, dirname(file), clean));
    if (!resolved.startsWith(ROOT) || !existsSync(resolved)) {
      brokenLinks += 1;
      fail(`broken relative link in ${file}: ${target}`);
    }
  }
}
if (brokenLinks === 0) pass("relative Markdown links in release/community docs resolve");

if (exists("NOTICE.md") && exists("docs/design-system/ASSET_LICENSES.md")) {
  const notice = read("NOTICE.md");
  const licenses = read("docs/design-system/ASSET_LICENSES.md");
  expect(
    notice.includes("2026-12-15")
      && notice.includes("vivo Sans")
      && notice.includes("avatar.jpg")
      && licenses.includes("2026-12-15")
      && licenses.includes("所有者确认")
      && !notice.includes("rights remain uncleared")
      && !licenses.includes("公开再分发权未核实"),
    "owner confirmations for vivo Sans and avatar recorded in NOTICE/assets review",
  );
}

const git = spawnSync("git", ["ls-files"], { cwd: ROOT, encoding: "utf8" });
if (git.status !== 0) {
  fail("git ls-files failed; tracked hygiene check unavailable");
} else {
  const tracked = git.stdout.split(/\r?\n/).filter(Boolean);
  const forbiddenPattern = (file) =>
    /^\.env$/i.test(file)
    || /^certs\//i.test(file)
    || /(^|\/)(bin|obj)\//i.test(file)
    || /(^|\/)__pycache__\//i.test(file)
    || /\.pyc$/i.test(file)
    || /(^|\/)DEBUG[-_]/i.test(file)
    || /^\.env\.(?!example$)/i.test(file);
  const forbidden = tracked.filter(forbiddenPattern);
  expect(forbidden.length === 0, `no tracked secrets/build artifacts/DEBUG captures (${forbidden.slice(0, 5).join(", ") || "none"})`);
  const others = spawnSync("git", ["ls-files", "--others", "--exclude-standard"], { cwd: ROOT, encoding: "utf8" });
  const badUntracked = others.status === 0
    ? others.stdout.split(/\r?\n/).filter(Boolean).filter(forbiddenPattern)
    : [];
  expect(badUntracked.length === 0, `no untracked secret/artifact/DEBUG candidates (${badUntracked.slice(0, 5).join(", ") || "none"})`);
  const pins = exists("src/Sereinwhile.MobileWeb/registry-pins.json")
    ? Object.keys(JSON.parse(read("src/Sereinwhile.MobileWeb/registry-pins.json"))).length
    : -1;
  expect(pins === 51, `51 beUI pinned files remain declared (got ${pins})`);
}

const diffCheck = spawnSync("git", ["diff", "--check"], { cwd: ROOT, encoding: "utf8" });
expect(diffCheck.status === 0, `git diff --check clean${diffCheck.status === 0 ? "" : `: ${diffCheck.stdout}${diffCheck.stderr}`}`);

if (failures.length > 0) {
  for (const failure of failures) console.error(`FAIL  ${failure}`);
  process.exit(1);
}
for (const message of passes) console.log(`PASS  ${message}`);
console.log(`SW-0074 release check passed (${passes.length} checks)`);
