import { FetchBackend, HttpBackend, HttpXhrBackend } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { describe, expect, it } from 'vitest';
import { provideSite } from './provide-site';

describe('provideSite: the HttpClient backend', () => {
  // An upload's progress comes only from XMLHttpRequest: the fetch backend refuses a request that asks for it, and the admin is the app that uploads.
  it('gives the admin app the XHR backend, so an upload can report its progress', () => {
    TestBed.configureTestingModule({ providers: [provideSite('admin')] });
    expect(TestBed.inject(HttpBackend)).toBeInstanceOf(HttpXhrBackend);
  });

  it.each(['main', 'lan', 'car', 'dev'] as const)('keeps fetch for the public app %s', (key) => {
    TestBed.configureTestingModule({ providers: [provideSite(key)] });
    expect(TestBed.inject(HttpBackend)).toBeInstanceOf(FetchBackend);
  });
});
