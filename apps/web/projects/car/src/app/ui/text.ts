import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { PLACEHOLDER } from '../data/copy';

export interface TextPart {
  readonly text: string;
  readonly placeholder: boolean;
}

// Splits a piece of copy at the word PLACEHOLDER, so the page can show each one as a visible chip.
export function textParts(value: string): TextPart[] {
  return value
    .split(PLACEHOLDER)
    .flatMap((text, index) => (index === 0 ? [{ text, placeholder: false }] : [{ text: PLACEHOLDER, placeholder: true }, { text, placeholder: false }]))
    .filter((part) => part.text !== '');
}

// A line of copy, with PLACEHOLDER shown as a chip: dark text on the accent, so it is plain on the page that Jackson has not
// written that part yet. It is one inline run of text (no whitespace is added around the parts).
@Component({
  selector: 'aj-text',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { style: 'display: contents' },
  template: `@for (part of parts(); track $index) {@if (part.placeholder) {<span class="ph">{{ part.text }}</span>} @else {<ng-container>{{ part.text }}</ng-container>}}`,
})
export class Text {
  readonly value = input.required<string>();
  protected readonly parts = computed(() => textParts(this.value()));
}
