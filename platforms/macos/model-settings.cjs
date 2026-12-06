const { randomUUID } = require('node:crypto');
const api = require('./api.cjs');
const cli = require('./providers.cjs');

const cliTypes = Object.keys(cli.catalog);
const efforts = ['default', 'minimal', 'low', 'medium', 'high', 'xhigh'];
const routeKey = (id, model) => JSON.stringify([id, model]);
const passed = model => Boolean(model.text && model.shown !== false);
const available = (accounts, route) => accounts.some(account => account.id === route?.id &&
  account.models.some(model => model.id === route.model && passed(model)));
const findModel = (account, model) => account?.models.find(item => item.id === model);
const limited = error => [402, 429].includes(error.status) || /\bquota\b|usage limit|rate[_ -]?limit|too many requests|out of credits|resource_exhausted/i.test(error.message);

function legacyState(settings, load) {
  const accounts = cliTypes.map(type => ({ id: type, name: type, type, models: cli.catalog[type].map(id => ({ id })) }));
  const saved = [
    ['OpenAI API', 'openAi', 'openai-key.bin.json'],
    ['Claude API', 'claude', 'anthropic-key.bin.json']
  ];
  for (const [type, prefix, file] of saved) {
    const secret = load(file, '');
    if (secret) accounts.push({ id: type, name: type, type, secret, responses: type === 'OpenAI API',
      models: [...new Set([...(settings[prefix + 'ApiModels'] || []), settings[prefix + 'ApiModel']].filter(Boolean))].map(id => ({ id })) });
  }
  const oldModel = { Codex: settings.codexModel, Claude: settings.claudeModel,
    'OpenAI API': settings.openAiApiModel, 'Claude API': settings.claudeApiModel };
  const id = settings.provider;
  return { accounts, main: null, legacy: accounts.some(account => account.id === id) && oldModel[id] ? { id, model: oldModel[id] } : null,
    fallbacks: [], multiple: false };
}

