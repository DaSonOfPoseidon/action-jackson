import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { AdminStatus, type AdminStatusState } from './admin-status';
import { AppointmentStatusBadge, InvoiceStatusBadge, QuoteStatusBadge, SiteBadge, StatusBadge } from './badges';
import { DetailPanel } from './detail-panel';
import { FilterBar } from './filter-bar';
import { StatusTrack } from './status-track';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));

async function render<T>(type: new () => T, inputs: Record<string, unknown>) {
  const fixture = TestBed.createComponent(type);
  for (const [name, value] of Object.entries(inputs)) {
    fixture.componentRef.setInput(name, value);
  }
  document.body.appendChild(fixture.nativeElement);
  await fixture.whenStable();
  return { fixture, root: fixture.nativeElement as HTMLElement };
}

describe('StatusBadge', () => {
  it.each([
    ['New', 'New', 'badge-new'],
    ['Contacted', 'Contacted', 'badge-active'],
    ['ConsultationScheduled', 'Consultation scheduled', 'badge-active'],
    ['Quoted', 'Quoted', 'badge-active'],
    ['Booked', 'Booked', 'badge-active'],
    ['Completed', 'Completed', 'badge-done'],
    ['Closed', 'Closed', 'badge-closed'],
  ])('says %s in words, with its own look', async (status, words, tone) => {
    const { root } = await render(StatusBadge, { status });
    const badge = root.querySelector('.badge')!;

    expect(badge.textContent!.replace('✓', '').trim()).toBe(words);
    expect(badge.classList.contains(tone)).toBe(true);
  });

  it('adds a check, hidden from a screen reader, to Completed only', async () => {
    const done = await render(StatusBadge, { status: 'Completed' });
    const open = await render(StatusBadge, { status: 'Booked' });

    expect(done.root.querySelector('[aria-hidden="true"]')?.textContent).toBe('✓');
    expect(open.root.querySelector('[aria-hidden]')).toBeNull();
  });

  it('shows a status it does not know as it came, with no look of its own', async () => {
    const { root } = await render(StatusBadge, { status: 'Archived' });

    expect(root.querySelector('.badge')!.textContent).toBe('Archived');
  });
});

describe('QuoteStatusBadge', () => {
  it.each([
    ['Pending', 'Pending', 'badge-new'],
    ['Reviewed', 'Reviewed', 'badge-active'],
    ['Approved', 'Approved', 'badge-active'],
    ['Rejected', 'Rejected', 'badge-closed'],
    ['Completed', 'Completed', 'badge-done'],
  ])('says %s in words, with its own look', async (status, words, tone) => {
    const { root } = await render(QuoteStatusBadge, { status });
    const badge = root.querySelector('.badge')!;

    expect(badge.textContent!.replace('✓', '').trim()).toBe(words);
    expect(badge.classList.contains(tone)).toBe(true);
  });

  it('adds a check, hidden from a screen reader, to Completed only', async () => {
    const done = await render(QuoteStatusBadge, { status: 'Completed' });
    const open = await render(QuoteStatusBadge, { status: 'Approved' });

    expect(done.root.querySelector('[aria-hidden="true"]')?.textContent).toBe('✓');
    expect(open.root.querySelector('[aria-hidden]')).toBeNull();
  });

  it('shows a status it does not know as it came, with no look of its own', async () => {
    const { root } = await render(QuoteStatusBadge, { status: 'Archived' });

    expect(root.querySelector('.badge')!.textContent).toBe('Archived');
  });
});

describe('InvoiceStatusBadge', () => {
  it.each([
    ['Draft', 'Draft', 'badge-active'],
    ['Sent', 'Sent', 'badge-active'],
    ['Overdue', 'Overdue', 'badge-new'],
    ['Paid', 'Paid', 'badge-done'],
    ['Cancelled', 'Cancelled', 'badge-closed'],
  ])('says %s in words, with its own look', async (status, words, tone) => {
    const { root } = await render(InvoiceStatusBadge, { status });
    const badge = root.querySelector('.badge')!;

    expect(badge.textContent!.replace('✓', '').trim()).toBe(words);
    expect(badge.classList.contains(tone)).toBe(true);
  });

  it('adds a check, hidden from a screen reader, to Paid only', async () => {
    const done = await render(InvoiceStatusBadge, { status: 'Paid' });
    const open = await render(InvoiceStatusBadge, { status: 'Overdue' });

    expect(done.root.querySelector('[aria-hidden="true"]')?.textContent).toBe('✓');
    expect(open.root.querySelector('[aria-hidden]')).toBeNull();
  });

  it('shows a status it does not know as it came, with no look of its own', async () => {
    const { root } = await render(InvoiceStatusBadge, { status: 'Void' });

    expect(root.querySelector('.badge')!.textContent).toBe('Void');
  });
});

