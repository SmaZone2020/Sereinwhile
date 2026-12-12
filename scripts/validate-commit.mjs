#!/usr/bin/env node
// Validates the message Git passes to .githooks/commit-msg.
// Policy: docs/engineering/GIT_CONVENTIONS.md; the 72-character subject limit is advisory.
import { readFileSync } from 'node:fs';
import process from 'node:process';

const TYPES = new Set(['feat', 'fix', 'docs', 'refactor', 'perf', 'test', 'build', 'ci', 'chore', 'security', 'revert']);
const SCOPES = new Set(['cognition', 'memory', 'scheduler', 'context', 'runtime', 'api', 'device', 'workspace', 'desktop', 'mobile', 'ui', 'prompts', 'plugins', 'security', 'research', 'docs', 'build']);
const SUBJECT = /^([a-z]+)\(([a-z][a-z0-9-]*)\)(!)?: ([A-Za-z][\x20-\x7E]*)$/;
const REFERENCE = /^SW-\d{4}$/;

function validate(raw) {
  const errors = [];
  const lines = raw.replace(/^\uFEFF/, '').replace(/\r\n?/g, '\n').split('\n')
    .filter((line) => !line.startsWith('#')).map((line) => line.trimEnd());
  while (lines.at(-1) === '') lines.pop();
  if (lines.length === 0) return ['commit message is empty'];

  const [subject, ...rest] = lines;
  const match = SUBJECT.exec(subject);
  const [, type, scope, marker] = match ?? [];
  if (!match) errors.push('subject must match "<type>(<scope>)[!]: <subject>"');
  else if (!TYPES.has(type)) errors.push('subject type is not allowlisted');
  else if (!SCOPES.has(scope)) errors.push('subject scope is not allowlisted');
  if (rest.length > 0 && rest[0] !== '') errors.push('leave one blank line after the subject');

  const blocks = (rest[0] === '' ? rest.slice(1) : rest).join('\n').split(/\n{2,}/)
    .map((block) => block.split('\n')).filter((block) => block.join(''));
  const trailer = blocks.at(-1) ?? [];
  const footerOutside = blocks.slice(0, -1).some((block) => block.some((line) => /^(Refs:|BREAKING CHANGE:)/.test(line)));
  if (footerOutside) errors.push('footer must be the final paragraph');

  const references = trailer.filter((line) => line.startsWith('Refs:'))
    .flatMap((line) => line.slice('Refs:'.length).split(',').map((value) => value.trim()));
  if (references.length === 0 || references.includes('')) errors.push('footer must include "Refs: SW-####"');
  else if (references.some((value) => !REFERENCE.test(value))) errors.push('each reference must match SW-####');

  const notes = trailer.filter((line) => line.startsWith('BREAKING CHANGE:'))
    .map((line) => line.slice('BREAKING CHANGE:'.length).trim());
  if (marker && notes.length === 0) errors.push('subject "!" requires a "BREAKING CHANGE:" footer');
  if (!marker && notes.length > 0) errors.push('a "BREAKING CHANGE:" footer requires "!" in the subject');
  if (notes.includes('')) errors.push('"BREAKING CHANGE:" must describe the migration');
  return errors;
}

const EXPECTED = `Expected: <type>(<scope>)[!]: <subject>, blank line, body, final paragraph "Refs: SW-####[, SW-####]".
Types: ${[...TYPES].join(', ')}
Scopes: ${[...SCOPES].join(', ')}`;

function main(args) {
  if (args.length !== 1) {
    process.stderr.write('usage: node scripts/validate-commit.mjs <commit-message-file>\n');
    return 2;
  }
  let raw;
  try {
    raw = readFileSync(args[0], 'utf8');
  } catch {
    process.stderr.write('commit-msg: cannot read the commit message file\n');
    return 2;
  }
  const errors = validate(raw);
  if (errors.length === 0) return 0;
  process.stderr.write(`commit-msg: invalid commit message\n${errors.map((e) => `  - ${e}\n`).join('')}\n${EXPECTED}\n`);
  return 1;
}

process.exitCode = main(process.argv.slice(2));
