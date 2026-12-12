#!/usr/bin/env node
// Validates every non-merge commit message in a pull request range.
// The workflow supplies BASE_SHA and HEAD_SHA; commit message content is never logged.
import { spawnSync } from "node:child_process";
import { mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import process from "node:process";
import { fileURLToPath } from "node:url";

const SHA = /^[0-9a-f]{40}$/;
const root = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const validator = join(root, "scripts", "validate-commit.mjs");

function report(message, code) {
  process.stderr.write(`pr-commits: ${message}\n`);
  return code;
}

function git(args) {
  const result = spawnSync("git", args, {
    cwd: root,
    encoding: "utf8",
    windowsHide: true,
    maxBuffer: 16 * 1024 * 1024,
    env: { ...process.env, GIT_TERMINAL_PROMPT: "0" },
  });
  if (result.error) throw result.error;
  return result;
}

function main() {
  const base = process.env.BASE_SHA?.trim() ?? "";
  const head = process.env.HEAD_SHA?.trim() ?? "";
  if (!SHA.test(base) || !SHA.test(head)) {
    return report("BASE_SHA and HEAD_SHA must be lowercase 40-character hexadecimal commit SHAs", 2);
  }
  if (base === head) return report("BASE_SHA and HEAD_SHA must differ", 2);

  for (const sha of [base, head]) {
    if (git(["cat-file", "-e", `${sha}^{commit}`]).status !== 0) {
      return report("a requested commit is unavailable in this checkout", 2);
    }
  }

  const listing = git(["rev-list", "--no-merges", "--reverse", `${base}..${head}`]);
  if (listing.status !== 0) return report("cannot enumerate the requested commit range", 2);
  const commits = listing.stdout.split("\n").filter((line) => line !== "");
  if (commits.length === 0) return report("the requested range contains no non-merge commits", 1);
  if (commits.some((sha) => !SHA.test(sha))) {
    return report("git returned an unexpected commit identifier", 2);
  }

  const directory = mkdtempSync(join(tmpdir(), "sereinwhile-pr-commits-"));
  const messageFile = join(directory, "message.txt");
  try {
    for (const [index, sha] of commits.entries()) {
      const message = git(["show", "-s", "--format=%B", sha]);
      if (message.status !== 0) return report("cannot read a commit message", 2);
      writeFileSync(messageFile, message.stdout, "utf8");
      const result = spawnSync(process.execPath, [validator, messageFile], {
        cwd: root,
        stdio: ["ignore", "inherit", "inherit"],
      });
      if (result.error) throw result.error;
      if (result.status !== 0) {
        return report(`commit ${sha.slice(0, 12)} (${index + 1}/${commits.length}) failed validation`, 1);
      }
    }
  } finally {
    rmSync(directory, { recursive: true, force: true });
  }

  process.stdout.write(`pr-commits: validated ${commits.length} non-merge commit(s)\n`);
  return 0;
}

process.exitCode = main();
