import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Text, textParts } from './text';

@Component({ imports: [Text], template: '<p><aj-text [value]="value" /></p>' })
class Host {
  value = 'from $PLACEHOLDER, before parts';
}

describe('textParts', () => {
  it('splits at the word PLACEHOLDER and keeps everything else', () => {
    expect(textParts('a PLACEHOLDER b PLACEHOLDER')).toEqual([
      { text: 'a ', placeholder: false },
      { text: 'PLACEHOLDER', placeholder: true },
      { text: ' b ', placeholder: false },
      { text: 'PLACEHOLDER', placeholder: true },
    ]);
    expect(textParts('plain')).toEqual([{ text: 'plain', placeholder: false }]);
    expect(textParts('')).toEqual([]);
  });
});

describe('Text', () => {
  it('shows PLACEHOLDER as a chip and adds no white space around the parts', async () => {
    const fixture = TestBed.createComponent(Host);
    await fixture.whenStable();
    const p = (fixture.nativeElement as HTMLElement).querySelector('p')!;
    expect(p.textContent).toBe('from $PLACEHOLDER, before parts');
    expect(p.querySelectorAll('.ph').length).toBe(1);
    expect(p.querySelector('.ph')!.textContent).toBe('PLACEHOLDER');
  });
});
