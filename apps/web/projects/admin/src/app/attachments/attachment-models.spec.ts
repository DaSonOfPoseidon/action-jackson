import { ACCEPT, MAX_FILES_PER_PICK, MAX_FILE_BYTES, formatSize, isAttachmentId, isOwnerRoute, parseAttachment, parseAttachmentList, typeWord } from './attachment-models';

const ID = '0198f3a0-0000-7000-8000-0000000000a1';
const item = (overrides: Record<string, unknown> = {}) => ({
  id: ID,
  fileName: 'plan.pdf',
  contentType: 'application/pdf',
  sizeBytes: 1234,
  uploadedBy: 'admin@example.com',
  createdAt: '2026-11-20T21:30:00+00:00',
  ...overrides,
});

describe('attachment models', () => {
  it('has the limits of the API: 50 MiB a file and 5 a pick', () => {
    expect(MAX_FILE_BYTES).toBe(52_428_800);
    expect(MAX_FILES_PER_PICK).toBe(5);
    expect(ACCEPT).toContain('.pdf');
  });

  describe('isOwnerRoute', () => {
    it('takes a quote number, an invoice number and an appointment id on a business site', () => {
      expect(isOwnerRoute('lan', 'quotes', '12345678')).toBe(true);
      expect(isOwnerRoute('car', 'invoices', 'INV-2026-0001')).toBe(true);
      expect(isOwnerRoute('lan', 'appointments', ID)).toBe(true);
    });

    it.each([
      ['main', 'quotes', '12345678'],
      ['lan', 'quotes', '1234567'],
      ['lan', 'quotes', '12345678/../x'],
      ['lan', 'invoices', '12345678'],
      ['lan', 'invoices', 'INV-2026-001'],
      ['lan', 'appointments', 'not-a-guid'],
      ['lan', 'customers', '12345678'],
      ['LAN', 'quotes', '12345678'],
      ['lan', 'quotes', 12345678],
    ])('refuses %s %s %s', (site, kind, owner) => {
      expect(isOwnerRoute(site, kind, owner)).toBe(false);
    });
  });

  it('knows an attachment id by its hyphenated shape only', () => {
    expect(isAttachmentId(ID)).toBe(true);
    expect(isAttachmentId(ID.replaceAll('-', ''))).toBe(false);
    expect(isAttachmentId('../x')).toBe(false);
    expect(isAttachmentId(5)).toBe(false);
  });

  describe('parsing', () => {
    it('reads a list and an item', () => {
      expect(parseAttachmentList({ items: [item(), item({ id: '0198f3a0-0000-7000-8000-0000000000a2' })] })).toHaveLength(2);
      expect(parseAttachmentList({ items: [] })).toEqual([]);
      expect(parseAttachment(item())).toEqual(item());
    });

    it.each([
      ['not an object', 'x'],
      ['no items', {}],
      ['items not a list', { items: {} }],
      ['an unreadable item', { items: [item(), item({ sizeBytes: 'big' })] }],
      ['a bad id', { items: [item({ id: '../etc' })] }],
      ['a negative size', { items: [item({ sizeBytes: -1 })] }],
    ])('does not show a list with %s', (_name, body) => {
      expect(parseAttachmentList(body)).toBeNull();
    });
  });

  it('turns the stored content type into a word, and an unknown one into File', () => {
    expect(typeWord('application/pdf')).toBe('PDF');
    expect(typeWord('image/jpeg')).toBe('JPEG');
    expect(typeWord('image/png')).toBe('PNG');
    expect(typeWord('image/gif')).toBe('GIF');
    expect(typeWord('text/plain; charset=utf-8')).toBe('Text');
    expect(typeWord('application/msword')).toBe('DOC');
    expect(typeWord('application/vnd.openxmlformats-officedocument.wordprocessingml.document')).toBe('DOCX');
    expect(typeWord('application/x-msdownload')).toBe('File');
  });

  it('formats a size in bytes, kB or MB', () => {
    expect(formatSize(0)).toBe('0 bytes');
    expect(formatSize(1)).toBe('1 byte');
    expect(formatSize(812)).toBe('812 bytes');
    expect(formatSize(1024)).toBe('1 kB');
    expect(formatSize(42_189)).toBe('41.2 kB');
    expect(formatSize(1024 * 1024)).toBe('1 MB');
    expect(formatSize(52_428_800)).toBe('50 MB');
  });
});
