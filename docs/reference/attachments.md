# Attachments (admin)

Read before working on file uploads, downloads or storage.

## API

- Admin attachments (`Admin/AttachmentAdmin.cs`): an admin attaches PDF, JPEG, PNG, GIF, plain text, DOC and DOCX files to a quote, an
  invoice or an appointment. Every route is on `MapAdmin()` and names a site that is exactly `lan` or `car` and the owner by its own route
  shape (`quotes/{quoteNumber}`, `invoices/{invoiceNumber}`, `appointments/{id}`, the same lookups as those details), else a 404, and reads
  that site's own `BusinessDbContext`. `GET .../attachments` is `{ items }` oldest first (`id`, `fileName`, `contentType`, `sizeBytes`,
  `uploadedBy`, `createdAt`). `POST .../attachments` is `multipart/form-data` with exactly one file part, the field `file` (**one file per
  request**: Cloudflare's free plan refuses a body over 100 MB, so the page sends several files one request each, in turn); the body is
  **streamed with `MultipartReader`, never `IFormFile` or form buffering**, to a temporary file in the container (deleted in `finally`) while
  its SHA-256 and size are counted, and the `upload` rate limit (20 per 15 minutes) applies on top of the group's. 201 with the item. A body
  that is not multipart is a 415, no file part or two is a 400, an empty file a 400, a file over 50 MiB (52,428,800 bytes, **counted while
  streaming, not trusted from `Content-Length`**) a 413 the moment it is passed, with nothing stored and no row. At most 20 live attachments
  per owner (a 409 sentence), checked under a transaction-scoped advisory lock on the site, owner type and owner id; the owner's own
  `updated_at` is never touched, so an upload never 409s a concurrent edit. `GET .../attachments/{attachmentId}` streams the object (the
  `download` rate limit, 100 per 5 minutes) and `DELETE` is a 204 (any admin, no version body: an attachment never changes); the id is a
  hyphenated GUID that must belong to **that owner on that site** and not be deleted, else a 404 (an attachment of another owner, or of
  the other site, is a 404 too). **The type is decided by the file's bytes** (`AttachmentTypes` in Core, the only copy; the client's
  `Content-Type`, the part's MIME header and the extension never widen it): PDF `%PDF-`, JPEG `FF D8 FF`, PNG's 8 bytes, GIF `GIF87a` or
  `GIF89a`; DOCX is a ZIP that opens, has `[Content_Types].xml` and `word/document.xml` and has at most 10,000 entries (any other ZIP is
  refused); DOC is the OLE signature **and** a `.doc` name (an OLE file is also xls or msi: the name narrows a type the bytes already
  decided); plain text is none of those, valid UTF-8, with no NUL or other control byte but tab, CR, LF and FF, **and** a `.txt` name, stored
  as `text/plain; charset=utf-8`. Anything else is a 400 "This type of file can't be attached. Use PDF, JPEG, PNG, GIF, text, DOC or DOCX."
  and the stored `content_type` is the detected one. The object key is `{site}/{owner type}/{attachmentId}`, never the file name; the stored
  `file_name` (`AttachmentFileName`) is display text only: the part's name with any path stripped (`/` and `\`), NFC, control and
  bidi-override characters removed, at most 255 characters keeping the extension, and `file.<ext>` when nothing is left. A download answers
  with the stored type, `Content-Length`, `Content-Disposition: attachment` (an ASCII `filename` and an RFC 5987 `filename*`, never
  inline), `X-Content-Type-Options: nosniff`, `Content-Security-Policy: sandbox; default-src 'none'` and `Cache-Control: private, no-store`.
  **Order of writes:** an upload puts the object first, then inserts the row and the `attachment-add` audit row in one transaction (`{
  ownerType, owner, contentType, sizeBytes }`, never the file name); a failed or refused transaction deletes the object (best effort,
  logged). A delete sets `deleted_at` and writes `attachment-remove` in one transaction, then deletes the object (best effort: a failure is
  logged and the row keeps its key for a later sweep); a download whose object is missing is a 404, logged. **Storage** is Garage through
  `AWSSDK.S3` (`S3AttachmentStore` behind `IAttachmentStore`, path style, checksums only when required: Garage refuses the SDK's default
  trailing checksums). `S3__ServiceUrl`, `S3__Region`, `S3__Bucket`, `S3__AccessKeyId` and `S3__SecretAccessKey` (already in
  `deploy/pc/compose.yml` and `.env`) are optional together: with none set the attachment routes answer 503 "File storage is not set up."
  and the rest of the API works, with some set and not all, startup fails (naming the setting, never a value); Garage unreachable is a 503
  on these routes only, and `/healthz` does not ask Garage (public pages never depend on it). **The size limit is raised only where it must
  be:** the endpoint raises `IHttpMaxRequestBodySizeFeature` to 50 MiB and 64 KiB of multipart framing for itself, and the edge
  (`UploadLimitMiddleware`) does the same for exactly `POST /api/admin/{lan|car}/{quotes|invoices|appointments}/{owner}/attachments`; every
  other path keeps Kestrel's default of about 30 MB, and the body is streamed through the edge, never buffered. **No email**, thumbnail or
  virus scan.

## Pages

- Admin (web), the files (`attachments/`). The quote, invoice and appointment pages each have a **Files** panel (`<aj-attachments-panel>`, one
  component for the three): the list from `GET .../attachments` (name as a plain download link to `GET .../attachments/{id}`, which the
  session cookie carries; a type word from the stored content type, the size formatted with `Intl.NumberFormat`, who added it and the Chicago
  date), an `<input type="file" multiple>` with a visible "Add files" label (`accept` is a hint only: **the page never decides the type**, the
  API's bytes check does) and a remove button that asks in the page (no `window.confirm`). A pick of more than 5 files is refused in the page
  with a sentence and sends nothing; a file over 50 MiB is refused before it is sent (the API checks too). The files are sent **one request
  each, in turn** (`ApiClient.upload`, `HttpClient` with `reportProgress`, the antiforgery header like every write), each with its progress
  and its result in words, the API's own sentence for a 400, 409, 413 or 503; the list is read again after each change. The route values are
  the detail page's own and are untrusted. The panel promises nothing the API does not do: no email, no preview.
