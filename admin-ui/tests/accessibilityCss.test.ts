import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import test from 'node:test';

const srcDir = resolve(import.meta.dirname, '..', 'src');
const indexCss = readFileSync(resolve(srcDir, 'index.css'), 'utf8');
const fileUploadButtonTsx = readFileSync(resolve(srcDir, 'components', 'FileUploadButton.tsx'), 'utf8');
const casesWorkspaceTsx = readFileSync(resolve(srcDir, 'components', 'CasesWorkspace.tsx'), 'utf8');

test('index.css defines global two-color :focus-visible tokens inside @layer base', () => {
  assert.match(indexCss, /@layer base\s*\{/);
  assert.match(indexCss, /--focus-ring-color:\s*#38bdf8;/);
  assert.match(indexCss, /--focus-ring-inner:\s*#020618;/);
  assert.match(indexCss, /:focus-visible\s*\{[\s\S]*?outline:\s*var\(--focus-ring-width\)\s+solid\s+var\(--focus-ring-color\);/);
  assert.match(indexCss, /:focus-visible\s*\{[\s\S]*?outline-offset:\s*var\(--focus-ring-offset\);/);
  assert.match(indexCss, /:focus-visible\s*\{[\s\S]*?box-shadow:\s*0\s+0\s+0\s+var\(--focus-ring-inner-width\)\s+var\(--focus-ring-inner\);/);
});

test('index.css preserves native outline under forced-colors: active', () => {
  assert.match(indexCss, /@media\s*\(forced-colors:\s*active\)/);
  assert.match(indexCss, /outline:\s*var\(--focus-ring-width\)\s+solid\s+Highlight;/);
});

test('index.css configures scroll-padding and scroll-margin for sticky table headers at desktop and narrow widths', () => {
  assert.match(indexCss, /\.table-wrapper\s*\{[\s\S]*?scroll-padding-block-start:\s*var\(--table-scroll-padding-block-start,\s*3\.5rem\);/);
  assert.match(indexCss, /\.table-wrapper\s*\{[\s\S]*?scroll-padding-inline-start:/);
  assert.match(indexCss, /\.responsive-table\s+:is\([^\n]*button[^\n]*\)\s*\{[\s\S]*?scroll-margin-block-start:/);
  // #3 keeps native tables at every width (no card layout), so there is no sticky card header to clear.
});

test('index.css styles .file-upload-button with :has(> input:focus-visible) and :focus-within fallback', () => {
  assert.match(indexCss, /\.file-upload-button:focus-within\s*\{/);
  assert.match(indexCss, /\.file-upload-button:has\(>\s*input:focus-visible\)\s*\{/);
});

test('FileUploadButton preserves sr-only native file input and disabled semantics, and CasesWorkspace uses it', () => {
  assert.match(fileUploadButtonTsx, /type="file"/);
  assert.match(fileUploadButtonTsx, /className="sr-only"/);
  assert.match(fileUploadButtonTsx, /pointer-events-none/);
  assert.match(fileUploadButtonTsx, /opacity-50/);
  assert.match(casesWorkspaceTsx, /import\s*\{\s*FileUploadButton\s*\}\s*from\s*'\.\/FileUploadButton'/);
  assert.match(casesWorkspaceTsx, /<FileUploadButton[\s\S]*?Attach PDF[\s\S]*?<\/FileUploadButton>/);
  // sr-only headings (#5) and per-role button text (#15) are fine; only a raw hidden file input is not.
  assert.doesNotMatch(casesWorkspaceTsx, /<input[^>]*type="file"/);
});
