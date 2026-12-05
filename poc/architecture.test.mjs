// Architecture boundary fitness tests for both desktop/ (.NET) and poc/ (Node.js).
// Mechanically enforces strict modular isolation so UI, collection I/O, storage,
// and calculation layers cannot silently re-couple over time.

import test from 'node:test';
import assert from 'node:assert/strict';
import { readdirSync, readFileSync } from 'node:fs';
import { dirname, join, relative } from 'node:path';
import { fileURLToPath } from 'node:url';

const POC_DIR = dirname(fileURLToPath(import.meta.url));
const REPO_ROOT = join(POC_DIR, '..');
const DESKTOP_DIR = join(REPO_ROOT, 'desktop');

function listFiles(dir, ext) {
  const results = [];
  for (const entry of readdirSync(dir, { withFileTypes: true })) {
    if (entry.name === 'bin' || entry.name === 'obj' || entry.name === '__pycache__') continue;
    const full = join(dir, entry.name);
    if (entry.isDirectory()) results.push(...listFiles(full, ext));
    else if (entry.name.endsWith(ext)) results.push(full);
  }
  return results;
}

function csUsings(filePath) {
  const text = readFileSync(filePath, 'utf8');
  return [...text.matchAll(/^\s*using\s+(?:static\s+)?(?:[A-Za-z_]\w*\s*=\s*)?([A-Za-z_][\w.]*)\s*;/gm)]
    .map(m => m[1]);
}

function mjsImports(filePath) {
  const text = readFileSync(filePath, 'utf8');
  return [...text.matchAll(/\bfrom\s+['"]([^'"]+)['"]/g)].map(m => m[1]);
}

function assertNoForbiddenUsings(folderRel, forbiddenPrefixes) {
  const folder = join(DESKTOP_DIR, folderRel);
  const violations = [];
  for (const file of listFiles(folder, '.cs')) {
    for (const u of csUsings(file)) {
      if (forbiddenPrefixes.some(prefix => u === prefix || u.startsWith(prefix + '.'))) {
        violations.push(`${relative(DESKTOP_DIR, file)} -> using ${u}`);
      }
    }
  }
  assert.deepEqual(violations, [], `Violación de frontera en desktop/${folderRel}:\n${violations.join('\n')}`);
}

test('desktop/Core es un núcleo puro sin dependencias de WPF ni módulos', () => {
  assertNoForbiddenUsings('Core', ['System.Windows', 'AIUsage.Modules', 'AIUsage.Presentation']);
});

test('desktop/Modules no tiene dependencias de WPF ni de Presentation', () => {
  assertNoForbiddenUsings('Modules', ['System.Windows', 'AIUsage.Presentation']);
});

test('desktop/Modules/Collection está aislado de Analytics, Pricing y Benchmarks', () => {
  assertNoForbiddenUsings('Modules/Collection', [
    'AIUsage.Modules.Analytics',
    'AIUsage.Modules.Pricing',
    'AIUsage.Modules.Benchmarks',
  ]);
});

test('desktop/Modules/Analytics es cálculo puro aislado de Collection, Pricing y Benchmarks', () => {
  assertNoForbiddenUsings('Modules/Analytics', [
    'AIUsage.Modules.Collection',
    'AIUsage.Modules.Pricing',
    'AIUsage.Modules.Benchmarks',
  ]);
});

test('desktop/Modules/Pricing está aislado de Collection y Analytics', () => {
  assertNoForbiddenUsings('Modules/Pricing', [
    'AIUsage.Modules.Collection',
    'AIUsage.Modules.Analytics',
    'AIUsage.Modules.Benchmarks.Storage',
    'AIUsage.Modules.Benchmarks.Execution',
  ]);
});

test('desktop/Modules/Benchmarks/Domain es dominio puro sin dependencias de Storage, Execution ni Collection', () => {
  assertNoForbiddenUsings('Modules/Benchmarks/Domain', [
    'AIUsage.Modules.Collection',
    'AIUsage.Modules.Analytics',
    'AIUsage.Modules.Pricing',
    'AIUsage.Modules.Benchmarks.Storage',
    'AIUsage.Modules.Benchmarks.Execution',
  ]);
});

