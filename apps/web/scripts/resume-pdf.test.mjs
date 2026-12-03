// The resume PDF (projects/dev/public/resume.pdf, made by scripts/resume-pdf.sh) must be the one printed from the current
// resume.json: it is committed, so nothing else would notice the data changing under it. node --test, no dependency.
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { test } from 'node:test';
import { HASH_FILE, PDF_FILE, resumeSha256, sha256 } from './resume-pdf.mjs';

test('the resume PDF was printed from the current resume.json', () => {
  assert.ok(existsSync(HASH_FILE), 'resume.json changed: run scripts/resume-pdf.sh (there is no stored hash yet)');
  const stored = readFileSync(HASH_FILE, 'utf8').trim();
  assert.equal(stored, resumeSha256(), 'resume.json changed: run scripts/resume-pdf.sh');
});

test('the resume PDF exists and is a PDF', () => {
  assert.ok(existsSync(PDF_FILE), 'resume.pdf is missing: run scripts/resume-pdf.sh');
  assert.equal(readFileSync(PDF_FILE).subarray(0, 5).toString('latin1'), '%PDF-');
});

test('the hash is the lower-case hex SHA-256 of the exact bytes', () => {
  assert.equal(sha256(Buffer.from('abc')), 'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad');
  assert.notEqual(sha256(Buffer.from('{"a":1}')), sha256(Buffer.from('{"a": 1}')));
});
