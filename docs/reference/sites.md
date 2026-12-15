# The public sites

Read before working on the main, lan, car or dev site's pages, look or content, or adding a blog post.

## Main

- The main app is the hub (`/`) plus three pages in a slim frame (`frame/main-frame.ts`: skip link, a header with the name and About / Blog
  with the current page marked `aria-current="page"`, the offline banner, `<main id="main">`, a footer with the RSS feed and Jackson's two
  public profiles; the not-found page has it too). The hub keeps its full-screen look, with no header, footer or skip link, and, pinned to the bottom of the
  screen (on a short screen it follows the tiles), one quiet row, a `<nav aria-label="More from Jackson">`: About, Blog and RSS only (the
  profiles are on the About page and in the footer). `/about` is personal
  (his photo, age, fiancé Emily, the cats Oliver and Mae; **never** the old phone number or the university email; the text is in
  `projects/main/src/app/data/copy.ts`, and a visible `PLACEHOLDER` marks what Jackson has not written), with a Person JSON-LD. The photo is
  `projects/main/public/jackson.jpg`, committed **with no metadata** (EXIF and GPS stripped, upright, at most 800 px, under 100 KB;
  `scripts/main-photo.test.mjs` checks it): process a new one the same way, never commit the original. `/blog` lists the posts and `/blog/<slug>`
  is a post, with a BlogPosting JSON-LD. The About page, the blog and a post are lazy routes, so the hub's bundle holds none of their text;
  `blog/:slug` matches only a slug of a post (`canMatch`, so any other path is the not-found page) and is prerendered once for each
  post. Dates are date-only (`YYYY-MM-DD`) and shown through `Intl.DateTimeFormat` in UTC, so no time zone moves the day. The look is
  main's own theme only (Syne and Figtree, `MAIN_TOKENS`), with a reading column of about 65 characters.
