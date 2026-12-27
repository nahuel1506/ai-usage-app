// Architecture boundary fitness tests for both desktop/ (.NET) and poc/ (Node.js).
// Mechanically enforces strict modular isolation so UI, collection I/O, storage,
// and calculation layers cannot silently re-couple over time.

import test from 'node:test';
import assert from 'node:assert/strict';
import { readdirSync, readFileSync } from 'node:fs';
import { dirname, join, relative, resolve, sep } from 'node:path';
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

// Guardas de código fuente. Incluyen referencias calificadas sin un using y
// rutas literales de importación; no intentan resolver expresiones dinámicas.
function csDependencies(source) {
  const code = source.replace(/^\s*(?:namespace [\w.]+|\/\/.*).*$/gm, '');
  return [...new Set(code.match(/\b(?:QuotaLab|System\.Windows)(?:\.\w+)+|\bSystem\.Windows\b/g) ?? [])];
}

function modulePaths(source) {
  return [...source.matchAll(/\b(?:from\s+|import\s*(?:\(\s*)?)['"]([^'"]+)['"]/g)].map(m => m[1]);
}

function checkImports(folder, forbidden) {
  const violations = [];
  for (const file of listFiles(join(POC_DIR, folder), '.mjs')) {
    const source = relative(POC_DIR, file).split(sep).join('/');
    for (const specifier of modulePaths(readFileSync(file, 'utf8'))) {
      if (!specifier.startsWith('.')) continue;
      const target = relative(POC_DIR, resolve(dirname(file), specifier)).split(sep).join('/');
      if (forbidden(source, target)) violations.push(source + ' -> ' + target);
    }
  }
  assert.deepEqual(violations, []);
}

function assertNoForbiddenReferences(folderRel, forbiddenPrefixes) {
  const folder = join(DESKTOP_DIR, folderRel);
  const violations = [];
  for (const file of listFiles(folder, '.cs')) {
    for (const u of csDependencies(readFileSync(file, 'utf8'))) {
      if (forbiddenPrefixes.some(prefix => u === prefix || u.startsWith(prefix + '.'))) {
        violations.push(`${relative(DESKTOP_DIR, file)} -> ${u}`);
      }
    }
  }
  assert.deepEqual(violations, [], `Violación de frontera en desktop/${folderRel}:\n${violations.join('\n')}`);
}

test('el control de dependencias cubre alias, nombres calificados e imports indirectos', () => {
  const cs = csDependencies('global using P = global::QuotaLab.Presentation.Shared;\n' +
    'using static QuotaLab.Core.Formatting.Formatters;\n' +
    'var view = new System.Windows.Controls.Button();\n' +
    'var data = global::QuotaLab.Modules.Collection.Reader.Load();');
  for (const name of ['QuotaLab.Presentation.Shared', 'QuotaLab.Core.Formatting.Formatters',
    'System.Windows.Controls.Button', 'QuotaLab.Modules.Collection.Reader.Load']) assert.ok(cs.includes(name), name);
  assert.deepEqual(modulePaths("import './a.mjs'; export { b } from './b.mjs'; await import('./c.mjs');"),
    ['./a.mjs', './b.mjs', './c.mjs']);
});

test('los componentes visuales compartidos no dependen de vistas, ejecución ni almacenamiento', () => {
  assertNoForbiddenReferences('Presentation/Shared', [
    'QuotaLab.Presentation.Views', 'QuotaLab.Modules.Benchmarks.Storage', 'QuotaLab.Modules.Benchmarks.Execution',
  ]);
});

test('Updates solo depende del núcleo y bibliotecas externas', () => {
  assertNoForbiddenReferences('Modules/Updates', ['QuotaLab.Modules']);
});

test('los iconos usados por las vistas están definidos una sola vez en el tema común', () => {
  const folder = join(DESKTOP_DIR, 'Presentation');
  const icons = readFileSync(join(folder, 'Themes', 'Icons.xaml'), 'utf8');
  const keys = [...icons.matchAll(/x:Key="(Icon\w+Geo)"/g)].map(m => m[1]);
  const known = new Set(keys);
  assert.ok(known.size > 0);
  assert.equal(known.size, keys.length);
  for (const path of [...listFiles(folder, '.cs'), ...listFiles(folder, '.xaml')]) {
    const text = readFileSync(path, 'utf8');
    for (const [, name] of text.matchAll(/(?:Resource |")(Icon\w+Geo)(?:}|")/g)) {
      assert.ok(known.has(name), relative(DESKTOP_DIR, path) + ' -> ' + name);
    }
  }
});

test('desktop/Core es un núcleo puro sin dependencias de WPF ni módulos', () => {
  assertNoForbiddenReferences('Core', ['System.Windows', 'QuotaLab.Modules', 'QuotaLab.Presentation']);
});

test('desktop/Modules no tiene dependencias de WPF ni de Presentation', () => {
  assertNoForbiddenReferences('Modules', ['System.Windows', 'QuotaLab.Presentation']);
});

test('desktop/Modules/Collection está aislado de Analytics, Pricing y Benchmarks', () => {
  assertNoForbiddenReferences('Modules/Collection', [
    'QuotaLab.Modules.Analytics',
    'QuotaLab.Modules.Pricing',
    'QuotaLab.Modules.Benchmarks',
  ]);
});

test('desktop/Modules/Analytics es cálculo puro aislado de Collection, Pricing y Benchmarks', () => {
  assertNoForbiddenReferences('Modules/Analytics', [
    'QuotaLab.Modules.Collection',
    'QuotaLab.Modules.Pricing',
    'QuotaLab.Modules.Benchmarks',
  ]);
});

test('desktop/Modules/Pricing está aislado de Collection y Analytics', () => {
  assertNoForbiddenReferences('Modules/Pricing', [
    'QuotaLab.Modules.Collection',
    'QuotaLab.Modules.Analytics',
    'QuotaLab.Modules.Benchmarks.Storage',
    'QuotaLab.Modules.Benchmarks.Execution',
  ]);
});

test('desktop/Modules/Benchmarks/Domain es dominio puro sin dependencias de Storage, Execution ni Collection', () => {
  assertNoForbiddenReferences('Modules/Benchmarks/Domain', [
    'QuotaLab.Modules.Collection',
    'QuotaLab.Modules.Analytics',
    'QuotaLab.Modules.Pricing',
    'QuotaLab.Modules.Benchmarks.Storage',
    'QuotaLab.Modules.Benchmarks.Execution',
  ]);
});

test('desktop/Modules/Benchmarks/Storage está aislado de Collection y Execution', () => {
  assertNoForbiddenReferences('Modules/Benchmarks/Storage', [
    'QuotaLab.Modules.Collection',
    'QuotaLab.Modules.Benchmarks.Execution',
  ]);
});

test('desktop/Presentation/Charts no depende de Views', () => {
  assertNoForbiddenReferences('Presentation/Charts', ['QuotaLab.Presentation.Views']);
});

test('todos los temas claro y oscuro comparten recursos y conservan el contraste de los controles', () => {
  function loadPalette(filePath) {
    const file = readFileSync(filePath, 'utf8');
    const brushes = [...file.matchAll(/<SolidColorBrush x:Key="([^"]+)" Color="#([\da-f]{6})"/gi)];
    const palette = new Map(brushes.map(([, key, hex]) => [key, hex]));
    assert.equal(palette.size, brushes.length, relative(DESKTOP_DIR, filePath) + ' tiene recursos duplicados');
    return { name: relative(DESKTOP_DIR, filePath), palette };
  }

  function luminance(hex) {
    const linear = hex.match(/../g).map(channel => {
      const value = parseInt(channel, 16) / 255;
      return value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
    });
    return linear[0] * 0.2126 + linear[1] * 0.7152 + linear[2] * 0.0722;
  }

  const themesDir = join(DESKTOP_DIR, 'Presentation', 'Themes');
  const paletteFiles = [
    join(themesDir, 'Light.xaml'),
    join(themesDir, 'Dark.xaml'),
    ...listFiles(join(themesDir, 'Palettes'), '.xaml').sort(),
  ];
  assert.ok(paletteFiles.length >= 8, `Se esperaban al menos 8 diccionarios de temas (4 paletas × claro/oscuro), encontrados: ${paletteFiles.length}`);

  const loaded = paletteFiles.map(loadPalette);
  const referenceKeys = [...loaded[0].palette.keys()].sort();
  for (const { name, palette } of loaded.slice(1)) {
    assert.deepEqual([...palette.keys()].sort(), referenceKeys, `${name} tiene claves distintas a Light.xaml`);
  }

  const textPairs = [
    ['OnAccent', 'AccentPrimary'], ['OnAccent', 'AccentPrimaryHover'],
    ['TextSelected', 'BgSelected'], ['GridHeaderFg', 'GridHeaderBg'], ['GridHeaderActiveFg', 'GridHeaderActiveBg'],
    ['AccentSuccess', 'BgSuccessTint'], ['AccentDanger', 'BgDangerTint'], ['AccentAmber', 'BgWarningTint'],
    ['MeasurementExactFg', 'BgSuccessTint'], ['MeasurementPartialFg', 'BgWarningTint'], ['MeasurementSharedFg', 'BgSurfaceTint'],
    ['LogFg', 'LogBg'],
    ['TextPrimary', 'TitlebarBg'], ['TextMuted', 'TitlebarBg'],
    ...['TextPrimary', 'TextMuted', 'AccentPrimary', 'AccentSecondary', 'AccentDanger', 'AccentPurple'].flatMap(fg =>
      ['BgSurface', 'BgSurfaceAlt', 'BgSelected', 'BgHover'].map(bg => [fg, bg])),
  ];
  for (const { name, palette } of loaded) {
    for (const [fg, bg, minimum = 4.5] of [...textPairs, ['ControlBorder', 'InputBg', 3]]) {
      assert.ok(palette.has(fg) && palette.has(bg), `${name}: ${fg} y ${bg} deben existir en todos los temas`);
      const [low, high] = [luminance(palette.get(fg)), luminance(palette.get(bg))].sort((a, b) => a - b);
      const ratio = (high + 0.05) / (low + 0.05);
      assert.ok(ratio >= minimum, `${name}: ${fg} sobre ${bg} tiene contraste ${ratio.toFixed(2)} < ${minimum}`);
    }
  }
});

test('poc/analytics no depende de proveedores ni del arranque del colector', () => {
  checkImports('analytics', (_, target) => target.startsWith('providers/') ||
    /^shared\/(?:collector(?:-runtime|-options)?|monitor-stream)\.mjs$/.test(target));
});

test('cada proveedor permanece aislado de los demás y de analytics', () => {
  checkImports('providers', (source, target) => target.startsWith('analytics/') ||
    (target.startsWith('providers/') && source.split('/')[1] !== target.split('/')[1]));
});

test('el ciclo común delega la lectura de cada proveedor en el adaptador', () => {
  checkImports('shared', (_, target) => target.startsWith('providers/'));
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
    for (const u of csDependencies(readFileSync(file, 'utf8'))) {
      if (u.startsWith('QuotaLab.Modules') || u.startsWith('QuotaLab.Core')) {
        violations.push(`${relative(DESKTOP_DIR, file)} -> ${u}`);
      }
    }
  }
  assert.deepEqual(violations, [], `Violación en UserControls:\n${violations.join('\n')}`);
});