function createModelSettings({ settings, load, save, tools, work, keychain, notify, makeProbe }) {
  let state = load('model-settings.json', null) || legacyState(settings, load);
  let saving = Promise.resolve();
  const running = new Map(), signIns = new Set(), connectionStatus = new Map();

  function view() {
    const { accounts, ...rest } = state;
    return { ...rest, accounts: accounts.map(({ secret, revision, ...account }) => ({
      ...account, connected: cliTypes.includes(account.type) ? connectionStatus.get(account.id) ?? null : Boolean(secret),
      progress: running.get(account.id)?.detail || ''
    })) };
  }

  const publish = () => notify(view());
  function change(fn) {
    const operation = saving.then(async () => {
      const next = fn(state);
      if (next !== state) {
        await save('model-settings.json', next);
        state = next;
      }
      publish();
      return view();
    });
    saving = operation.catch(() => {});
    return operation;
  }
  const get = id => {
    const account = state.accounts.find(item => item.id === id);
    if (!account) throw new Error('Choose an existing connection.');
    return account;
  };
  const replace = (id, mutation) => change(current => ({ ...current, accounts: current.accounts.map(account =>
    account.id === id ? mutation(account) : account) }));
  function readKey(account) {
    if (!account.secret) throw new Error('Add an API key in Settings.');
    try { return keychain.decryptString(Buffer.from(account.secret, 'base64')); }
    catch { throw new Error('Enter the API key again to link it to this Mac.'); }
  }
  function credentials(value) {
    if (typeof value !== 'string' || value.length > 4096) throw new Error('Enter a valid API key.');
    if (!keychain.isEncryptionAvailable()) throw new Error('Unlock the macOS Keychain before saving an API key.');
    return keychain.encryptString(value.trim()).toString('base64');
  }
  async function status(id) {
    const account = get(id);
    const connected = await cli.connected(account.type, tools, work);
    if (state.accounts.some(item => item.id === id)) {
      connectionStatus.set(id, connected);
      publish();
    }
  }

  async function refresh(id) {
    const account = get(id);
    const signal = AbortSignal.timeout(26000);
    const tested = new Map(account.models.map(model => [model.id, model]));
    const found = cliTypes.includes(account.type) ? await cli.models(account.type, tools, work, signal) :
      (await api.models(account, readKey(account), signal)).map(id => ({ id }));
    const result = await replace(id, latest => latest.revision !== account.revision ? latest : { ...latest,
      models: [...new Map([...found.map(model => [model.id, { ...tested.get(model.id), ...model }]),
        ...latest.models.filter(model => (model.manual || model.text) && !found.some(item => item.id === model.id))
          .map(model => [model.id, model])]).values()] });
    return result;
  }

  async function run(route, options) {
    const account = get(route.id);
    const style = [options.instructions, options.answerPrompt].filter(Boolean).join('\n\n');
    const model = findModel(account, route.model);
    const effort = options.probe ?
      cliTypes.includes(account.type) && (!model?.efforts || model.efforts.includes('low')) ? 'low' : 'default'
      : route.effort || 'default';
    const params = { ...options, instructions: style, model: route.model, effort };
    return cliTypes.includes(account.type) ? cli.answer({ ...params, provider: account.type, tools, work }) :
      api.answer({ ...params, account, key: readKey(account) });
  }

  async function test(accountId, ids, mode) {
    const account = get(accountId);
    if (running.has(accountId)) throw new Error('This provider already has a test running.');
    if (!['all', 'selected', 'speed'].includes(mode)) throw new Error('Choose a model test.');
    const keys = Array.isArray(ids) ? new Set(ids) : new Set();
    const candidates = account.models.filter(model => mode === 'all' || keys.has(model.id));
    if (!candidates.length) throw new Error('Choose at least one model to test.');
    const controller = new AbortController();
    const batch = { controller, detail: 'Starting tests…' };
    running.set(accountId, batch);
    publish();
    let scratch, cursor = 0, count = 0, rateLimits = 0;
    const signal = controller.signal;
    function safeStatus(type, error) {
      return limited(error) ? type + ' test hit a usage limit.' :
        /TimeoutError|timed out|timeout/i.test(error.name + ' ' + error.message) ? type + ' test timed out.' :
          type + ' test failed. ' + error.message.slice(0, 150);
    }
    try {
      scratch = await makeProbe(mode !== 'speed');
      async function worker() {
        while (cursor < candidates.length && !signal.aborted) {
          const candidate = candidates[cursor++];
          const route = { id: accountId, model: candidate.id };
          const notes = [], record = { ...candidate };
          async function probe(type, options) {
            try {
              return await run(route, { cwd: scratch.folder, probe: true, signal: AbortSignal.any([signal, AbortSignal.timeout(24000)]),
                ...options });
            } catch (error) {
              if (signal.aborted) return null;
              if (limited(error)) rateLimits++;
              notes.push(safeStatus(type, error));
              return null;
            }
          }
          const text = await probe('Text', { prompt: mode === 'speed' ?
            'Name eight common fruits as a comma-separated list. Only the list.' : 'Reply with OK.' });
          if (text) {
            record.text = mode === 'speed' ? candidate.text || undefined : /^\W*ok\W*$/i.test(text.text);
            if (!record.text && mode !== 'speed') notes.push('Text check returned an unexpected answer.');
            record.first = text.first;
            record.total = text.total;
            record.rate = text.rate;
            record.outputTokens = text.outputTokens;
          }
          if (!signal.aborted && mode !== 'speed' && (record.text || candidate.vision)) {
            const image = await probe('Vision', { prompt: 'Name the main color of this image in one word.', images: [scratch.image] });
            if (image) {
              record.image = new RegExp('\\b' + scratch.color + '\\b', 'i').test(image.text);
              record.visionTime = image.total;
              notes.push(record.image ? 'Image test passed.' : 'Image check returned the wrong color.');
            }
          }
          if (signal.aborted) break;
          count++;
          batch.detail = 'Checked ' + count + ' of ' + candidates.length + (rateLimits ? ' · ' + rateLimits + ' usage limits' : '');
          record.detail = notes.join(' ');
          await replace(accountId, latest => latest.revision !== account.revision ? latest : {
            ...latest, models: latest.models.map(model => model.id === candidate.id ? { ...record, shown: model.shown } : model)
          });
        }
      }
      const parallel = cliTypes.includes(account.type) || /googleapis\.com/i.test(account.url || '') ? 1 : Math.min(2, candidates.length);
      await Promise.all(Array.from({ length: parallel }, worker));
      return { stopped: signal.aborted, count, size: candidates.length, rateLimits };
    } finally {
      running.delete(accountId);
      try { await scratch?.dispose(); } finally { publish(); }
    }
  }

  async function edit(action, value = {}) {
    const { id, model, effort, key, name, type, base, responses } = value;
    if (action === 'refresh') return refresh(id);
    if (action === 'test') return test(id, value.ids, value.mode);
    if (action === 'stop') return running.get(id)?.controller.abort();
    if (action === 'signin') {
      const account = get(id);
      if (!cliTypes.includes(account.type) || signIns.has(id)) throw new Error('A CLI sign-in is already open or unavailable.');
      signIns.add(id);
      try {
        await cli.signIn(account.type, tools, work, () => {
          signIns.delete(id);
          status(id).catch(() => {});
        });
        connectionStatus.set(id, false);
        publish();
      } catch (error) { signIns.delete(id); throw error; }
      return;
    }
    if (action === 'remove') {
      get(id);
      running.get(id)?.controller.abort();
      connectionStatus.delete(id);
      return change(current => ({ ...current, accounts: current.accounts.filter(account => account.id !== id),
        main: current.main?.id === id ? null : current.main, legacy: current.legacy?.id === id ? null : current.legacy,
        fallbacks: current.fallbacks.filter(route => route.id !== id) }));
    }
    if (action === 'add-cli') {
      if (!cliTypes.includes(type)) throw new Error('Choose a CLI provider.');
      const result = await change(current => current.accounts.some(account => account.id === type) ? current :
        { ...current, accounts: [...current.accounts, { id: type, name: type, type, models: cli.catalog[type].map(id => ({ id })) }] });
      status(type).catch(() => {});
      return result;
    }
    if (action === 'account') {
      const previous = id ? get(id) : null;
      if (!api.types.includes(type) || (previous && !api.types.includes(previous.type))) throw new Error('Choose an API provider.');
      const url = api.endpoint(type, base);
      if (typeof name !== 'string' || !name.trim()) throw new Error('Enter a name for this account.');
      const encrypted = key?.trim() ? credentials(key) : '';
      const changedEndpoint = previous && (previous.type !== type || api.endpoint(previous.type, previous.url) !== url ||
        Boolean(previous.responses) !== Boolean(responses));
      if ((changedEndpoint || !previous?.secret) && !encrypted) throw new Error('Enter the API key for this connection.');
      const changed = !previous || changedEndpoint || Boolean(encrypted);
      const account = { id: id || randomUUID(), name: name.trim().slice(0, 70), type, url, responses: Boolean(responses),
        secret: encrypted || previous.secret, revision: changed ? randomUUID() : previous.revision, models: changed ? [] : previous.models };
      if (changed) running.get(account.id)?.controller.abort();
      await change(current => ({ ...current, accounts: previous ? current.accounts.map(item => item.id === id ? account : item) : [...current.accounts, account] }));
      return { id: account.id, view: view() };
    }
    if (action === 'manual') {
      if (typeof model !== 'string' || !model.trim() || model.length > 240) throw new Error('Enter a model ID.');
      get(id);
      const clean = model.trim();
      return replace(id, account => findModel(account, clean) ? account : { ...account, models: [...account.models, { id: clean, manual: true }] });
    }
    if (action === 'show') {
      get(id);
      const ids = new Set(Array.isArray(value.ids) ? value.ids : []);
      return replace(id, account => ({ ...account, models: account.models.map(item => ids.has(item.id) && item.text ?
        { ...item, shown: Boolean(value.shown) } : item) }));
    }
    const route = { id, model, effort: efforts.includes(effort) ? effort : 'default' };
    if (action === 'main' || action === 'add-fallback') {
      if (!available(state.accounts, route)) throw new Error('Choose a model that passed its text test.');
      return change(current => action === 'main' ? { ...current, main: route, legacy: null,
        fallbacks: current.fallbacks.filter(item => routeKey(item.id, item.model) !== routeKey(id, model)) }
        : current.fallbacks.some(item => routeKey(item.id, item.model) === routeKey(id, model)) ||
          (current.main?.id === id && current.main.model === model) ? current :
          { ...current, fallbacks: [...current.fallbacks, { ...route, compare: false }] });
    }
    if (action === 'multiple') return change(current => ({ ...current, multiple: Boolean(value.enabled) }));
    if (['fallback-effort', 'fallback-compare', 'fallback-remove', 'fallback-move'].includes(action)) {
      return change(current => {
        const fallbacks = [...current.fallbacks];
        const i = fallbacks.findIndex(item => item.id === id && item.model === model);
        if (i < 0) return current;
        if (action === 'fallback-effort') fallbacks[i] = { ...fallbacks[i], effort: route.effort };
        if (action === 'fallback-compare') fallbacks[i] = { ...fallbacks[i], compare: Boolean(value.enabled) };
        if (action === 'fallback-remove') fallbacks.splice(i, 1);
        if (action === 'fallback-move') {
          const target = i + (value.up ? -1 : 1);
          if (fallbacks[target]) [fallbacks[i], fallbacks[target]] = [fallbacks[target], fallbacks[i]];
        }
        return { ...current, fallbacks };
      });
    }
    throw new Error('Choose a valid model action.');
  }

  function routes(request = state) {
    const main = available(request.accounts, request.main) ? request.main : request.legacy;
    return { main, fallbacks: request.fallbacks.filter(route => available(request.accounts, route)), multiple: request.multiple };
  }
  function label(route) { return (state.accounts.find(account => account.id === route?.id)?.name || 'AI provider') + (route?.model ? ' · ' + route.model : ''); }
  function canUseImages(route) {
    const model = findModel(state.accounts.find(account => account.id === route?.id), route?.model);
    return Boolean(model?.image || model?.vision || (state.legacy?.id === route?.id && state.legacy?.model === route?.model));
  }
  function checkConnections() { for (const account of state.accounts.filter(item => cliTypes.includes(item.type))) status(account.id).catch(() => {}); }
  function stop() { for (const batch of running.values()) batch.controller.abort(); cli.closeIdle(); }
  return { view, edit, run, routes, label, canUseImages, checkConnections, stop };
}

module.exports = { createModelSettings, legacyState, routeKey, limited };
