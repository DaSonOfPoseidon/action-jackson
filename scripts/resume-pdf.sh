#!/bin/sh
# Prints the dev site's resume page to its PDF: apps/web/projects/dev/public/resume.pdf, which the build copies to /resume.pdf, and
# apps/web/projects/dev/resume-pdf.sha256, the SHA-256 of resume.json that apps/web/scripts/resume-pdf.test.mjs compares.
#   scripts/node.sh npm run build      (the page is printed from the built site, apps/web/dist/dev)
#   scripts/resume-pdf.sh              then commit both files
# Run it whenever resume.json or the resume page or its print stylesheet changes (npm test fails with "resume.json changed" until
# you do, when the data changed). It runs in the Playwright image of the exact @playwright/test version, the one scripts/web-e2e.sh
# uses, because the build's plain Node image (and the Pi deploy) has no browser: that is why the PDF is committed, not made by
# `npm run build`. No network, no secrets: a static server of the built files and Chromium, in a throwaway container.
set -eu
cd "$(dirname "$0")/.."

die() {
	echo "resume-pdf.sh: $*" >&2
	exit 1
}

[ -f apps/web/dist/dev/browser/resume/index.html ] || die "apps/web/dist/dev is missing: build first (scripts/node.sh npm run build)"
playwright_version=$(python3 -I -c 'import json; print(json.load(open("apps/web/package.json"))["devDependencies"]["@playwright/test"])')
printf '%s' "$playwright_version" | grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+$' || die "@playwright/test must be pinned to an exact version in apps/web/package.json"
[ -d apps/web/node_modules/@playwright/test ] || die "apps/web/node_modules is missing: scripts/node.sh npm ci --ignore-scripts"

exec docker run --rm -i \
	--label monitoring.ignore=true --label wud.watch=false \
	--memory 2g --memory-swap 2g --shm-size 1g \
	--user "$(id -u):$(id -g)" -e HOME=/tmp \
	-v "$PWD:/src" -w /src/apps/web \
	"mcr.microsoft.com/playwright:v$playwright_version-noble" \
	node scripts/resume-pdf.mjs