test('desktop/Modules/Benchmarks/Storage está aislado de Collection y Execution', () => {
  assertNoForbiddenUsings('Modules/Benchmarks/Storage', [
    'AIUsage.Modules.Collection',
    'AIUsage.Modules.Benchmarks.Execution',
  ]);
});

test('desktop/Presentation/Charts no depende de Views', () => {
  assertNoForbiddenUsings('Presentation/Charts', ['AIUsage.Presentation.Views']);
});

test('poc/analytics es cálculo puro sin dependencias de poc/providers', () => {
  const violations = [];
  for (const file of listFiles(join(POC_DIR, 'analytics'), '.mjs')) {
    for (const imp of mjsImports(file)) {
      if (imp.includes('/providers/') || imp.startsWith('../providers')) {
        violations.push(`${relative(POC_DIR, file)} -> ${imp}`);
      }
    }
  }
  assert.deepEqual(violations, []);
});

test('poc/providers/codex y poc/providers/antigravity están estrictamente aislados entre sí y de analytics', () => {
  const violations = [];
  for (const [vendor, other] of [['codex', 'antigravity'], ['antigravity', 'codex']]) {
    for (const file of listFiles(join(POC_DIR, 'providers', vendor), '.mjs')) {
      for (const imp of mjsImports(file)) {
        if (imp.includes(`/${other}/`) || imp.includes('/analytics/')) {
          violations.push(`${relative(POC_DIR, file)} -> ${imp}`);
        }
      }
    }
  }
  assert.deepEqual(violations, []);
});

test('MainWindow.xaml es una carcasa delgada que delega en UserControls modulares', () => {
  const shellPath = join(DESKTOP_DIR, 'Presentation', 'Views', 'MainWindow.xaml');
  const lines = readFileSync(shellPath, 'utf8').split(/\r?\n/).length;
  assert.ok(lines <= 160, `MainWindow.xaml creció a ${lines} líneas (límite 160). Mantené el contenido en UserControls.`);
  const viewControls = listFiles(join(DESKTOP_DIR, 'Presentation', 'Views'), 'View.xaml.cs');
  assert.ok(viewControls.length >= 8, `Se esperaban al menos 8 UserControls modulares (*View.xaml.cs), encontrados: ${viewControls.length}`);
});

test('los UserControls modulares (*View.xaml.cs) son vistas puras sin dependencia de MainWindow ni Modules', () => {
  const violations = [];
  for (const file of listFiles(join(DESKTOP_DIR, 'Presentation', 'Views'), 'View.xaml.cs')) {
    const text = readFileSync(file, 'utf8');
    if (/\bMainWindow\b/.test(text)) {
      violations.push(`${relative(DESKTOP_DIR, file)} referencia MainWindow directamente`);
    }
    for (const u of csUsings(file)) {
      if (u.startsWith('AIUsage.Modules') || u.startsWith('AIUsage.Core')) {
        violations.push(`${relative(DESKTOP_DIR, file)} -> using ${u}`);
      }
    }
  }
  assert.deepEqual(violations, [], `Violación en UserControls:\n${violations.join('\n')}`);
});

test('config/app-config.json existe, es JSON válido y define secciones compartidas por C#, Node y Python', () => {
  const cfgPath = join(REPO_ROOT, 'config', 'app-config.json');
  const parsed = JSON.parse(readFileSync(cfgPath, 'utf8'));
  for (const section of ['collector', 'pricing', 'plans', 'benchmarks', 'tools']) {
    assert.ok(parsed[section] && typeof parsed[section] === 'object', `Falta la sección '${section}' en config/app-config.json`);
  }
  assert.ok(parsed.benchmarks.nativeEvalTimeoutSeconds > 0);
  assert.ok(parsed.benchmarks.harborTaskDigests && Object.keys(parsed.benchmarks.harborTaskDigests).length >= 7);
  assert.ok(parsed.tools.codexRpcTimeoutMs > 0);
});
