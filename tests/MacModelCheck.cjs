const assert = require('node:assert/strict');
const { test } = require('node:test');
const { createModelSettings, routeKey, limited } = require('../platforms/macos/model-settings.cjs');
const api = require('../platforms/macos/api.cjs');
const { contextFor } = require('../platforms/macos/reference-documents.cjs');

test('macOS registers multiple named API accounts and tests the full catalog without depending on selection', async context => {
  const persisted = new Map();
  const seen = [];
  context.mock.method(api, 'models', async () => ['fast', 'text-only', 'limited']);
  context.mock.method(api, 'answer', async payload => {
    seen.push([payload.account.name, payload.model, payload.images?.length || 0]);
    if (payload.model === 'limited') throw Object.assign(new Error('Usage limit'), { status: 429 });
    if (payload.images?.length && payload.model === 'text-only') throw new Error('Images unsupported');
    return { text: payload.images?.length ? 'Red' : 'OK.', first: 87, total: 120 };
  });
  const store = createModelSettings({
    settings: { provider: 'Codex', codexModel: 'legacy' },
    load: (name, fallback) => persisted.get(name) ?? fallback,
    save: async (name, value) => persisted.set(name, value),
    keychain: { isEncryptionAvailable: () => true, encryptString: Buffer.from, decryptString: b => b.toString() },
    notify: () => {}, makeProbe: async () => ({ folder: 'test', image: 'mock', color: 'red', dispose: async () => {} })
  });
  assert.deepEqual(store.routes().main, { id: 'Codex', model: 'legacy' });
  async function connect(name) {
    const { id } = await store.edit('account', { type: 'OpenAI-compatible API', name,
      base: 'https://example.test/v1', key: 'unit-test-placeholder' });
    await store.edit('refresh', { id });
    return id;
  }
  const one = await connect('Personal'), two = await connect('Work');
  assert.notEqual(one, two);
  assert(!JSON.stringify(store.view()).includes('secret'));
  assert(!JSON.stringify(store.view()).includes('unit-test-placeholder'));
  const report = await store.edit('test', { id: one, mode: 'all', ids: [] });
  assert.equal(report.count, 3);
  assert.equal(report.rateLimits, 1);
  const records = store.view().accounts.find(account => account.id === one).models;
  assert.deepEqual(records.map(({ id, text, image }) => [id, text, image]).sort((a, b) => a[0].localeCompare(b[0])), [
    ['fast', true, true], ['limited', undefined, undefined], ['text-only', true, undefined]
  ]);
  assert(seen.some(call => call[1] === 'fast' && call[2] === 1));
  assert.equal(store.view().accounts.find(account => account.id === two).models[0].text, undefined);
  await assert.rejects(store.edit('main', { id: two, model: 'fast' }), /passed its text test/);
  await store.edit('main', { id: one, model: 'fast', effort: 'low' });
  await store.edit('add-fallback', { id: one, model: 'text-only', effort: 'medium' });
  await store.edit('fallback-compare', { id: one, model: 'text-only', enabled: true });
  await store.edit('multiple', { enabled: true });
  assert.equal(store.routes().main.effort, 'low');
  assert.equal(store.routes().fallbacks[0].effort, 'medium');
  assert.equal(store.routes().fallbacks[0].compare, true);
  assert.equal(store.routes().multiple, true);
  assert(limited(Object.assign(new Error('410'), { status: 429 })));
  assert.notEqual(routeKey(one, 'fast'), routeKey(two, 'fast'));
});

test('streaming timing excludes provider reasoning and returns only visible answer text', async context => {
  const events = [
    { choices: [{ delta: { reasoning_content: 'thinking' } }] },
    { choices: [{ delta: { content: 'Hel' } }] },
    { choices: [{ delta: { content: 'lo' } }] },
    { choices: [], usage: { completion_tokens: 2 } }
  ];
  context.mock.method(global, 'fetch', async (url, options) => {
    assert.equal(url, 'https://example.test/v1/chat/completions');
    assert.equal(JSON.parse(options.body).stream, true);
    return new Response(events.map(data => 'data: ' + JSON.stringify(data) + '\n\n').join('') + 'data: [DONE]\n\n',
      { headers: { 'Content-Type': 'text/event-stream' } });
  });
  const result = await api.answer({ account: { type: 'OpenAI-compatible API', url: 'https://example.test/v1' },
    key: 'mock', model: 'mock-model', prompt: 'Hello', signal: new AbortController().signal });
  assert.equal(result.text, 'Hello');
  assert.equal(result.outputTokens, 2);
  assert(result.first >= 0 && result.total >= result.first);
});

test('reference images are selected only for relevant text or an explicit file and page', () => {
  const notes = [
    { id: 'robot', name: 'Robotics.pdf', stored: 'robot.pdf', pages: ['Unrelated introductory notes.', 'Kinematics of the end effector and revolute joint.'] },
    { id: 'graph', name: 'Tree.png', stored: 'graph.jpg', text: 'Decision tree and entropy.' }
  ];
  assert.equal(contextFor(notes, 'What is photosynthesis?', '', true).visuals.length, 0);
  assert.equal(contextFor(notes, 'Explain kinematics', '', true).visuals.length, 0);
  assert.equal(contextFor(notes, 'Explain the kinematics diagram', '', true).visuals[0].page, 2);
  assert.equal(contextFor(notes, 'Read Robotics.pdf page 1', '', true).visuals[0].page, 1);
  assert.equal(contextFor(notes, 'Describe the decision tree image', '', false).visuals.length, 0);
});
