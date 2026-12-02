import { performance } from './telemetry-fixtures';
import { formatMs, formatVital, metricName, parsePerformance, ratingOf, thresholdText } from './performance-models';

describe('parsePerformance', () => {
  it('reads an answer', () => {
    expect(parsePerformance(performance())).toEqual(performance());
  });

  it('reads an answer with nothing in it', () => {
    const empty = performance({ vitals: [], api: [], sparse: 0 });
    expect(parsePerformance(empty)).toEqual(empty);
  });

  it.each([
    ['not an object', 'text'],
    ['an array', []],
    ['no sparse count', { ...performance(), sparse: undefined }],
    ['a negative sparse count', { ...performance(), sparse: -1 }],
    ['a truncated flag that is not a boolean', { ...performance(), vitalsTruncated: 'no' }],
    ['no api flag', { ...performance(), apiTruncated: undefined }],
    ['vitals that are not a list', { ...performance(), vitals: {} }],
    ['a vital with a text number', { ...performance(), vitals: [{ site: 'lan', path: '/', metric: 'LCP', p75: '2100', samples: 5 }] }],
    ['a vital with a negative value', { ...performance(), vitals: [{ site: 'lan', path: '/', metric: 'LCP', p75: -1, samples: 5 }] }],
    ['a vital with a fractional sample count', { ...performance(), vitals: [{ site: 'lan', path: '/', metric: 'LCP', p75: 1, samples: 5.5 }] }],
    ['an api row with no route', { ...performance(), api: [{ method: 'GET', p50: 1, p95: 2, count: 1, errors5xx: 0 }] }],
    ['an api row with an infinite number', { ...performance(), api: [{ method: 'GET', route: '/x', p50: Infinity, p95: 2, count: 1, errors5xx: 0 }] }],
  ])('refuses %s', (_name, body) => {
    expect(parsePerformance(body)).toBeNull();
  });
});

describe('ratings', () => {
  it.each([
    ['LCP', 2500, 'good'],
    ['LCP', 2500.001, 'needs-work'],
    ['LCP', 4000, 'needs-work'],
    ['LCP', 4000.5, 'poor'],
    ['INP', 200, 'good'],
    ['INP', 500, 'needs-work'],
    ['INP', 501, 'poor'],
    ['CLS', 0.1, 'good'],
    ['CLS', 0.25, 'needs-work'],
    ['CLS', 0.26, 'poor'],
    ['FCP', 1800, 'good'],
    ['FCP', 3000, 'needs-work'],
    ['FCP', 3001, 'poor'],
    ['TTFB', 800, 'good'],
    ['TTFB', 1800, 'needs-work'],
    ['TTFB', 1801, 'poor'],
    ['LCP', 0, 'good'],
  ])('%s at %d is %s', (metric, value, rating) => {
    expect(ratingOf(metric, value)).toBe(rating);
  });

  it('has no rating for a metric it has no thresholds for', () => {
    expect(ratingOf('FID', 10)).toBeNull();
    expect(thresholdText('FID')).toBe('');
    expect(metricName('FID')).toBe('FID');
  });

  it('writes the thresholds of a metric in words', () => {
    expect(thresholdText('LCP')).toBe('Good: up to 2,500 ms. Needs work: up to 4,000 ms. Poor: over 4,000 ms.');
    expect(thresholdText('CLS')).toBe('Good: up to 0.1. Needs work: up to 0.25. Poor: over 0.25.');
  });
});

describe('formatting', () => {
  it('writes a timing in whole milliseconds and a layout shift as a plain score', () => {
    expect(formatVital('LCP', 4750)).toBe('4,750 ms');
    expect(formatVital('INP', 650.5)).toBe('651 ms');
    expect(formatVital('CLS', 0.04)).toBe('0.04');
    expect(formatVital('CLS', 0.123)).toBe('0.123');
  });

  it('writes the API latency to the hundredth', () => {
    expect(formatMs(48)).toBe('48 ms');
    expect(formatMs(12.34)).toBe('12.34 ms');
    expect(formatMs(1234.5)).toBe('1,234.5 ms');
  });
});