describe('AppointmentStatusBadge', () => {
  it.each([
    ['Scheduled', 'Scheduled', 'badge-active'],
    ['Confirmed', 'Confirmed', 'badge-active'],
    ['InProgress', 'In progress', 'badge-active'],
    ['Completed', 'Completed', 'badge-done'],
    ['Cancelled', 'Cancelled', 'badge-closed'],
    ['NoShow', 'No show', 'badge-closed'],
    ['NeedsReview', 'Needs review', 'badge-new'],
  ])('says %s in words, with its own look', async (status, words, tone) => {
    const { root } = await render(AppointmentStatusBadge, { status });
    const badge = root.querySelector('.badge')!;

    expect(badge.textContent!.replace('✓', '').trim()).toBe(words);
    expect(badge.classList.contains(tone)).toBe(true);
  });

  it('adds a check, hidden from a screen reader, to Completed only', async () => {
    const done = await render(AppointmentStatusBadge, { status: 'Completed' });
    const open = await render(AppointmentStatusBadge, { status: 'Confirmed' });

    expect(done.root.querySelector('[aria-hidden="true"]')?.textContent).toBe('✓');
    expect(open.root.querySelector('[aria-hidden]')).toBeNull();
  });

  it('shows a status it does not know as it came, with no look of its own', async () => {
    const { root } = await render(AppointmentStatusBadge, { status: 'Archived' });

    expect(root.querySelector('.badge')!.textContent).toBe('Archived');
  });
});

describe('SiteBadge', () => {
  it('names the site and wears its colour', async () => {
    const lan = await render(SiteBadge, { site: 'lan' });
    const car = await render(SiteBadge, { site: 'car' });

    expect(lan.root.textContent).toBe('Networking');
    expect(lan.root.querySelector('.badge-lan')).not.toBeNull();
    expect(car.root.textContent).toBe('Car audio');
    expect(car.root.querySelector('.badge-car')).not.toBeNull();
  });
});

describe('StatusTrack', () => {
  const marks = (root: HTMLElement) => [...root.querySelectorAll('li')].map((li) => (li.classList.contains('current') ? 'current' : li.classList.contains('done') ? 'done' : 'todo'));

  it('fills the marks up to the current status', async () => {
    const { root } = await render(StatusTrack, { status: 'Quoted' });

    expect(marks(root)).toEqual(['done', 'done', 'done', 'current', 'todo', 'todo']);
  });

  it('has the current mark at New for a new request and at Completed for a finished one', async () => {
    expect(marks((await render(StatusTrack, { status: 'New' })).root)).toEqual(['current', 'todo', 'todo', 'todo', 'todo', 'todo']);
    expect(marks((await render(StatusTrack, { status: 'Completed' })).root)).toEqual(['done', 'done', 'done', 'done', 'done', 'current']);
  });

  it('has no current mark for Closed, which is off the line', async () => {
    const { root } = await render(StatusTrack, { status: 'Closed' });

    expect(marks(root)).toEqual(['todo', 'todo', 'todo', 'todo', 'todo', 'todo']);
    expect(root.querySelector('.closed')).not.toBeNull();
  });

  it('is hidden from a screen reader in its compact form: the badge beside it says the word', async () => {
    const { root } = await render(StatusTrack, { status: 'Booked' });

    expect(root.querySelector('ol')!.getAttribute('aria-hidden')).toBe('true');
    expect(root.querySelector('.step-label')).toBeNull();
  });

  it('names every step in its full form, marks the current one and says which are done', async () => {
    const { root } = await render(StatusTrack, { status: 'Contacted', full: true });

    expect(root.querySelector('ol')!.getAttribute('aria-hidden')).toBeNull();
    expect([...root.querySelectorAll('.step-label')].map((l) => l.textContent!.trim())).toEqual([
      'New (done)',
      'Contacted',
      'Consultation scheduled',
      'Quoted',
      'Booked',
      'Completed',
    ]);
    expect(root.querySelector('[aria-current="step"]')!.textContent).toContain('Contacted');
    expect(root.querySelectorAll('[aria-current]')).toHaveLength(1);
  });
});

