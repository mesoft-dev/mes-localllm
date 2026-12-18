import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import test from 'node:test';

const srcDir = resolve(import.meta.dirname, '..', 'src');
const indexCss = readFileSync(resolve(srcDir, 'index.css'), 'utf8');
const responsiveDataTableTsx = readFileSync(resolve(srcDir, 'components', 'ResponsiveDataTable.tsx'), 'utf8');
const appTsx = readFileSync(resolve(srcDir, 'App.tsx'), 'utf8');
const casesWorkspaceTsx = readFileSync(resolve(srcDir, 'components', 'CasesWorkspace.tsx'), 'utf8');

test('index.css preserves native table display and un-fixes sticky tbody th below 640px', () => {
  assert.doesNotMatch(indexCss, /display\s*:\s*block/, 'table CSS must not override native table display with block');
  assert.doesNotMatch(indexCss, /thead[\s\S]*?display\s*:\s*none/, 'table CSS must not hide thead with display: none');
  assert.match(indexCss, /\.table-wrapper:focus-visible\s*\{/, '.table-wrapper must define a visible focus indicator');
  assert.match(
    indexCss,
    /@container\s*\(width\s*<\s*640px\)\s*\{[\s\S]*?\.responsive-table\s+tbody\s+th\s*\{[\s\S]*?position\s*:\s*static;/,
    'tbody th should be un-fixed (position: static) below 640px'
  );
});

test('ResponsiveDataTable provides keyboard-focusable region, native table, and accessible naming', () => {
  assert.match(responsiveDataTableTsx, /tabIndex=\{0\}/);
  assert.match(responsiveDataTableTsx, /role="region"/);
  assert.match(responsiveDataTableTsx, /aria-labelledby=/);
  assert.match(responsiveDataTableTsx, /aria-label=/);
  assert.match(responsiveDataTableTsx, /<table\b/);
  assert.match(responsiveDataTableTsx, /<caption\b/);
});

test('workspace tables use ResponsiveDataTable and forms avoid overflowing fixed min-widths', () => {
  assert.match(appTsx, /<ResponsiveDataTable[\s\S]*?captionId="documents-table-caption"/);
  assert.match(appTsx, /<ResponsiveDataTable[\s\S]*?captionId="audit-logs-caption"/);
  assert.match(casesWorkspaceTsx, /<ResponsiveDataTable\b/);

  assert.doesNotMatch(appTsx, /min-w-\[240px\]/);
  assert.doesNotMatch(appTsx, /min-w-\[220px\]/);
  assert.doesNotMatch(casesWorkspaceTsx, /min-w-\[260px\]/);
  assert.doesNotMatch(casesWorkspaceTsx, /min-w-\[220px\]/);
});
