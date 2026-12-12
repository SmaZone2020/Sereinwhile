import test, { after, before } from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { chmodSync, copyFileSync, mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
const prefix = path.join(tmpdir(), 'sereinwhile-commit-');
const CONFIG = ['user.name=Quality Gate', 'user.email=quality-gate@sereinwhile.invalid', 'commit.gpgsign=false', 'core.autocrlf=false', 'core.hooksPath=.githooks', 'init.defaultBranch=main']
  .flatMap((setting) => ['-c', setting]);
let sandbox;
let repository;
let environment;

function git(args, cwd = repository) {
  const result = spawnSync('git', [...CONFIG, ...args], { cwd, env: environment, encoding: 'utf8', windowsHide: true });
  if (result.error) throw result.error;
  return result;
}
const commit = (message) => git(['commit', '--allow-empty', '--quiet', '-m', message]);
const head = () => git(['rev-parse', 'HEAD']).stdout.trim() || null;

before(() => {
  sandbox = mkdtempSync(prefix);
  const emptyConfig = path.join(sandbox, 'empty.gitconfig');
  writeFileSync(emptyConfig, '', 'utf8');
  environment = Object.fromEntries(Object.entries(process.env).filter(([name]) => (
    !name.startsWith('GIT_') && name !== 'SSH_ASKPASS' && name !== 'SSH_AUTH_SOCK'
  )));
  Object.assign(environment, { GIT_CONFIG_NOSYSTEM: '1', GIT_CONFIG_GLOBAL: emptyConfig, GIT_TERMINAL_PROMPT: '0', GIT_EDITOR: 'true', GIT_PAGER: 'cat' });

  repository = path.join(sandbox, 'repository');
  for (const dir of ['.githooks', 'scripts']) mkdirSync(path.join(repository, dir), { recursive: true });
  const hook = path.join(repository, '.githooks', 'commit-msg');
  copyFileSync(path.join(root, '.githooks', 'commit-msg'), hook);
  copyFileSync(path.join(root, 'scripts', 'validate-commit.mjs'), path.join(repository, 'scripts', 'validate-commit.mjs'));
  chmodSync(hook, 0o755);
  assert.equal(git(['init', '--quiet', '.'], repository).status, 0);
});

after(() => {
  if (sandbox === undefined) return;
  assert.ok(sandbox.startsWith(prefix), 'refusing to clean an unverified sandbox path');
  rmSync(sandbox, { recursive: true, force: true });
});

test('accepts a conventional commit and advances HEAD', () => {
  const message = 'feat(cognition): implement motivation decay\n\nRefs: SW-0042';
  const before = head();
  const result = commit(message);
  assert.equal(result.status, 0, result.stderr);
  assert.notEqual(head(), before);
  assert.equal(git(['log', '-1', '--format=%B']).stdout.trim(), message);
});

test('accepts breaking changes, additional trailers and long subjects', () => {
  const description = 'document the quality gate and verification workflow '.repeat(3).trim();
  const breaking = commit('feat(api)!: replace session lookup endpoint\n\nBREAKING CHANGE: Clients must use /v2/sessions.\nRefs: SW-0042, SW-0017');
  const signed = commit(`docs(build): ${description}\n\nRefs: SW-0002\nSigned-off-by: Quality Gate <quality-gate@sereinwhile.invalid>`);
  assert.equal(breaking.status, 0, breaking.stderr);
  assert.equal(signed.status, 0, signed.stderr);
});

test('rejects invalid commits through the hook without changing HEAD', () => {
  const cases = [
    ['unknown type', 'feature(cognition): implement motivation decay\n\nRefs: SW-0042', /type is not allowlisted/],
    ['unknown scope', 'feat(unknown): implement motivation decay\n\nRefs: SW-0042', /scope is not allowlisted/],
    ['missing scope', 'feat: implement motivation decay\n\nRefs: SW-0042', /subject must match/],
    ['non-English subject', 'feat(cognition): 实现动机衰减\n\nRefs: SW-0042', /subject must match/],
    ['missing references', 'feat(cognition): implement motivation decay', /must include "Refs: SW-####"/],
    ['malformed reference', 'feat(cognition): implement motivation decay\n\nRefs: SW-42', /each reference must match SW-####/],
    ['marker without footer', 'feat(cognition)!: replace motivation model\n\nRefs: SW-0042', /requires a "BREAKING CHANGE:" footer/],
    ['footer without marker', 'feat(cognition): replace motivation model\n\nBREAKING CHANGE: Scores are floats.\nRefs: SW-0042', /requires "!" in the subject/],
  ];

  for (const [name, message, reason] of cases) {
    const before = head();
    const result = commit(message);
    assert.notEqual(result.status, 0, `${name}: commit unexpectedly succeeded`);
    assert.match(result.stderr, /commit-msg: invalid commit message/, `${name}: missing gate output`);
    assert.match(result.stderr, reason, `${name}: wrong rejection reason`);
    assert.doesNotMatch(result.stderr, /implement motivation decay|实现动机衰减|replace motivation model/, `${name}: error echoed the message`);
    assert.equal(head(), before, `${name}: rejected commit changed HEAD`);
  }
});

test('runs in a disposable repository under the temporary directory', () => {
  assert.ok(repository.startsWith(prefix));
  assert.notEqual(path.resolve(repository), root);
});
