// The Worker's static assets folder, public/ (never committed: it holds the website build, its data and Nexon's art).
//   node scripts/site.mjs ensure   make public/ with the placeholder page when there is none (before dev, test, deploy)
//   node scripts/site.mjs          replace public/ with the website build, ../web/dist/web/browser (npm run site)
// Both put static/_headers (security and cache headers) into public/.
import { cpSync, existsSync, mkdirSync, rmSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const server = join(dirname(fileURLToPath(import.meta.url)), '..');
const pub = join(server, 'public');
const placeholder = join(server, 'placeholder', 'index.html');
// Security and cache headers for everything in public/ (static/_headers); always the current copy.
const headers = join(server, 'static', '_headers');

if (process.argv[2] === 'ensure') {
  if (!existsSync(join(pub, 'index.html'))) {
    mkdirSync(pub, { recursive: true });
    cpSync(placeholder, join(pub, 'index.html'));
  }
  cpSync(headers, join(pub, '_headers'));
} else {
  const build = join(server, '..', 'web', 'dist', 'web', 'browser');
  if (!existsSync(join(build, 'index.html'))) {
    console.error(`No website build at ${build}. Run "npm run build" in web/ first.`);
    process.exit(1);
  }
  rmSync(pub, { recursive: true, force: true });
  cpSync(build, pub, { recursive: true });
  cpSync(headers, join(pub, '_headers'));
  const data = existsSync(join(pub, 'data', 'v1', 'meta.json')) ? 'with data/v1' : 'WITHOUT data/v1 (run the aggregator, then build again)';
  console.log(`Copied the website build into ${pub}, ${data}. Restart "npm run dev" if it is running.`);
}
