// The About page's photo (projects/main/public/jackson.jpg) is committed and served to everyone, so it must carry no metadata
// (EXIF holds the GPS position and the camera's clock), be stored upright, and be small. node --test, no dependency.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

const PHOTO = resolve(dirname(fileURLToPath(import.meta.url)), '../projects/main/public/jackson.jpg');

// The marker segments of a JPEG up to the start of the scan: [{ marker, data }].
function segments(bytes) {
  assert.equal(bytes[0], 0xff);
  assert.equal(bytes[1], 0xd8, 'not a JPEG');
  const found = [];
  let at = 2;
  while (at + 4 <= bytes.length) {
    assert.equal(bytes[at], 0xff, `no marker at byte ${at}`);
    const marker = bytes[at + 1];
    if (marker === 0xda) break;
    const length = bytes.readUInt16BE(at + 2);
    found.push({ marker, data: bytes.subarray(at + 4, at + 2 + length) });
    at += 2 + length;
  }
  return found;
}

test('the photo is a JPEG with no EXIF, GPS or other metadata segment', () => {
  const markers = segments(readFileSync(PHOTO)).map((s) => s.marker);
  // Only JFIF (APP0) may be there: APP1 holds EXIF and XMP, APP2 an ICC profile, APP13 Photoshop data, COM a comment.
  const metadata = markers.filter((marker) => (marker >= 0xe1 && marker <= 0xef) || marker === 0xfe);
  assert.deepEqual(metadata, [], `metadata segments: ${metadata.map((m) => m.toString(16)).join(' ')}`);
});

test('the photo is at most 800 px on its long side and under 100 KB', () => {
  const bytes = readFileSync(PHOTO);
  assert.ok(bytes.length < 100 * 1024, `${bytes.length} bytes`);
  const sof = segments(bytes).find((s) => [0xc0, 0xc1, 0xc2].includes(s.marker));
  assert.ok(sof, 'no frame header');
  const height = sof.data.readUInt16BE(1);
  const width = sof.data.readUInt16BE(3);
  assert.ok(Math.max(width, height) <= 800, `${width}x${height}`);
  // The page gives the image these exact numbers as width and height, so it never shifts when the file arrives.
  assert.deepEqual([width, height], [450, 800]);
});