describe('AdminStatus', () => {
  async function status(state: AdminStatusState, inputs: Record<string, unknown> = {}) {
    return render(AdminStatus, { state, ...inputs });
  }

  it('says nothing when idle, in two live regions that are always there', async () => {
    const { root } = await status({ kind: 'idle' });

    expect(root.querySelector('[role="status"][aria-live="polite"]')!.textContent!.trim()).toBe('');
    expect(root.querySelector('[role="alert"]')!.textContent!.trim()).toBe('');
  });

  it('says progress and what was done politely', async () => {
    expect((await status({ kind: 'working', text: 'Saving…' })).root.querySelector('[role="status"]')!.textContent).toContain('Saving…');
    expect((await status({ kind: 'done', text: 'Saved.' })).root.querySelector('[role="status"]')!.textContent).toContain('Saved.');
  });

  it('says problems assertively, in the admin\'s words', async () => {
    const offline = await status({ kind: 'offline' });
    const failed = await status({ kind: 'failed' });
    const detailed = await status({ kind: 'failed', detail: 'The list could not be loaded.' });

    expect(offline.root.querySelector('[role="alert"]')!.textContent).toContain("can't reach its server");
    expect(offline.root.textContent).not.toMatch(/answers are still in the form/i);
    expect(failed.root.querySelector('[role="alert"]')!.textContent).toContain('That did not work. Try again.');
    expect(detailed.root.querySelector('[role="alert"]')!.textContent).toContain('The list could not be loaded.');
  });

  it('offers Try again with an offline or failed state only when the page can repeat the call, and says retry', async () => {
    const without = await status({ kind: 'offline' });
    const withRetry = await status({ kind: 'failed' }, { retryable: true });
    let retried = 0;
    withRetry.fixture.componentInstance.retry.subscribe(() => retried++);

    expect(without.root.querySelector('button')).toBeNull();
    withRetry.root.querySelector<HTMLButtonElement>('button')!.click();
    expect(retried).toBe(1);
  });

  it('shows the API\'s sentence for a 409 with a Reload button that says reload', async () => {
    const { fixture, root } = await status({ kind: 'conflict', detail: 'This request changed since you opened it; reload it.' }, { reloadLabel: 'Reload this request' });
    let reloaded = 0;
    fixture.componentInstance.reload.subscribe(() => reloaded++);

    expect(root.querySelector('[role="alert"]')!.textContent).toContain('This request changed since you opened it; reload it.');
    const button = root.querySelector<HTMLButtonElement>('[role="alert"] button')!;
    expect(button.textContent).toBe('Reload this request');
    button.click();
    expect(reloaded).toBe(1);
  });

  it('says how long to wait for a 429', async () => {
    const { root } = await status({ kind: 'rate-limited', detail: 'Too many admin requests.', retryAfter: 300 });

    expect(root.querySelector('[role="alert"]')!.textContent).toContain('Too many admin requests.');
    expect(root.querySelector('[role="alert"]')!.textContent).toContain('try again in 5 minutes');
  });

  it('counts the problems of an invalid save, links each to its field and focuses the summary', async () => {
    const field = document.createElement('textarea');
    field.id = 'detail-notes';
    document.body.appendChild(field);
    const { fixture, root } = await status({
      kind: 'invalid',
      errors: [{ fieldId: 'detail-notes', label: 'Admin notes', message: 'Too long.' }],
      other: ['The change could not be read.'],
    });
    await turn();
    await fixture.whenStable();

    expect(root.querySelector('.summary-title')!.textContent).toBe('2 problems to fix');
    expect(document.activeElement).toBe(root.querySelector('[role="alert"] .notice'));
    const link = root.querySelector<HTMLAnchorElement>('a')!;
    expect(link.textContent).toBe('Admin notes: Too long.');
    link.click();
    expect(document.activeElement).toBe(field);
    field.remove();
  });

  it('says "1 problem to fix" for one', async () => {
    const { root } = await status({ kind: 'invalid', errors: [], other: ['One thing.'] });

    expect(root.querySelector('.summary-title')!.textContent).toBe('1 problem to fix');
  });
});

describe('FilterBar', () => {
  @Component({ imports: [FilterBar], template: `<aj-filter-bar label="Find" [canClear]="canClear()" (apply)="applied = applied + 1" (clear)="cleared = cleared + 1"><input id="x" /></aj-filter-bar>` })
  class Host {
    canClear = signal(false);
    applied = 0;
    cleared = 0;
  }

  it('is a search landmark with its controls and a Search button', async () => {
    const { root } = await render(Host, {});

    expect(root.querySelector('form[role="search"]')!.getAttribute('aria-label')).toBe('Find');
    expect(root.querySelector('input#x')).not.toBeNull();
    expect(root.querySelector('button[type="submit"]')!.textContent).toBe('Search');
  });

  it('says apply when submitted and never submits natively', async () => {
    const { fixture, root } = await render(Host, {});
    const submit = new Event('submit', { cancelable: true });
    root.querySelector('form')!.dispatchEvent(submit);

    expect(submit.defaultPrevented).toBe(true);
    expect(fixture.componentInstance.applied).toBe(1);
  });

  it('offers Clear filters only while a filter is set', async () => {
    const { fixture, root } = await render(Host, {});
    expect(root.querySelector('button[type="button"]')).toBeNull();

    fixture.componentInstance.canClear.set(true);
    await fixture.whenStable();
    const clear = root.querySelector<HTMLButtonElement>('button[type="button"]')!;
    clear.click();

    expect(clear.textContent).toBe('Clear filters');
    expect(fixture.componentInstance.cleared).toBe(1);
  });
});

describe('DetailPanel', () => {
  it('has a heading and names its section by it', async () => {
    const { root } = await render(DetailPanel, { heading: 'Customer', titleId: 'customer-title' });

    expect(root.querySelector('h2')!.textContent).toBe('Customer');
    expect(root.querySelector('section')!.getAttribute('aria-labelledby')).toBe('customer-title');
    expect(root.querySelector('h2')!.id).toBe('customer-title');
  });
});