test('config/app-config.json y config/pricing.json existen, son JSON válido y definen secciones compartidas', () => {
  const cfgPath = join(REPO_ROOT, 'config', 'app-config.json');
  const parsed = JSON.parse(readFileSync(cfgPath, 'utf8'));
  for (const section of ['collector', 'pricing', 'updates', 'runtimes', 'plans', 'benchmarks', 'tools']) {
    assert.ok(parsed[section] && typeof parsed[section] === 'object', `Falta la sección '${section}' en config/app-config.json`);
  }
  assert.ok(parsed.benchmarks.nativeEvalTimeoutSeconds > 0);
  assert.ok(parsed.benchmarks.harborTaskDigests && Object.keys(parsed.benchmarks.harborTaskDigests).length >= 7);
  assert.ok(parsed.tools.codexRpcTimeoutMs > 0);
  assert.ok(Array.isArray(parsed.updates.repositories) && parsed.updates.repositories.length >= 1);
  assert.equal(parsed.updates.packageName, 'QuotaLab-win-x64.exe');
  assert.ok(!Object.hasOwn(parsed.updates, 'arm64PackageName'));

  const build = readFileSync(join(REPO_ROOT, 'build.ps1'), 'utf8');
  assert.ok(build.includes(parsed.updates.packageName), 'El portable debe coincidir con el actualizador');
  assert.doesNotMatch(build, /win-arm64|\.exe\.bak|\$staged\.bak/i);
  const dev = build.slice(build.indexOf('function Build-Dev'), build.indexOf('function Build-Release'));
  assert.match(dev, /Invoke-SmokeTest -ExePath \$staged[\s\S]+Set-QuotaLabExecutable -Source \$staged/);
  assert.ok(typeof parsed.runtimes.pythonReleaseApi === 'string' && parsed.runtimes.pythonReleaseApi.startsWith('https://'));

  const pricingPath = join(REPO_ROOT, 'config', 'pricing.json');
  const pricing = JSON.parse(readFileSync(pricingPath, 'utf8'));
  assert.ok(typeof pricing.version === 'string' && pricing.version.length > 0);
  assert.ok(Array.isArray(pricing.tariffs) && pricing.tariffs.length >= 20, 'config/pricing.json debe definir las tarifas base');
});
