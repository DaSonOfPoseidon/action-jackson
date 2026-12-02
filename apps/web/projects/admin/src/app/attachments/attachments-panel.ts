import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { formatWhen } from '../consultations/consultation-models';
import { statusOf } from '../consultations/consultation-api';
import { type AdminStatusState, AdminStatus } from '../ui/admin-status';
import { DetailPanel } from '../ui/detail-panel';
import { AttachmentApi } from './attachment-api';
import {
  ACCEPT,
  type AttachmentItem,
  MAX_FILES_PER_PICK,
  MAX_FILE_BYTES,
  type OwnerKind,
  TOO_LARGE_SENTENCE,
  TOO_MANY_SENTENCE,
  formatSize,
  isOwnerRoute,
  typeWord,
} from './attachment-models';

// What one chosen file has come to, in words.
interface FileResult {
  readonly name: string;
  readonly state: 'waiting' | 'sending' | 'added' | 'refused';
  // The percent sent while sending; null when the browser cannot say.
  readonly percent: number | null;
  readonly sentence?: string;
}

type Load = 'loading' | 'ready' | 'failed';

const NOT_SENT = 'Not sent: the earlier file could not be sent.';

// The "Files" panel of a quote, an invoice or an appointment: the files attached (name, type word, size, who added it and when,
// each a plain download link), a picker that takes up to 5 files at a time and sends them one request each, in turn, with
// progress and a result in words for every file, and a removal that asks first, in the page. The page never decides what a file
// is: the API does, from its bytes, and its sentence is what is shown when a file is refused. The list is read from the API again
// after every change.
@Component({
  selector: 'aj-attachments-panel',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [AdminStatus, DetailPanel],
  styleUrl: './attachments-panel.css',
  template: `
    <aj-detail-panel heading="Files" titleId="files-title">
      @if (!valid()) {
        <p class="muted">Files cannot be attached to this record.</p>
      } @else {
        @switch (load()) {
          @case ('loading') {
            <p class="muted">Loading the files…</p>
          }
          @case ('failed') {
            <aj-admin-status [state]="loadStatus()" [retryable]="true" (retry)="reload()" />
          }
          @case ('ready') {
            @if (items().length === 0) {
              <p class="muted">No file is attached yet.</p>
            } @else {
              <ul class="files">
                @for (item of items(); track item.id) {
                  <li class="file">
                    <div class="file-main">
                      @if (href(item); as link) {
                        <a class="file-name" [href]="link">{{ item.fileName }}</a>
                      } @else {
                        <span class="file-name">{{ item.fileName }}</span>
                      }
                      <span class="file-meta muted">
                        {{ word(item) }} · <span class="num">{{ size(item) }}</span> · Added by {{ item.uploadedBy }} on {{ when(item) }}
                      </span>
                    </div>
                    <div class="file-actions">
                      @if (confirming() === item.id) {
                        <span class="ask" role="group" [attr.aria-label]="'Remove ' + item.fileName">
                          <span>Remove this file?</span>
                          <button type="button" class="btn btn-primary" [disabled]="removing()" [attr.aria-busy]="removing()" (click)="remove(item)">
                            {{ removing() ? 'Removing…' : 'Yes, remove it' }}
                          </button>
                          <button type="button" class="btn btn-quiet" [disabled]="removing()" (click)="keep()">Keep it</button>
                        </span>
                      } @else {
                        <button type="button" class="btn btn-quiet" (click)="ask(item)">
                          Remove<span class="sr-only"> {{ item.fileName }}</span>
                        </button>
                      }
                    </div>
                  </li>
                }
              </ul>
            }
            <aj-admin-status class="remove-status" [state]="removeStatus()" />
          }
        }

        <div class="adder">
          <div class="field">
            <label for="files-input">Add files</label>
            <input
              id="files-input"
              class="file-input"
              type="file"
              multiple
              [accept]="accept"
              [disabled]="busy()"
              [attr.aria-describedby]="'files-hint' + (pickError() ? ' files-pick-error' : '')"
              [attr.aria-invalid]="pickError() ? 'true' : null"
              (change)="picked($event)"
            />
            <p id="files-hint" class="muted hint">Up to {{ maxFiles }} files at a time, each up to 50 MiB: PDF, JPEG, PNG, GIF, text, DOC or DOCX. They are sent one after the other.</p>
            @if (pickError(); as sentence) {
              <p id="files-pick-error" class="field-error" role="alert">
                <span class="sr-only">Error: </span>{{ sentence }}
              </p>
            }
          </div>

          <div class="results" role="status" aria-live="polite">
            @if (results().length > 0) {
              <ul>
                @for (result of results(); track $index) {
                  <li [class.refused]="result.state === 'refused'">
                    <span class="result-name">{{ result.name }}</span>:
                    @switch (result.state) {
                      @case ('waiting') {
                        Waiting to be sent.
                      }
                      @case ('sending') {
                        Sending…
                        @if (result.percent !== null) {
                          <span class="num">{{ result.percent }}%</span>
                        }
                      }
                      @case ('added') {
                        Added.
                      }
                      @case ('refused') {
                        <strong>Not added.</strong> {{ result.sentence }}
                      }
                    }
                  </li>
                }
              </ul>
            }
          </div>
        </div>
      }
    </aj-detail-panel>
  `,
})
export class AttachmentsPanel {
  private readonly api = inject(AttachmentApi);

