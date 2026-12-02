import { defineConfig } from 'vitest/config';

// The admin has more spec files than any other app, and vitest starts a jsdom worker for each file at once (one per core: 24 on the
// home server). Together they went over the 4 GiB that scripts/node.sh gives the tests. Six at a time is what the files need, and a
// CI runner has fewer cores than that anyway.
export default defineConfig({
  test: {
    maxWorkers: 6,
  },
});
