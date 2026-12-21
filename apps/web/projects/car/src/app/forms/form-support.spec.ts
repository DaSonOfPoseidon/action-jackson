import { describe, expect, it } from 'vitest';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { durationWords, type FieldInfo, FormErrors, newestVehicleYear } from './form-support';

describe('newestVehicleYear', () => {
  it('is next year by the clock in Chicago, the API\'s zone', () => {
    expect(newestVehicleYear(new Date('2026-06-15T12:00:00-05:00'))).toBe(2027);
  });

  it('is still 2027 at 23:30 on 31 December 2026 in Chicago, though UTC has moved on to 2027', () => {
    const instant = new Date('2026-12-31T23:30:00-06:00');
    expect(instant.getUTCFullYear()).toBe(2027);
    expect(newestVehicleYear(instant)).toBe(2027);
  });

  it('moves on at midnight in Chicago, whatever zone the browser is in', () => {
    // 00:30 on 1 January 2027 in Chicago is still 31 December 2026 in Los Angeles, which a browser's getFullYear() would read as 2026.
    expect(newestVehicleYear(new Date('2027-01-01T00:30:00-06:00'))).toBe(2028);
  });
});

describe('durationWords', () => {
  it('writes whole hours in the singular and the plural', () => {
    expect(durationWords(60)).toBe('1 hour');
    expect(durationWords(180)).toBe('3 hours');
    expect(durationWords(480)).toBe('8 hours');
  });

  it('adds the minutes of a length that is not whole hours', () => {
    expect(durationWords(75)).toBe('1 hour 15 minutes');
    expect(durationWords(150)).toBe('2 hours 30 minutes');
  });

  it('writes a length under an hour in minutes', () => {
    expect(durationWords(45)).toBe('45 minutes');
  });
});

describe('FormErrors learned messages', () => {
  const NO_QUOTE = 'No quote matches that number and email.';
  const state = () => ({ errors: () => [], touched: () => false });
  const clientError = () => ({ errors: () => [{ message: 'Enter eight digits.' }], touched: () => true });
  const make = (learned: () => Readonly<Record<string, readonly string[]>>, field: FieldInfo['state'] = state) =>
    new FormErrors([{ path: 'quoteNumber', id: 'q', label: 'Quote number', state: field }], () => false, learned);

  it('shows what the page learned on its field, and an edit of the field does not take it away (the page owns it)', () => {
    TestBed.runInInjectionContext(() => {
      const errors = make(() => ({ quoteNumber: [NO_QUOTE] }));
      expect(errors.text('quoteNumber')).toBe(NO_QUOTE);
      expect(errors.invalid('quoteNumber')).toBe('true');
      errors.clear('quoteNumber');
      expect(errors.text('quoteNumber')).toBe(NO_QUOTE);
    });
  });

  it('follows the page: the message is gone as soon as the page stops learning it', () => {
    TestBed.runInInjectionContext(() => {
      const learned = signal<Record<string, readonly string[]>>({ quoteNumber: [NO_QUOTE] });
      const errors = make(learned);
      expect(errors.text('quoteNumber')).toBe(NO_QUOTE);
      learned.set({});
      expect(errors.text('quoteNumber')).toBe('');
      expect(errors.invalid('quoteNumber')).toBeNull();
    });
  });

  it('shows the field\'s client error before it, and the API\'s own 400 before it too', () => {
    TestBed.runInInjectionContext(() => {
      expect(make(() => ({ quoteNumber: [NO_QUOTE] }), clientError).text('quoteNumber')).toBe('Enter eight digits.');
      const errors = make(() => ({ quoteNumber: [NO_QUOTE] }));
      errors.statusFor({ status: 400, errors: { quoteNumber: ['The API says no.'] } } as never);
      expect(errors.text('quoteNumber')).toBe('The API says no.');
    });
  });
});
