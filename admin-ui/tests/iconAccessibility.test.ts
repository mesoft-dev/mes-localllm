import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import test from 'node:test';
import React, { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { Globe, ShieldCheck } from 'lucide-react';
import ts from 'typescript';

const SRC_DIR = path.resolve(import.meta.dirname, '../src');
const ICON_COMPONENT_PATH = path.join(SRC_DIR, 'components', 'Icon.tsx');

function collectSourceFiles(dir: string): string[] {
  const results: string[] = [];
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const fullPath = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      results.push(...collectSourceFiles(fullPath));
    } else if (entry.isFile() && /\.(ts|tsx)$/.test(entry.name)) {
      results.push(fullPath);
    }
  }
  return results;
}

/**
 * Finds any raw JSX rendering of identifiers imported from 'lucide-react' in a TypeScript/TSX source file.
 * Uses the TypeScript AST so comments, strings, type imports, and `<Icon icon={Foo} />` props are handled accurately.
 */
function findRawLucideJsxUsages(sourceText: string, fileName: string): Array<{ line: number; tag: string }> {
  const sourceFile = ts.createSourceFile(fileName, sourceText, ts.ScriptTarget.Latest, true, ts.ScriptKind.TSX);
  const directIconNames = new Set<string>();
  const namespaceNames = new Set<string>();

  for (const stmt of sourceFile.statements) {
    if (!ts.isImportDeclaration(stmt)) continue;
    if (!ts.isStringLiteral(stmt.moduleSpecifier) || stmt.moduleSpecifier.text !== 'lucide-react') continue;
    const clause = stmt.importClause;
    if (!clause || clause.isTypeOnly) continue;

    if (clause.name) {
      directIconNames.add(clause.name.text);
    }

    const bindings = clause.namedBindings;
    if (!bindings) continue;

    if (ts.isNamespaceImport(bindings)) {
      namespaceNames.add(bindings.name.text);
    } else if (ts.isNamedImports(bindings)) {
      for (const spec of bindings.elements) {
        if (spec.isTypeOnly) continue;
        directIconNames.add(spec.name.text);
      }
    }
  }

  if (directIconNames.size === 0 && namespaceNames.size === 0) {
    return [];
  }

  const violations: Array<{ line: number; tag: string }> = [];

  function checkTagName(tagName: ts.JsxTagNameExpression, node: ts.Node) {
    if (ts.isIdentifier(tagName) && directIconNames.has(tagName.text)) {
      const { line } = sourceFile.getLineAndCharacterOfPosition(node.getStart(sourceFile));
      violations.push({ line: line + 1, tag: tagName.text });
    } else if (ts.isPropertyAccessExpression(tagName)) {
      let root: ts.Expression = tagName.expression;
      while (ts.isPropertyAccessExpression(root)) {
        root = root.expression;
      }
      if (ts.isIdentifier(root) && namespaceNames.has(root.text)) {
        const { line } = sourceFile.getLineAndCharacterOfPosition(node.getStart(sourceFile));
        violations.push({ line: line + 1, tag: tagName.getText(sourceFile) });
      }
    }
  }

  function visit(node: ts.Node) {
    if (ts.isJsxSelfClosingElement(node) || ts.isJsxOpeningElement(node)) {
      checkTagName(node.tagName, node);
    }
    ts.forEachChild(node, visit);
  }

  visit(sourceFile);
  return violations;
}

function loadIconComponent() {
  const source = fs.readFileSync(ICON_COMPONENT_PATH, 'utf8');
  const transpiled = ts.transpileModule(source, {
    fileName: ICON_COMPONENT_PATH,
    compilerOptions: {
      target: ts.ScriptTarget.ES2022,
      module: ts.ModuleKind.CommonJS,
      jsx: ts.JsxEmit.React
    }
  });
  const exportsObj: Record<string, unknown> = {};
  const evaluator = new Function('exports', 'React', transpiled.outputText) as (
    exports: Record<string, unknown>,
    reactRuntime: typeof React
  ) => void;
  evaluator(exportsObj, React);
  return exportsObj.Icon as React.ComponentType<Record<string, unknown>>;
}

test('no UI component outside Icon.tsx renders raw lucide-react JSX elements', () => {
  const files = collectSourceFiles(SRC_DIR);
  const allViolations: string[] = [];

  for (const filePath of files) {
    if (path.resolve(filePath) === path.resolve(ICON_COMPONENT_PATH)) continue;
    const sourceText = fs.readFileSync(filePath, 'utf8');
    const violations = findRawLucideJsxUsages(sourceText, filePath);
    for (const v of violations) {
      allViolations.push(`${path.relative(SRC_DIR, filePath)}:${v.line} renders raw <${v.tag} />`);
    }
  }

  assert.deepEqual(
    allViolations,
    [],
    `Found raw lucide-react JSX elements outside components/Icon.tsx:\n${allViolations.join('\n')}`
  );
});

test('static guard detects direct, aliased, and namespace raw lucide-react JSX while allowing Icon wrapper', () => {
  const sample = `
    import { ShieldCheck, Globe as GlobeIcon, type LucideIcon } from 'lucide-react';
    import * as Lucide from 'lucide-react';
    import { Icon } from './Icon';

    export function Sample() {
      return (
        <div>
          <Icon icon={ShieldCheck} className="h-4 w-4" />
          <ShieldCheck className="h-4 w-4" />
          <GlobeIcon className="h-4 w-4" />
          <Lucide.Lock className="h-4 w-4" />
        </div>
      );
    }
  `;
  const violations = findRawLucideJsxUsages(sample, 'Sample.tsx');
  assert.deepEqual(
    violations.map((v) => v.tag),
    ['ShieldCheck', 'GlobeIcon', 'Lucide.Lock']
  );
});

test('Icon hides decorative icons from assistive technology by default', async () => {
  const Icon = await loadIconComponent();
  const html = renderToStaticMarkup(createElement(Icon, { icon: ShieldCheck, className: 'h-6 w-6 text-emerald-400' }));

  assert.match(html, /aria-hidden="true"/);
  assert.match(html, /focusable="false"/);
  assert.match(html, /class="[^"]*h-6 w-6 text-emerald-400[^"]*"/);
  assert.doesNotMatch(html, /\brole="/);
  assert.doesNotMatch(html, /\baria-label="/);
});

test('Icon treats whitespace-only label as decorative', async () => {
  const Icon = await loadIconComponent();
  const html = renderToStaticMarkup(createElement(Icon, { icon: Globe, label: '   ', className: 'h-4 w-4' }));

  assert.match(html, /aria-hidden="true"/);
  assert.match(html, /focusable="false"/);
  assert.doesNotMatch(html, /\brole="img"/);
  assert.doesNotMatch(html, /\baria-label="/);
});

test('Icon exposes role="img" and aria-label when label is provided', async () => {
  const Icon = await loadIconComponent();
  const html = renderToStaticMarkup(
    createElement(Icon, { icon: Globe, label: 'External network egress', className: 'h-3.5 w-3.5' })
  );

  assert.match(html, /role="img"/);
  assert.match(html, /aria-label="External network egress"/);
  assert.match(html, /focusable="false"/);
  assert.doesNotMatch(html, /\baria-hidden="/);
});