  // The site, the kind of record and its number (or id) as the page has them. A value that cannot name a record shows no files.
  readonly site = input.required<string>();
  readonly kind = input.required<OwnerKind>();
  readonly owner = input.required<string>();

  protected readonly accept = ACCEPT;
  protected readonly maxFiles = MAX_FILES_PER_PICK;
  protected readonly valid = computed(() => isOwnerRoute(this.site(), this.kind(), this.owner()));
  protected readonly load = signal<Load>('loading');
  protected readonly items = signal<readonly AttachmentItem[]>([]);
  protected readonly loadStatus = signal<AdminStatusState>({ kind: 'idle' });
  protected readonly results = signal<readonly FileResult[]>([]);
  protected readonly pickError = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly confirming = signal<string | null>(null);
  protected readonly removing = signal(false);
  protected readonly removeStatus = signal<AdminStatusState>({ kind: 'idle' });

  // Newest request wins: an answer for a record the page no longer shows is dropped.
  private generation = 0;

  constructor() {
    effect(() => {
      this.site();
      this.kind();
      this.owner();
      untracked(() => void this.reload());
    });
  }

  protected word(item: AttachmentItem): string {
    return typeWord(item.contentType);
  }

  protected size(item: AttachmentItem): string {
    return formatSize(item.sizeBytes);
  }

  protected when(item: AttachmentItem): string {
    return formatWhen(item.createdAt);
  }

  protected href(item: AttachmentItem): string | null {
    return this.api.downloadHref(this.site(), this.kind(), this.owner(), item.id);
  }

  protected async reload(): Promise<void> {
    if (!this.valid()) {
      return;
    }
    const mine = ++this.generation;
    const hadItems = this.load() === 'ready';
    if (!hadItems) {
      this.load.set('loading');
    }
    const result = await this.api.list(this.site(), this.kind(), this.owner());
    if (mine !== this.generation) {
      return;
    }
    if (result.kind === 'ok') {
      this.items.set(result.value);
      this.load.set('ready');
    } else if (hadItems) {
      // A refresh that failed leaves what is shown, and says so.
      this.removeStatus.set(statusOf(result, 'files'));
    } else {
      this.loadStatus.set(statusOf(result, 'files'));
      this.load.set('failed');
    }
  }

  protected async picked(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const files = Array.from(input.files ?? []);
    // The picker is emptied so that choosing the same file again is a change.
    input.value = '';
    this.pickError.set(null);
    if (files.length === 0 || this.busy()) {
      return;
    }
    if (files.length > MAX_FILES_PER_PICK) {
      this.results.set([]);
      this.pickError.set(TOO_MANY_SENTENCE(files.length));
      return;
    }
    this.busy.set(true);
    this.removeStatus.set({ kind: 'idle' });
    this.results.set(files.map((file) => ({ name: file.name, state: 'waiting', percent: null })));
    try {
      await this.sendAll(files);
    } finally {
      this.busy.set(false);
    }
  }

  // One request per file, in turn. A file over the limit is refused here without being sent (the API checks as well).
  private async sendAll(files: readonly File[]): Promise<void> {
    let stopped = false;
    for (const [index, file] of files.entries()) {
      if (stopped) {
        this.setResult(index, { state: 'refused', sentence: NOT_SENT });
        continue;
      }
      if (file.size > MAX_FILE_BYTES) {
        this.setResult(index, { state: 'refused', sentence: TOO_LARGE_SENTENCE });
        continue;
      }
      this.setResult(index, { state: 'sending', percent: 0 });
      const outcome = await this.api.upload(this.site(), this.kind(), this.owner(), file, (percent) =>
        this.setResult(index, { state: 'sending', percent }),
      );
      if (outcome.kind === 'ok') {
        this.setResult(index, { state: 'added' });
        await this.reload();
      } else {
        this.setResult(index, { state: 'refused', sentence: outcome.sentence });
        stopped = outcome.stop;
      }
    }
  }

  private setResult(index: number, change: Partial<FileResult>): void {
    this.results.update((all) => all.map((result, at) => (at === index ? { ...result, percent: null, ...change } : result)));
  }

  protected ask(item: AttachmentItem): void {
    this.removeStatus.set({ kind: 'idle' });
    this.confirming.set(item.id);
  }

  protected keep(): void {
    this.confirming.set(null);
  }

  protected async remove(item: AttachmentItem): Promise<void> {
    if (this.removing()) {
      return;
    }
    this.removing.set(true);
    this.removeStatus.set({ kind: 'working', text: 'Removing the file…' });
    const result = await this.api.remove(this.site(), this.kind(), this.owner(), item.id);
    this.removing.set(false);
    if (result.kind === 'ok' || result.kind === 'not-found') {
      // A file that is already gone is what the admin wanted.
      this.confirming.set(null);
      this.removeStatus.set({ kind: 'done', text: result.kind === 'ok' ? `Removed ${item.fileName}.` : `${item.fileName} was already removed.` });
      await this.reload();
      return;
    }
    this.removeStatus.set(statusOf(result, 'file'));
  }
}