- **Adding a blog post** (the Markdown is converted at build time, never in the browser): write
  `apps/web/projects/main/content/blog/<slug>.md` (the slug is the file name: lower case words joined by single hyphens) that starts with a
  front matter block of `title`, `date` (a real `YYYY-MM-DD`, 2000 to 2099) and `summary`, then the Markdown. Start headings at `##` (the title
  is the page's h1; a `#` heading fails the build). Raw HTML in the Markdown is **escaped, not passed through**, and a link or image with a
  scheme other than http, https or mailto loses its address, as does a link that is only a `#fragment` (the page's base is `/`, so it would go to the hub).
  A post's image is a file you put in `projects/main/public/` (which the build copies whole) and write as `![alt](/<name>.<ext>)` (png, jpg, jpeg, gif, webp, avif or svg, the types the edge
  serves; no dot-prefixed name): any other address that looks like a file of this site (no slash, a query, `..`, a name that is not a file
  there or has another type) fails the build, and a remote picture shows only its alt text, since the edge's CSP allows only `img-src 'self' data:`. A
  task list shows `[x]` or `[ ]` as text (the sanitizer strips a checkbox), and a table scrolls inside its own box. Then run **`scripts/node.sh npm run blog`**, which rewrites
  `projects/main/src/app/data/posts.generated.json` (newest first, ties by slug); commit the post and that file together. `npm test` fails
  with "run scripts/node.sh npm run blog" when the JSON is not what the files give now, and the script exits non-zero naming the file for a
  bad slug, a missing or empty field, a date that is not a real calendar day, a duplicate slug or a file that is not `.md`. `marked` is the
  one dependency, pinned exactly and a **devDependency** (the runtime dependencies stay Angular, rxjs and tslib).
- The RSS feed is `/rss.xml` of the main host, written after the build by `scripts/feed.mjs` from `posts.generated.json`: RSS 2.0, the channel
  link `https://actionjacksoninstalls.com/blog`, one `<item>` for each post with an absolute `link`, a `guid isPermaLink="true"`, a `pubDate` (RFC 822,
  00:00 UTC of the post's day) and the summary as `description`, every text XML-escaped. It is not in the sitemap. The edge serves it
  through its content type table (`.xml`), and `e2e/main.spec.ts` asserts the type. Every main page has the `<link rel="alternate">` to it
  (`index.html`).

## Dev

- The dev app is Jackson's portfolio, at the legacy paths: `/`, `/projects`, `/projects/<slug>` (prerendered once per project through
  `getPrerenderParams` in `app.routes.server.ts`; a slug that is not a project falls through to the not-found route), `/about` and
  `/resume`. Its look is purple on near-black, one colour, with Bricolage Grotesque and Instrument Sans self-hosted
  (`fonts-dev.css`, tokens in `tokens-dev.ts`, the look in `projects/dev/src/styles.css`). The content is in `projects/dev/src/app/data/`:
  `projects.json` and `resume.json` (copied from the frozen `frontend/data/`) with typed accessors (`projects.ts`, `resume.ts`; a project's kind
  word comes from its one kind tag, a private project has no GitHub link at all) and the typed copy in `copy.ts`. The resume page has a
  print stylesheet, and `/resume.pdf` is that page printed: **`scripts/resume-pdf.sh`** (after `npm run build`) prints it in the Playwright
  image into `projects/dev/public/resume.pdf` and writes the SHA-256 of `resume.json` to `projects/dev/resume-pdf.sha256`; both are
  committed and the build only copies the PDF. `npm test` fails with "resume.json changed: run scripts/resume-pdf.sh" when the data no
  longer matches the hash; run the script again after a change to the resume page or its print styles too (the hash cannot see those).

## Lan

- The lan app is the ported business site (`/`, `/about`, `/services/{networking,smart-home,cameras,wiring}`, and the
  consultation request form at `/get-started`, the quote builder at `/quote` and the booking page at `/book`). Its look is "Signal Path", green only: Unbounded headlines and Outfit text over deep-green glows, a
  pill-button header with a Services dropdown (a menu button below 62rem), a slim footer, and on the home page the network-path diagram
  under the hero. Every page is in that one design (the about, service and form pages reuse the home page's rows, path, cards and
  rate card, and a short hero on the forms and the not-found page), with no purple, orange or cyan, no monospace type and no
  eyebrow labels anywhere on lan. The one colour that is not green is the error red (`error` in `tokens-lan.ts`, #fca5a5, AAA on
  the page and both surfaces): an invalid field has a 2px red edge, and its message is bold red with a red bar and the
  words "Error:" for a screen reader, so the red is never the only sign. The frame (`lan-frame.ts`: header bar, footer) is built from the shared skip
  link and offline banner; the look is `projects/lan/src/styles.css`, with colours from the tokens (every pair in
  `tokens-lan.ts` is AAA). Menus and FAQs are `<details>`, so they work without script. Page copy is typed constants under
  `projects/lan/src/app/data/` (prices are copy, never computed). Structured data (JSON-LD) is written into `<head>` by
  `useJsonLd` (`<` for every `<`). `e2e/contrast-audit.ts` reads the real pixels behind every piece of text (axe cannot
  judge text on gradients), so any new background behind text is checked by `e2e/lan.spec.ts`.

## Car

- The car app is the car site (`/`, `/about`, `/services/{car-audio,remote-start,security,lighting}`, and the three forms `/get-started`, `/quote` and `/book`). Its
  look is "Dash": a near-black page (`tokens-car.ts`, every pair AAA) with **orange as its only accent** (no green, purple, cyan or blue; the one colour
  that is not orange is the error red, `#fca5a5`, for form errors), and **Archivo** (self-hosted, `fonts-car.css`, one variable file with weight and width axes) as
  its only typeface: headlines at 125% width, text at normal width, no monospace type. The signature is **the dial** on the home page
  (`ui/dial.ts`): a gauge of four arcs, one for each service, with tick marks, a hub and a needle, **plain SVG made from numbers in the component, so the
  prerendered HTML has all of it** with no script. Each arc has a label that links to its service page. The needle sweeps once when the page loads, by a
  CSS animation (`dial-sweep`, 1 iteration), and **never under `prefers-reduced-motion`**, where it rests pointing straight up. On a narrow screen (under 46rem) the
  SVG labels are hidden and the same four links are a list under the dial (`ul.dial-list`). The one solid orange field is the quote panel ("Priced at once" and
  "A request"), which says only what the API does: **a car quote is a request we price, unless the vehicle and every service the customer chose are on our price list and the
  customer says we supply the parts, and then it is priced at once**; it promises no email and no time. The services are **the contract's** (`contracts/car-options.json`, through
  `data/options.ts`): their order, labels and values come from it, the page of a service is `/services/<value>`, and `data/services.ts` adds only the copy, throwing
  (and its spec failing) for a contract service it has no copy for. The dial's short names ("Security", "Lighting") are that copy, not labels. The words are
  typed constants in `projects/car/src/app/data/` (`copy.ts`), with a visible `PLACEHOLDER` (a chip, `<aj-text>`) where Jackson has not written the text, and the
  ballparks are written "from $PLACEHOLDER", never computed. The frame (`frame/car-frame.ts`: shared skip link and offline banner, a header with a Services menu
  (`<details>`), About, Book and the Get a quote button, a Menu button below 46rem, `<main id="main">` and a slim one-row footer) has no strip of links to other
  sites. Menus and the questions are `<details>`, so they work without script. Structured data is written by `useJsonLd`: the business on every page, the questions on
  the home page, and a Service, breadcrumbs and the questions on a service page. **There is no holding page left**: all three form pages have their forms, described in `docs/reference/public-forms.md`. The look is `projects/car/src/styles.css`, with the colours from the tokens;
  `e2e/car.spec.ts` checks every page with axe (`wcag2aaa`), the pixel contrast audit, the dial and that no API call is made but the beacon.
