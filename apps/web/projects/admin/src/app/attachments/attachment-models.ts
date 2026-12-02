import { type Site, isSite } from '../consultations/consultation-models';

// What an attachment is to the page: the file as the API lists it. The page never decides a file's type (the API does, from the
// file's bytes); `contentType` is only turned into a word to show.
export interface AttachmentItem {
  readonly id: string;
  readonly fileName: string;
  readonly contentType: string;
  readonly sizeBytes: number;
  readonly uploadedBy: string;
  readonly createdAt: string;
}

export type OwnerKind = 'quotes' | 'invoices' | 'appointments';

// 50 MiB, the API's limit. The page refuses a larger file before sending it; the API still checks.
export const MAX_FILE_BYTES = 50 * 1024 * 1024;

// The most files taken in one pick. They are sent one request each, in turn.
export const MAX_FILES_PER_PICK = 5;

// A hint for the file picker only. What a file is, is decided by the API from its bytes.
export const ACCEPT = '.pdf,.jpg,.jpeg,.png,.gif,.txt,.doc,.docx';

const ID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const QUOTE_NUMBER = /^[0-9]{8}$/;
const INVOICE_NUMBER = /^INV-[0-9]{4}-[0-9]{4,6}$/;

export function isAttachmentId(value: unknown): value is string {
  return typeof value === 'string' && ID.test(value);
}

// True for the route values that can name an owner at all. They come from the address bar (and the page's own detail), so a value
// that is not the shape of its kind is never put in a path.
export function isOwnerRoute(site: unknown, kind: unknown, owner: unknown): site is Site {
  if (!isSite(site) || typeof owner !== 'string') {
    return false;
  }
  switch (kind) {
    case 'quotes':
      return QUOTE_NUMBER.test(owner);
    case 'invoices':
      return INVOICE_NUMBER.test(owner);
    case 'appointments':
      return ID.test(owner);
    default:
      return false;
  }
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function parseItem(value: unknown): AttachmentItem | null {
  if (!isRecord(value)) {
    return null;
  }
  const { id, fileName, contentType, sizeBytes, uploadedBy, createdAt } = value;
  if (
    !isAttachmentId(id) ||
    typeof fileName !== 'string' ||
    typeof contentType !== 'string' ||
    typeof sizeBytes !== 'number' ||
    !Number.isFinite(sizeBytes) ||
    sizeBytes < 0 ||
    typeof uploadedBy !== 'string' ||
    typeof createdAt !== 'string'
  ) {
    return null;
  }
  return { id, fileName, contentType, sizeBytes, uploadedBy, createdAt };
}

// The list answer: { items: [...] }. An answer with an item that cannot be read is not shown half.
export function parseAttachmentList(body: unknown): AttachmentItem[] | null {
  if (!isRecord(body) || !Array.isArray(body['items'])) {
    return null;
  }
  const items: AttachmentItem[] = [];
  for (const raw of body['items'] as unknown[]) {
    const item = parseItem(raw);
    if (item === null) {
      return null;
    }
    items.push(item);
  }
  return items;
}

// The 201 answer of an upload: the item.
export function parseAttachment(body: unknown): AttachmentItem | null {
  return parseItem(body);
}

const TYPE_WORDS: Readonly<Record<string, string>> = {
  'application/pdf': 'PDF',
  'image/jpeg': 'JPEG',
  'image/png': 'PNG',
  'image/gif': 'GIF',
  'text/plain': 'Text',
  'application/msword': 'DOC',
  'application/vnd.openxmlformats-officedocument.wordprocessingml.document': 'DOCX',
};

// "PDF", "Text": a word for the content type the API stored. A type the page does not know is "File".
export function typeWord(contentType: string): string {
  const base = contentType.split(';')[0]?.trim().toLowerCase() ?? '';
  return TYPE_WORDS[base] ?? 'File';
}

const BYTES = new Intl.NumberFormat('en-US', { style: 'unit', unit: 'byte', unitDisplay: 'long', maximumFractionDigits: 0 });
const KILOBYTES = new Intl.NumberFormat('en-US', { style: 'unit', unit: 'kilobyte', unitDisplay: 'short', maximumFractionDigits: 1 });
const MEGABYTES = new Intl.NumberFormat('en-US', { style: 'unit', unit: 'megabyte', unitDisplay: 'short', maximumFractionDigits: 1 });

// "812 bytes", "41.2 kB", "3.4 MB". Only formatting: the size is the API's number (or the chosen file's own).
export function formatSize(bytes: number): string {
  if (bytes < 1024) {
    return BYTES.format(bytes);
  }
  if (bytes < 1024 * 1024) {
    return KILOBYTES.format(bytes / 1024);
  }
  return MEGABYTES.format(bytes / (1024 * 1024));
}

export const TOO_MANY_SENTENCE = (count: number) =>
  `Choose at most ${MAX_FILES_PER_PICK} files at a time. You chose ${count}. Nothing was sent.`;

export const TOO_LARGE_SENTENCE = 'That file is over 50 MiB, the most that can be attached. It was not sent.';
