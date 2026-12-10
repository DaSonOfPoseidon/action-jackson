import carOptions from '@contracts/car-options.json';
import { CAR_SERVICES } from './options';
import { QUOTE_FAQ, SERVICES, includesSentence, serviceByValue } from './services';

// The services are the contract file's, not copies: an edit there reaches the pages, and nothing is written twice.
describe('the services', () => {
  it('are the contract file lists, by identity, and the consultation lists the same four', () => {
    expect(CAR_SERVICES).toBe(carOptions.quote.services);
    expect(carOptions.consultation.interestedServices).toEqual(carOptions.quote.services);
  });

  it('have one entry for each contract service, in its order, with its label and a page of its value', () => {
    expect(SERVICES.map((s) => s.value)).toEqual(['car-audio', 'remote-start', 'security', 'lighting']);
    expect(SERVICES.map((s) => s.label)).toEqual(carOptions.quote.services.map((s) => s.label));
    expect(SERVICES.map((s) => s.path)).toEqual(carOptions.quote.services.map((s) => `/services/${s.value}`));
  });

  it('say a quote is priced at once only when every chosen service is on the price list', () => {
    expect(QUOTE_FAQ.answer).toMatch(/every service/);
  });

  it('have copy that is never empty', () => {
    for (const service of SERVICES) {
      expect(service.includes.length, service.value).toBeGreaterThan(0);
      for (const text of [service.label, service.seoDescription, service.dial.name, ...service.dial.lines, ...service.includes]) {
        expect(text.trim(), service.value).not.toBe('');
      }
      expect(service.faqs.length, service.value).toBeGreaterThan(0);
      for (const faq of service.faqs) {
        expect(faq.question.trim()).not.toBe('');
        expect(faq.answer.trim()).not.toBe('');
      }
    }
  });

  it('are found by value, and only by a value of the contract', () => {
    expect(serviceByValue('security')?.label).toBe('Security and dash cams');
    expect(serviceByValue('Security')).toBeUndefined();
    expect(serviceByValue(undefined)).toBeUndefined();
    expect(serviceByValue('networking')).toBeUndefined();
  });

  it('read as one sentence', () => {
    expect(includesSentence(serviceByValue('car-audio')!)).toBe('Head units, speakers, amps, subwoofers and sound treatment.');
    expect(includesSentence(serviceByValue('remote-start')!)).toBe('Remote start and keyless entry.');
  });

  it('promise no email and no time in their questions', () => {
    for (const service of SERVICES) {
      for (const faq of service.faqs) {
        expect(`${faq.question} ${faq.answer}`).not.toMatch(/email|e-mail|inbox|within \d+|hours|same day|free/i);
      }
    }
  });

  it('list sound treatment under car audio, after the subwoofers, and say so on the dial and in the description', () => {
    const audio = serviceByValue('car-audio')!;
    expect(audio.includes).toEqual(['Head units', 'Speakers', 'Amps', 'Subwoofers', 'Sound treatment']);
    expect(audio.dial.lines.join(' ')).toMatch(/sound treatment/);
    expect(audio.seoDescription).toMatch(/subwoofers and sound treatment/);
  });
});
