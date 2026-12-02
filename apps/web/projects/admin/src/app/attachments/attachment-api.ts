import { Injectable, inject } from '@angular/core';
import { type ApiProblem, ApiClient, isOffline } from '@aj/shared';
import { firstValueFrom } from 'rxjs';
import { type Outcome, failureOf } from '../consultations/consultation-api';
import { type Site } from '../consultations/consultation-models';
import { ADMIN_OFFLINE_COPY } from '../ui/admin-frame';
import { FAILED_COPY } from '../ui/admin-status';
import { type AttachmentItem, type OwnerKind, isAttachmentId, isOwnerRoute, parseAttachment, parseAttachmentList } from './attachment-models';

const UNREADABLE_ANSWER = 'The admin got an answer it could not read.';

// What an upload came to, for one file: the stored item, or the sentence to show for it. `stop` is true when the next files would
// fail the same way (the server cannot be reached, or too many uploads were made): the caller does not try them.
export type UploadOutcome =
  | { readonly kind: 'ok'; readonly item: AttachmentItem }
  | { readonly kind: 'failed'; readonly sentence: string; readonly stop: boolean };

// The admin's calls for the files of a quote, an invoice or an appointment. Every call is a user action in the browser.
@Injectable({ providedIn: 'root' })
export class AttachmentApi {
  private readonly api = inject(ApiClient);

  // The path of one owner's files, or null for values that cannot name an owner: those are "not found" without a call.
  private base(site: string, kind: OwnerKind, owner: string): string | null {
    return isOwnerRoute(site, kind, owner) ? `${site}/${kind}/${owner}/attachments` : null;
  }

  // Where a file is downloaded from: a plain link to the API, which the session cookie carries. The API sends it as an attachment.
  downloadHref(site: string, kind: OwnerKind, owner: string, id: string): string | null {
    const base = this.base(site, kind, owner);
    return base !== null && isAttachmentId(id) ? `/api/admin/${base}/${id}` : null;
  }

  async list(site: Site | string, kind: OwnerKind, owner: string): Promise<Outcome<AttachmentItem[]>> {
    const base = this.base(site, kind, owner);
    if (base === null) {
      return { kind: 'not-found' };
    }
    let body: unknown;
    try {
      body = await firstValueFrom(this.api.get<unknown>(base));
    } catch (error) {
      return failureOf(error as ApiProblem, []);
    }
    const items = parseAttachmentList(body);
    return items === null ? { kind: 'failed', detail: UNREADABLE_ANSWER } : { kind: 'ok', value: items };
  }

  // One file, as one request. `progress` is called with the percent sent (null when the browser cannot say).
  upload(site: string, kind: OwnerKind, owner: string, file: File, progress: (percent: number | null) => void): Promise<UploadOutcome> {
    const base = this.base(site, kind, owner);
    if (base === null) {
      return Promise.resolve({ kind: 'failed', sentence: 'That record could not be found.', stop: true });
    }
    const form = new FormData();
    form.append('file', file, file.name);
    return new Promise<UploadOutcome>((resolve) => {
      this.api.upload<unknown>(base, form).subscribe({
        next: (event) => {
          if (event.kind === 'progress') {
            progress(event.total ? Math.min(100, Math.floor((event.loaded * 100) / event.total)) : null);
            return;
          }
          const item = parseAttachment(event.body);
          resolve(item === null ? { kind: 'failed', sentence: UNREADABLE_ANSWER, stop: false } : { kind: 'ok', item });
        },
        error: (problem: ApiProblem) => resolve({ kind: 'failed', sentence: sentenceOf(problem), stop: stops(problem) }),
      });
    });
  }

  async remove(site: string, kind: OwnerKind, owner: string, id: string): Promise<Outcome<null>> {
    const base = this.base(site, kind, owner);
    if (base === null || !isAttachmentId(id)) {
      return { kind: 'not-found' };
    }
    try {
      await firstValueFrom(this.api.delete<unknown>(`${base}/${id}`), { defaultValue: null });
    } catch (error) {
      return failureOf(error as ApiProblem, []);
    }
    return { kind: 'ok', value: null };
  }
}

// The words for a refused upload: the API's own sentence (a 400 puts it on the field "file"), or one for what the page knows.
export function sentenceOf(problem: ApiProblem): string {
  if (problem.status === 0) {
    return ADMIN_OFFLINE_COPY;
  }
  if (problem.status === 400) {
    return problem.errors?.['file']?.[0] ?? problem.detail ?? FAILED_COPY;
  }
  return problem.detail ?? FAILED_COPY;
}

// A server that cannot be reached, a refusing limiter and a storage that is down fail the next file too.
function stops(problem: ApiProblem): boolean {
  return isOffline(problem) || problem.status === 429;
}
