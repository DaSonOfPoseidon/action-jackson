import { loginUrl, safeNextPath } from './next-path';

const ORIGIN = 'https://admin.actionjacksoninstalls.com';

describe('safeNextPath', () => {
  it.each([
    ['/', '/'],
    ['/quotes', '/quotes'],
    ['/quotes/7?tab=a#top', '/quotes/7?tab=a#top'],
    ['/ok?x=1#h', '/ok?x=1#h'],
    ['/a/b%20c', '/a/b%20c'],
  ])('keeps the same-origin path %s', (next, expected) => {
    expect(safeNextPath(next, ORIGIN)).toBe(expected);
  });

  it.each([
    ['empty', ''],
    ['null', null],
    ['undefined', undefined],
    ['a protocol-relative url', '//evil.com'],
    ['a protocol-relative url with a path', '//evil.com/x'],
    ['a backslash after the slash', '/\\evil.com'],
    ['a backslash anywhere', '/ok\\x'],
    ['a backslash before the slash', '\\/evil.com'],
    ['an absolute url', 'https://evil.com'],
    ['an absolute url on this origin', ORIGIN + '/quotes'],
    ['a javascript url', 'javascript:alert(1)'],
    ['a data url', 'data:text/html,x'],
    ['an encoded protocol-relative url', '%2F%2Fevil.com'],
    ['an encoded slash after the slash', '/%2Fevil.com'],
    ['an encoded backslash', '/%5Cevil.com'],
    ['a lower-case encoded backslash', '/%5cevil.com'],
    ['an encoded backslash in the query', '/ok?x=%5C'],
    ['a malformed escape', '/ok?x=100%'],
    ['a new line', '/ok\n//evil.com'],
    ['an encoded new line', '/ok%0A//evil.com'],
    ['a tab', '/\t/evil.com'],
    ['an encoded tab', '/%09/evil.com'],
    ['a control character', '/ok\u0001'],
    ['a delete character', '/ok\u007f'],
    ['a dot segment that resolves to a protocol-relative url', '/..//evil.com'],
    ['a dot segment that resolves to a protocol-relative url, encoded dots', '/%2e%2e//evil.com'],
    ['a leading space', ' /ok'],
    ['a relative path', 'quotes'],
    ['the sign-in page', '/login'],
    ['the sign-in page with a query', '/login?next=%2F'],
    ['the sign-in page with a slash', '/login/'],
    ['a very long path', '/' + 'a'.repeat(3000)],
  ])('falls back to / for %s', (_name, next) => {
    expect(safeNextPath(next, ORIGIN)).toBe('/');
  });

  it('does not treat /loginx or /login/help as the sign-in page', () => {
    expect(safeNextPath('/loginx', ORIGIN)).toBe('/loginx');
    expect(safeNextPath('/login/help', ORIGIN)).toBe('/login/help');
  });

  it('works for a localhost origin with a port', () => {
    expect(safeNextPath('/x?y=1', 'http://admin.localhost:4200')).toBe('/x?y=1');
    expect(safeNextPath('//admin.localhost:4200/x', 'http://admin.localhost:4200')).toBe('/');
  });
});

describe('loginUrl', () => {
  it('puts the safe path in next, encoded', () => {
    expect(loginUrl('/quotes/7?tab=a#top', ORIGIN)).toBe('/login?next=%2Fquotes%2F7%3Ftab%3Da%23top');
  });

  it('asks to come back to / as next=%2F', () => {
    expect(loginUrl('/', ORIGIN)).toBe('/login?next=%2F');
  });

  it('never carries an unsafe next', () => {
    expect(loginUrl('//evil.com', ORIGIN)).toBe('/login?next=%2F');
  });
});
