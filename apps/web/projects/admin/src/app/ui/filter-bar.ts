import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';

// The row of filters above a list: the page projects its controls (each a label and a field), and the bar adds the Search and
// Clear buttons. It is a search landmark. Submitting (Enter in a field, or Search) says `apply` and never submits natively;
// the page puts the values into the URL. Clear is offered only while a filter is set.
@Component({
  selector: 'aj-filter-bar',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <form role="search" [attr.aria-label]="label()" novalidate (submit)="submit($event)">
      <div class="controls"><ng-content /></div>
      <div class="actions">
        <button type="submit" class="btn btn-primary">Search</button>
        @if (canClear()) {
          <button type="button" class="btn btn-quiet" (click)="clear.emit()">Clear filters</button>
        }
      </div>
    </form>
  `,
  styles: `
    :host {
      display: block;
      margin-bottom: 1rem;
    }

    form {
      display: flex;
      flex-wrap: wrap;
      align-items: flex-end;
      gap: 0.75rem 1rem;
    }

    .controls {
      display: flex;
      flex: 1 1 24rem;
      flex-wrap: wrap;
      gap: 0.75rem 1rem;
    }

    .actions {
      display: flex;
      flex-wrap: wrap;
      gap: 0.5rem;
    }
  `,
})
export class FilterBar {
  readonly label = input('Filters');
  readonly canClear = input(false);
  readonly apply = output<void>();
  readonly clear = output<void>();

  protected submit(event: Event): void {
    event.preventDefault();
    this.apply.emit();
  }
}
