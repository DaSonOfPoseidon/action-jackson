import { withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { provideSite } from '@aj/shared';
import { adminUnauthorizedInterceptor } from '../session/unauthorized.interceptor';
import { AttachmentsPanel } from './attachments-panel';
import { type OwnerKind } from './attachment-models';

const turn = () => new Promise((resolve) => setTimeout(resolve, 0));
const QUOTE = '12345678';
const LIST = `/api/admin/lan/quotes/${QUOTE}/attachments`;
const ONE = '0198f3a0-0000-7000-8000-0000000000a1';
const TWO = '0198f3a0-0000-7000-8000-0000000000a2';

const item = (id: string, overrides: Record<string, unknown> = {}) => ({
  id,
  fileName: 'plan.pdf',
  contentType: 'application/pdf',
  sizeBytes: 42_189,
  uploadedBy: 'admin@example.com',
  createdAt: '2026-11-20T21:30:00+00:00',
  ...overrides,
});

const problem = (status: number, extra: object = {}) => ({ type: 'about:blank', title: 'Problem', status, ...extra });

async function setup(options: { site?: string; kind?: OwnerKind; owner?: string; items?: unknown[] | null } = {}) {
  TestBed.configureTestingModule({
    providers: [provideSite('admin', withInterceptors([adminUnauthorizedInterceptor])), provideHttpClientTesting(), provideRouter([])],
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(AttachmentsPanel);
  fixture.componentRef.setInput('site', options.site ?? 'lan');
  fixture.componentRef.setInput('kind', options.kind ?? 'quotes');
  fixture.componentRef.setInput('owner', options.owner ?? QUOTE);
  document.body.appendChild(fixture.nativeElement);
  const root = fixture.nativeElement as HTMLElement;
  const settle = async () => {
    await turn();
    await fixture.whenStable();
  };
  await settle();
  if (options.items !== null && options.site === undefined && options.owner === undefined) {
    http.expectOne({ method: 'GET', url: LIST }).flush({ items: options.items ?? [] });
    await settle();
  }
  const $ = <T extends HTMLElement>(selector: string) => root.querySelector<T>(selector)!;
  const text = () => root.textContent!.replace(/\s+/g, ' ').trim();
  const pick = async (files: File[]) => {
    const input = $<HTMLInputElement>('#files-input');
    Object.defineProperty(input, 'files', { value: files, configurable: true });
    input.dispatchEvent(new Event('change', { bubbles: true }));
    await settle();
  };
  const uploads = () => http.match({ method: 'POST', url: LIST });
  return { fixture, root, http, settle, $, text, pick, uploads };
}

const file = (name: string, bytes = 'x') => new File([bytes], name);

describe('AttachmentsPanel', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  describe('the list', () => {
    it('shows each file with its name as a download link, a type word, a size, who added it and when (Chicago time)', async () => {
      const { root, text } = await setup({
        items: [item(ONE), item(TWO, { fileName: 'notes.txt', contentType: 'text/plain; charset=utf-8', sizeBytes: 812, uploadedBy: 'b@example.com' })],
      });

      const links = [...root.querySelectorAll<HTMLAnchorElement>('a.file-name')];
      expect(links.map((a) => a.textContent!.trim())).toEqual(['plan.pdf', 'notes.txt']);
      expect(links[0].getAttribute('href')).toBe(`/api/admin/lan/quotes/${QUOTE}/attachments/${ONE}`);
      expect(text()).toContain('PDF · 41.2 kB · Added by admin@example.com on Nov 20, 2026, 3:30 PM');
      expect(text()).toContain('Text · 812 bytes · Added by b@example.com');
    });

    it('says when no file is attached', async () => {
      const { text } = await setup({ items: [] });
      expect(text()).toContain('No file is attached yet.');
    });

    it('is a panel titled Files with a labelled file picker that accepts several files', async () => {
      const { $, root } = await setup({ items: [] });
      expect(root.querySelector('h2')!.textContent).toBe('Files');
      const input = $<HTMLInputElement>('#files-input');
      expect(input.type).toBe('file');
      expect(input.multiple).toBe(true);
      expect(root.querySelector('label[for="files-input"]')!.textContent).toContain('Add files');
    });

    it('shows nothing from an owner that cannot be named, and makes no call', async () => {
      const { text, http } = await setup({ site: 'main', owner: '12345678' });
      expect(text()).toContain('cannot be attached');
      http.expectNone(() => true);
    });

    it('says it could not load the files, and tries again on retry', async () => {
      const { http, settle, text, root } = await setup({ items: null });
      http.expectOne({ method: 'GET', url: LIST }).flush(problem(500), { status: 500, statusText: 'Server Error' });
      await settle();
      expect(text()).toContain('could not be loaded');

      root.querySelector<HTMLButtonElement>('button')!.click();
      await settle();
      http.expectOne({ method: 'GET', url: LIST }).flush({ items: [item(ONE)] });
      await settle();
      expect(text()).toContain('plan.pdf');
    });

    it('does not show an answer it cannot read', async () => {
      const { http, settle, text } = await setup({ items: null });
      http.expectOne({ method: 'GET', url: LIST }).flush({ items: [{ id: 'bad' }] });
      await settle();
      expect(text()).toContain('could not read');
    });
  });

  describe('adding files', () => {
    it('sends each file as its own request, in turn, and reads the list again after each', async () => {
      const { http, settle, pick, uploads, text } = await setup({ items: [] });

      await pick([file('a.pdf'), file('b.png')]);

      expect(text()).toContain('a.pdf: Sending…');
      expect(text()).toContain('b.png: Waiting to be sent.');
      const first = uploads();
      expect(first).toHaveLength(1);
      expect(first[0].request.body).toBeInstanceOf(FormData);
      expect((first[0].request.body as FormData).get('file')).toBeInstanceOf(File);
      expect(((first[0].request.body as FormData).get('file') as File).name).toBe('a.pdf');

      first[0].flush(item(ONE, { fileName: 'a.pdf' }));
      await settle();
      http.expectOne({ method: 'GET', url: LIST }).flush({ items: [item(ONE, { fileName: 'a.pdf' })] });
      await settle();

      const second = uploads();
      expect(second).toHaveLength(1);
      expect(((second[0].request.body as FormData).get('file') as File).name).toBe('b.png');
      second[0].flush(item(TWO, { fileName: 'b.png', contentType: 'image/png' }));
      await settle();
      http.expectOne({ method: 'GET', url: LIST }).flush({ items: [item(ONE, { fileName: 'a.pdf' }), item(TWO, { fileName: 'b.png', contentType: 'image/png' })] });
      await settle();

      expect(text()).toContain('a.pdf: Added.');
      expect(text()).toContain('b.png: Added.');
      expect(text()).toContain('PNG');
    });

    it('shows the progress of the file that is going', async () => {
      const { http, settle, pick, uploads, text } = await setup({ items: [] });
      await pick([file('a.pdf')]);

      const [request] = uploads();
      request.event({ type: 1 /* UploadProgress */, loaded: 25, total: 100 } as never);
      await settle();

      expect(text()).toContain('a.pdf: Sending… 25%');
      request.flush(item(ONE));
      await settle();
      http.expectOne({ method: 'GET', url: LIST }).flush({ items: [item(ONE)] });
    });

    it("says the API's sentence for a file it refused and goes on to the next", async () => {
      const { http, settle, pick, uploads, text } = await setup({ items: [] });
      await pick([file('setup.exe'), file('b.pdf')]);

      uploads()[0].flush(
        problem(400, { errors: { file: ["This type of file can't be attached. Use PDF, JPEG, PNG, GIF, text, DOC or DOCX."] } }),
        { status: 400, statusText: 'Bad Request' },
      );
      await settle();

      expect(text()).toContain("setup.exe: Not added. This type of file can't be attached. Use PDF, JPEG, PNG, GIF, text, DOC or DOCX.");
      const next = uploads();
      expect(next).toHaveLength(1);
      next[0].flush(item(ONE, { fileName: 'b.pdf' }));
      await settle();
      http.expectOne({ method: 'GET', url: LIST }).flush({ items: [item(ONE, { fileName: 'b.pdf' })] });
      await settle();
      expect(text()).toContain('b.pdf: Added.');
    });

    it.each([
      [409, 'This quote already has 20 files. Remove one first.'],
      [413, 'That file is too large. The limit is 50 MiB.'],
      [503, 'File storage is not set up.'],
    ])('says the API\'s sentence for a %s', async (status, detail) => {
      const { settle, pick, uploads, text } = await setup({ items: [] });
      await pick([file('a.pdf')]);

      uploads()[0].flush(problem(status, { detail }), { status, statusText: 'x' });
      await settle();

      expect(text()).toContain(`a.pdf: Not added. ${detail}`);
    });

    it('stops at a server that cannot be reached and says the rest were not sent', async () => {
      const { settle, pick, uploads, text } = await setup({ items: [] });
      await pick([file('a.pdf'), file('b.pdf'), file('c.pdf')]);

      uploads()[0].error(new ProgressEvent('error'), { status: 0, statusText: 'Unknown' });
      await settle();

      expect(text()).toContain("a.pdf: Not added. The admin can't reach its server right now.");
      expect(text()).toContain('b.pdf: Not added. Not sent');
      expect(text()).toContain('c.pdf: Not added. Not sent');
      expect(uploads()).toHaveLength(0);
    });

    it('refuses more than 5 files in one pick, sends nothing and says how many were chosen', async () => {
      const { pick, uploads, text, root } = await setup({ items: [] });

      await pick(['a', 'b', 'c', 'd', 'e', 'f'].map((n) => file(`${n}.pdf`)));

      expect(text()).toContain('Choose at most 5 files at a time. You chose 6. Nothing was sent.');
      expect(root.querySelector('#files-pick-error')!.getAttribute('role')).toBe('alert');
      expect(root.querySelector('#files-input')!.getAttribute('aria-invalid')).toBe('true');
      expect(uploads()).toHaveLength(0);
    });

    it('takes exactly 5 files', async () => {
      const { settle, pick, uploads, text } = await setup({ items: [] });
      await pick(['a', 'b', 'c', 'd', 'e'].map((n) => file(`${n}.pdf`)));
      expect(text()).not.toContain('Choose at most');
      // All five go, one request at a time.
      for (let sent = 0; sent < 5; sent++) {
        const next = uploads();
        expect(next).toHaveLength(1);
        next[0].flush(problem(400, { errors: { file: ['No.'] } }), { status: 400, statusText: 'Bad Request' });
        await settle();
      }
    });

    it('refuses a file over 50 MiB in the page, without sending it, and sends the others', async () => {
      const { http, settle, pick, uploads, text } = await setup({ items: [] });
      const big = file('huge.pdf');
      Object.defineProperty(big, 'size', { value: 50 * 1024 * 1024 + 1 });
      const exact = file('edge.pdf');
      Object.defineProperty(exact, 'size', { value: 50 * 1024 * 1024 });

      await pick([big, exact]);

      expect(text()).toContain('huge.pdf: Not added. That file is over 50 MiB, the most that can be attached. It was not sent.');
      const sent = uploads();
      expect(sent).toHaveLength(1);
      expect(((sent[0].request.body as FormData).get('file') as File).name).toBe('edge.pdf');
      sent[0].flush(item(ONE));
      await settle();
      http.expectOne({ method: 'GET', url: LIST }).flush({ items: [item(ONE)] });
    });

    it('does not decide the type: a file of any name is sent and the API answers', async () => {
      const { settle, pick, uploads } = await setup({ items: [] });
      await pick([file('script.exe')]);
      const sent = uploads();
      expect(sent).toHaveLength(1);
      sent[0].flush(problem(400, { errors: { file: ['No.'] } }), { status: 400, statusText: 'Bad Request' });
      await settle();
    });

    it('does nothing when no file was chosen', async () => {
      const { pick, uploads } = await setup({ items: [] });
      await pick([]);
      expect(uploads()).toHaveLength(0);
    });
  });

  describe('removing a file', () => {
    it('asks first, in the page, and leaves the file when kept', async () => {
      const { $, settle, text, http } = await setup({ items: [item(ONE)] });

      $<HTMLButtonElement>('.file-actions button').click();
      await settle();
      expect(text()).toContain('Remove this file?');
      [...document.querySelectorAll<HTMLButtonElement>('.ask button')].find((b) => b.textContent!.includes('Keep it'))!.click();
      await settle();

      expect(text()).not.toContain('Remove this file?');
      http.expectNone({ method: 'DELETE', url: `${LIST}/${ONE}` });
    });

    it('deletes after the question and reads the list again', async () => {
      const { $, settle, text, http } = await setup({ items: [item(ONE)] });
      $<HTMLButtonElement>('.file-actions button').click();
      await settle();

      [...document.querySelectorAll<HTMLButtonElement>('.ask button')].find((b) => b.textContent!.includes('Yes, remove it'))!.click();
      await settle();
      http.expectOne({ method: 'DELETE', url: `${LIST}/${ONE}` }).flush(null, { status: 204, statusText: 'No Content' });
      await settle();
      http.expectOne({ method: 'GET', url: LIST }).flush({ items: [] });
      await settle();

      expect(text()).toContain('Removed plan.pdf.');
      expect(text()).toContain('No file is attached yet.');
    });

    it('treats a file that is already gone as removed', async () => {
      const { $, settle, text, http } = await setup({ items: [item(ONE)] });
      $<HTMLButtonElement>('.file-actions button').click();
      await settle();

      [...document.querySelectorAll<HTMLButtonElement>('.ask button')].find((b) => b.textContent!.includes('Yes, remove it'))!.click();
      await settle();
      http.expectOne({ method: 'DELETE', url: `${LIST}/${ONE}` }).flush(problem(404), { status: 404, statusText: 'Not Found' });
      await settle();
      http.expectOne({ method: 'GET', url: LIST }).flush({ items: [] });
      await settle();

      expect(text()).toContain('plan.pdf was already removed.');
    });

    it('says what went wrong and keeps the file when the removal fails', async () => {
      const { $, settle, text, http } = await setup({ items: [item(ONE)] });
      $<HTMLButtonElement>('.file-actions button').click();
      await settle();

      [...document.querySelectorAll<HTMLButtonElement>('.ask button')].find((b) => b.textContent!.includes('Yes, remove it'))!.click();
      await settle();
      http.expectOne({ method: 'DELETE', url: `${LIST}/${ONE}` }).flush(problem(500), { status: 500, statusText: 'x' });
      await settle();

      expect(text()).toContain('could not be loaded');
      expect(text()).toContain('plan.pdf');
    });
  });
});
