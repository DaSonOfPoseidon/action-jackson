import { cleanText, errorEvent, referrerOrigin, toPath, vitalEvent } from './beacon-events';

describe('toPath', () => {
  it('keeps a plain path and the root', () => {
    expect(toPath('/')).toBe('/');
    expect(toPath('/services/cameras')).toBe('/services/cameras');
  });

  it('drops the query and the fragment', () => {
    expect(toPath('/quote?token=abc')).toBe('/quote');
    expect(toPath('/about#team')).toBe('/about');
    expect(toPath('/?a=1#b')).toBe('/');
  });

  it('drops a trailing slash, as the router and the edge do, but never the root', () => {
    expect(toPath('/about/')).toBe('/about');
    expect(toPath('/a/b//')).toBe('/a/b');
    expect(toPath('//')).toBe('/');
  });

  it('keeps exactly one leading slash (the API refuses //x)', () => {
    expect(toPath('//evil.example/x')).toBe('/evil.example/x');
    expect(toPath('about')).toBe('/about');
  });

  it('refuses a control character, a path over 512 characters and nothing', () => {
    expect(toPath('/a\u0000b')).toBeNull();
    expect(toPath('/a\u007fb')).toBeNull();
    expect(toPath('/a\u0085b')).toBeNull();
    expect(toPath(`/${'a'.repeat(511)}`)).toBe(`/${'a'.repeat(511)}`);
    expect(toPath(`/${'a'.repeat(512)}`)).toBeNull();
    expect(toPath('')).toBe('/');
    expect(toPath(null)).toBeNull();
    expect(toPath(undefined)).toBeNull();
  });

  it('refuses a lone surrogate', () => {
    expect(toPath('/a\ud800b')).toBeNull();
  });
});

describe('cleanText', () => {
  it('cuts to the limit', () => {
    expect(cleanText('abcdef', 3)).toBe('abc');
  });

  it('removes control characters but keeps newline and tab', () => {
    expect(cleanText('a\u0000b\nc\td\u001be\u0085f\u007f', 100)).toBe('ab\nc\tdef');
  });

  it('never splits a surrogate pair at the cut', () => {
    expect(cleanText('ab\u{1F600}', 3)).toBe('ab');
    expect(cleanText('ab\u{1F600}', 4)).toBe('ab\u{1F600}');
  });

  it('turns a lone surrogate into U+FFFD', () => {
    expect(cleanText('a\ud800b\udc00c', 100)).toBe('a�b�c');
  });

  it('cuts after removing, as the API does', () => {
    expect(cleanText('\u0000\u0000abc', 2)).toBe('ab');
  });

  it('removes the query and fragment of a URL, which can hold a token', () => {
    expect(cleanText('Http failure response for http://lan.localhost/api/lan/x?token=abc#frag: 500', 200)).toBe(
      'Http failure response for http://lan.localhost/api/lan/x 500',
    );
    expect(cleanText('at https://a.test/main.js?v=1 (x)', 200)).toBe('at https://a.test/main.js (x)');
  });
});

describe('referrerOrigin', () => {
  it('reduces an http or https referrer to its origin', () => {
    expect(referrerOrigin('https://www.google.com/search?q=secret#x')).toBe('https://www.google.com');
    expect(referrerOrigin('http://example.test:8080/a')).toBe('http://example.test:8080');
  });

  it('sends nothing for no referrer, a bad one or another scheme', () => {
    expect(referrerOrigin('')).toBeUndefined();
    expect(referrerOrigin('not a url')).toBeUndefined();
    expect(referrerOrigin('android-app://com.google.android.gm')).toBeUndefined();
    expect(referrerOrigin('javascript:alert(1)')).toBeUndefined();
  });
});

describe('vitalEvent', () => {
  it('builds a vital', () => {
    expect(vitalEvent('/', 'LCP', 1234.5)).toEqual({ type: 'vital', path: '/', metric: 'LCP', value: 1234.5 });
  });

  it('refuses what the API refuses: a negative, a non-number, over 600000 ms or over 100 for CLS', () => {
    expect(vitalEvent('/', 'LCP', -1)).toBeNull();
    expect(vitalEvent('/', 'LCP', Number.NaN)).toBeNull();
    expect(vitalEvent('/', 'LCP', Number.POSITIVE_INFINITY)).toBeNull();
    expect(vitalEvent('/', 'LCP', 600_000)).not.toBeNull();
    expect(vitalEvent('/', 'LCP', 600_001)).toBeNull();
    expect(vitalEvent('/', 'CLS', 100)).not.toBeNull();
    expect(vitalEvent('/', 'CLS', 100.5)).toBeNull();
    expect(vitalEvent('/', 'CLS', 0)).not.toBeNull();
  });

  it('rounds to 3 decimals, once', () => {
    expect(vitalEvent('/', 'CLS', 0.123456)).toMatchObject({ value: 0.123 });
  });

  it('refuses a path the API would refuse', () => {
    expect(vitalEvent('//x', 'LCP', 1)).toBeNull();
  });
});

describe('errorEvent', () => {
  it('builds an error from an Error', () => {
    const error = new TypeError('boom');
    const event = errorEvent('/a', error);
    expect(event).toMatchObject({ type: 'error', path: '/a', name: 'TypeError', message: 'boom' });
    expect(event).toHaveProperty('stack');
  });

  it('cuts name, message and stack to the API limits', () => {
    const error = new Error('m'.repeat(900));
    error.name = 'n'.repeat(300);
    error.stack = 's'.repeat(9000);
    const event = errorEvent('/', error);
    expect(event).toMatchObject({ name: 'n'.repeat(100), message: 'm'.repeat(500), stack: 's'.repeat(4000) });
  });

  it('handles a thrown string, an object and nothing, always with a name the API accepts', () => {
    expect(errorEvent('/', 'plain text')).toMatchObject({ name: 'Error', message: 'plain text' });
    expect(errorEvent('/', { message: 'from object' })).toMatchObject({ name: 'Error', message: 'from object' });
    expect(errorEvent('/', undefined)).toMatchObject({ name: 'Error', message: 'undefined' });
    const nameless = new Error('x');
    nameless.name = '   ';
    expect(errorEvent('/', nameless)).toMatchObject({ name: 'Error' });
  });

  it('does not throw for an object whose conversion throws', () => {
    const hostile = {
      toString() {
        throw new Error('no');
      },
    };
    expect(errorEvent('/', hostile)).toMatchObject({ name: 'Error' });
  });

  it('refuses a path the API would refuse', () => {
    expect(errorEvent('', new Error('x'))).toBeNull();
  });
});
