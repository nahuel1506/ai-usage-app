import test from 'node:test';
import assert from 'node:assert/strict';
import { appendFile, mkdir, mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { recentHistory, summarizeRollout } from './providers/codex/rollouts.mjs';
import { mergeSkills, requestedSkills, skillFromPath } from './shared/skill-usage.mjs';
import { prepareQuotaReport, interactionSummary, interactionDetail } from './analytics/report.mjs';

const head = [JSON.stringify({ type: 'session_meta', payload: { id: 'thread', creator_account_id: 'mine' } })];
const event = (type, payload, ms = 10) => JSON.stringify({ type, payload, timestamp: new Date(ms).toISOString() });
const started = event('event_msg', { type: 'task_started', turn_id: 'one' });
const prompt = message => event('event_msg', { type: 'user_message', message });
const call = (cmd, id = 'a') => event('response_item', {
  type: 'function_call', name: 'exec_command', arguments: JSON.stringify({ cmd }), call_id: id,
}, 20);
const output = (output, id = 'a') => event('response_item', { type: 'function_call_output', call_id: id, output }, 30);
const path = 'C:\\Local Test\\.agents\\skills\\pruebas-primero\\SKILL.md';
const read = call('Get-Content -Raw -LiteralPath "' + path + '"');
const front = '---\nname: pruebas-primero\ndescription: private\n---\n' + 'x'.repeat(1200);
const ok = output('Process exited with code 0\nOutput:\n' + front);
function parse(rows, account = 'mine') {
  return [...summarizeRollout(head, [started, ...rows].map(x => Buffer.from(x)), account, Buffer.alloc(32)).turns.values()];
}

test('una skill leída se cuenta una vez por turno y no expone textos ni rutas', () => {
  const [turn] = parse([prompt('Usá $pruebas-primero'), read, ok, read, ok]);
  assert.deepEqual(turn.skills, [{ name: 'pruebas-primero', time: 20, origin: 'manual', evidence: 'read' }]);
  assert.doesNotMatch(JSON.stringify(turn), /private|Local Test|Usá/);
  assert.equal(parse([prompt('Implementá los cambios'), read, ok])[0].skills[0].origin, 'agent');
  assert.equal(parse([read, ok])[0].skills[0].origin, 'unknown');
});

test('el detalle de una skill conserva el prompt largo sin mandarlo en el índice ni a otra cuenta', () => {
  function readTurn(text, account = 'mine', include = true) {
    const data = summarizeRollout(head, [started, prompt(text), read, ok].map(row => Buffer.from(row)),
      account, Buffer.alloc(32), include);
    const [key, turn] = data.turns.entries().next().value;
    const history = { ...data, sessionCatalog: [], selectedSession: turn.session };
    const prepared = prepareQuotaReport(history, 1000, 'codex', []);
    const index = interactionSummary(history, 0, 1000, [], true, undefined, prepared, { summariesOnly: true });
    assert.doesNotMatch(JSON.stringify(index), /final reservado|fullText|promptFullText/);
    return interactionDetail(history, prepared, 'codex', key);
  }
  const text = 'Usá $pruebas-primero\n' + 'ñ🔎 '.repeat(4100) + 'final reservado…';
  const turn = readTurn(text);
  assert.equal(turn.promptFullText.length, text.length);
  assert.equal(turn.messages[0].fullText, text);
  assert.ok(!turn.messages[0].truncated);
  assert.equal(readTurn(text, 'mine', false)?.promptFullText, undefined);
  assert.equal(readTurn(text, 'another')?.promptFullText, undefined);
  const huge = readTurn('a'.repeat(300000) + 'final reservado');
  assert.equal(huge.messages[0].truncated, true);
  assert.doesNotMatch(huge.promptFullText, /final reservado/);
});

test('ni menciones, ni listados, ni errores, ni archivos de otra cuenta cuentan como uso', () => {
  for (const rows of [
    [prompt('¿Qué es $pruebas-primero?')], [read], [read, output('Process exited with code 1\n' + front)],
    [read, output('File not found')], [read, output(front, 'another')],
    [call('rg --files ' + path), ok], [call('cat repo/skills/pruebas-primero/SKILL.md'), ok],
  ]) assert.equal(parse(rows)[0].skills, undefined);
  for (const account of [null, 'other']) assert.equal(parse([read, ok], account)[0].skills, undefined);
});

test('Codex exec en paralelo conserva solo las lecturas que pueden confirmarse', () => {
  const input = "await Promise.all([run('Get-Content ~/.agents/skills/pruebas-primero/SKILL.md'), run('cat ~/.codex/skills/revisar-codigo/SKILL.md')])";
  const [turn] = parse([prompt('Aplicá los cambios'), event('response_item', {
    type: 'custom_tool_call', name: 'exec', input, call_id: 'x',
  }), event('response_item', { type: 'custom_tool_call_output', call_id: 'x',
    output: [{ type: 'input_text', text: 'Script completed\nOutput:\n' }, { type: 'input_text', text: front }] })]);
  assert.deepEqual(turn.skills.map(s => s.name), ['pruebas-primero']);
});

test('la carpeta instalada puede aparecer en una variable de la misma llamada', () => {
  const callFromFolder = call('$skills="C:/dev/.agents/skills"; Get-Content "$skills/pruebas-primero/SKILL.md"');
  const [turn] = parse([prompt('Usá la skill pruebas-primero'), callFromFolder, ok]);
  assert.equal(turn.skills[0].origin, 'manual');
  assert.equal(parse([call('Get-Content foo.agents/skills/pruebas-primero/SKILL.md'), ok])[0].skills, undefined);
});

test('rechaza errores de herramientas antiguas y acepta skills de sistema con BOM', () => {
  const legacy = code => output(JSON.stringify({ output: front, metadata: { exit_code: code } }));
  assert.equal(parse([read, legacy(1)])[0].skills, undefined);
  assert.equal(parse([read, legacy(0)])[0].skills[0].name, 'pruebas-primero');
  const system = call('cat ~/.codex/skills/.system/imagegen/SKILL.md');
  assert.equal(parse([system, output('\uFEFF---\r\nname: imagegen\r\n---')])[0].skills[0].name, 'imagegen');
});

test('la lectura incremental asocia la respuesta con el turno de origen una sola vez', async () => {
  const home = await mkdtemp(join(tmpdir(), 'quotalab-skills-'));
  const sessions = join(home, 'sessions');
  const file = join(sessions, 'rollout-skills.jsonl');
  const workspace = { cache: new Map(), headerCache: new Map(), recentCache: new Map() };
  const scan = async () => [...(await recentHistory(home, 'mine', Buffer.alloc(32), false, workspace)).turns.values()];
  try {
    await mkdir(sessions);
    await writeFile(file, [...head, started, prompt('Usá $pruebas-primero'), read, ''].join('\n'));
    assert.equal((await scan())[0].skills, undefined);
    await appendFile(file, [event('event_msg', { type: 'task_started', turn_id: 'two' }), ok, ''].join('\n'));
    const [first, second] = await scan();
    assert.equal(first.skills[0].origin, 'manual');
    assert.equal(second.skills, undefined);
    assert.equal((await scan())[0].skills.length, 1);
  } finally {
    await rm(home, { recursive: true, force: true });
  }
});

test('la selección nativa confirma el uso aunque no se relea el archivo', () => {
  const injected = event('response_item', {
    type: 'message', role: 'user', content: [{ type: 'input_text', text: '<skill>\n<name>pruebas-primero</name>\n<path>' + path + '</path>\n' + front + '</skill>' }],
    internal_chat_message_metadata_passthrough: { content_item_kinds: ['skills.selected_skill_instructions'] },
  });
  const [turn] = parse([prompt('Dale'), injected, read, ok]);
  assert.deepEqual(turn.skills, [{ name: 'pruebas-primero', time: 10, origin: 'manual', evidence: 'injected' }]);
  assert.equal(turn.messages.size, 1);
  assert.equal(parse([injected.replace('skills.selected_skill_instructions', 'host_skills.instructions')])[0].skills, undefined);
});

test('identificadores de skills y unión determinista con orígenes explícitos', () => {
  assert.equal(skillFromPath(path), 'pruebas-primero');
  assert.equal(skillFromPath('/home/u/.gemini/antigravity/skills/implementar/SKILL.md'), 'implementar');
  assert.equal(skillFromPath('~/.codex/skills/.system/imagegen/SKILL.md'), 'imagegen');
  assert.equal(skillFromPath('~/.agents/skills/revisar/SKILL.md.bak'), null);
  assert.deepEqual([...requestedSkills('[$pruebas-primero](abc) y $revisar-codigo.')], ['pruebas-primero','revisar-codigo']);
  assert.deepEqual([...requestedSkills('/implementar esto')], ['implementar']);
  const a = { name:'a', origin:'unknown', time:10, evidence:'read' };
  const b = { name:'b', origin:'agent', time:5, evidence:'read' };
  const c = { ...a, origin:'manual', time:20, evidence:'invoked' };
  assert.deepEqual(mergeSkills([a,b], undefined, [c]), [b,c]);
  const crossPool = [{ ...a, pool: 'gemini' }, { ...b, name: 'a', pool: 'claude_gpt' }];
  assert.deepEqual(mergeSkills(crossPool), [...crossPool].reverse());
  assert.equal(a.origin, 'unknown');
});
