import { mailtoHref, telHref } from './refusal-links';

describe('refusal links', () => {
  describe('mailtoHref', () => {
    it('links one plain address', () => {
      expect(mailtoHref('a@b.co')).toBe('mailto:a@b.co');
      expect(mailtoHref('first.last+tag@sub.example.test')).toBe('mailto:first.last+tag@sub.example.test');
    });

    it('encodes a character that would start a fragment or a path in the URL', () => {
      expect(mailtoHref('jane#work@example.test')).toBe('mailto:jane%23work@example.test');
      expect(mailtoHref('a/b@c.d')).toBe('mailto:a%2Fb@c.d');
      expect(mailtoHref("o'neil@c.d")).toBe("mailto:o'neil@c.d");
    });

    it('never lets a hash, a question mark or a percent change the recipient', () => {
      // `#` is encoded; `?` and `%` are refused, so none of them can start a fragment, a header or an escape.
      for (const email of ['jane#work@example.test', 'jane?x@example.test', 'jane%40x@example.test']) {
        const href = mailtoHref(email);
        expect(href === null || !/[#?]/.test(href.slice('mailto:'.length))).toBe(true);
        expect(href === null || !href.includes('%40')).toBe(true);
      }
    });

    it.each([
      ['a header in the address', 'a@b.co?bcc=x@y.z'],
      ['two addresses with a comma', 'a@b.co,c@d.e'],
      ['two addresses with a semicolon', 'a@b.co;c@d.e'],
      ['a space', 'a b@c.d'],
      ['a tab', 'a\t@c.d'],
      ['an encoded line break', '%0abcc'],
      ['a percent in the address', 'a%0a@b.co'],
      ['a real line break', 'a@b.co\nbcc: x@y.z'],
      ['a control character', 'a\u0007@b.co'],
      ['markup', '"><img>'],
      ['an angle bracket', 'Jane <a@b.co>'],
      ['a quote', '"a"@b.co'],
      ['an ampersand', 'a@b.co&cc=x@y.z'],
      ['a colon', 'javascript:a@b.co'],
      ['no at sign', 'plain'],
      ['two at signs', 'a@b@c.d'],
      ['nothing before the at sign', '@b.co'],
      ['nothing after the at sign', 'a@'],
      ['a no-break space', 'a @b.co'],
      ['an empty string', ''],
      ['nothing', null],
    ])('makes no link for %s', (_label, value) => {
      expect(mailtoHref(value)).toBeNull();
    });
  });

  describe('telHref', () => {
    it('links a phone number written the usual ways', () => {
      expect(telHref('(555) 123-4567')).toBe('tel:5551234567');
      expect(telHref('+1 555.123.4567')).toBe('tel:+15551234567');
      expect(telHref('5551234')).toBe('tel:5551234');
    });

    it('links from 7 to 15 digits only', () => {
      expect(telHref('123456')).toBeNull();
      expect(telHref('1234567')).toBe('tel:1234567');
      expect(telHref('123456789012345')).toBe('tel:123456789012345');
      expect(telHref('1234567890123456')).toBeNull();
      expect(telHref('+123456789012345')).toBe('tel:+123456789012345');
      expect(telHref('+1234567890123456')).toBeNull();
    });

    it.each([
      ['letters only', 'call me'],
      ['letters in the number', '555-CALL-NOW'],
      ['a number with words around it', 'call 5551234567 now'],
      ['a plus in the middle', '555+1234567'],
      ['a pause or a code', '5551234567;phone-context=x'],
      ['markup', '"><img>5551234567'],
      ['an empty string', ''],
      ['nothing', null],
    ])('makes no link for %s', (_label, value) => {
      expect(telHref(value)).toBeNull();
    });
  });
});
