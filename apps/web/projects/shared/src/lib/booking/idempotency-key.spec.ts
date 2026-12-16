import { IdempotencyKeys } from './idempotency-key';

const V4 = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

describe('IdempotencyKeys', () => {
  it('gives a version 4 UUID', () => {
    expect(new IdempotencyKeys().keyFor({ a: 1 })).toMatch(V4);
  });

  it('keeps the key while the body is the same, also for another object with the same text', () => {
    const keys = new IdempotencyKeys();
    const first = keys.keyFor({ a: 1, b: ['x'] });
    expect(keys.keyFor({ a: 1, b: ['x'] })).toBe(first);
    expect(keys.keyFor({ a: 1, b: ['x'] })).toBe(first);
  });

  it('makes a new key for any change of the body, and keeps that one for the same body after', () => {
    const keys = new IdempotencyKeys();
    const first = keys.keyFor({ a: 1 });
    const second = keys.keyFor({ a: 2 });
    expect(second).toMatch(V4);
    expect(second).not.toBe(first);
    expect(keys.keyFor({ a: 2 })).toBe(second);
  });

  it('never goes back to an older key: the old body is a changed body again', () => {
    const keys = new IdempotencyKeys();
    const first = keys.keyFor({ a: 1 });
    keys.keyFor({ a: 2 });
    expect(keys.keyFor({ a: 1 })).not.toBe(first);
  });

  it('keeps no key between two holders', () => {
    expect(new IdempotencyKeys().keyFor({ a: 1 })).not.toBe(new IdempotencyKeys().keyFor({ a: 1 }));
  });
});
