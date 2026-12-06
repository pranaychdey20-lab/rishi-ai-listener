(() => {
  const api = window.margin;
  const $ = selector => document.querySelector(selector);
  const open = new Set(), checked = new Map(), messages = new Map(), busy = new Set();
  let data, editing, pendingFallback, pendingEffort = 'default';
  const cli = ['Codex', 'Claude'];
  const types = [...cli, 'OpenAI API', 'Claude API', 'Groq API', 'OpenAI-compatible API', 'Anthropic-compatible API'];
  const key = route => route ? JSON.stringify([route.id, route.model]) : '';
  const escapeKey = id => CSS.escape(id);
  const el = (tag, text, className) => {
    const node = document.createElement(tag);
    if (text) node.textContent = text;
    if (className) node.className = className;
    return node;
  };
  function button(text, action, style) {
    const node = el('button', text, style);
    node.type = 'button';
    node.onclick = action;
    return node;
  }
  const units = value => value < 1000 ? Math.round(value) + ' ms' : (value / 1000).toFixed(2) + ' s';
  const time = model => Number.isFinite(model?.first) ? units(model.first) + ' first' :
    Number.isFinite(model?.total) ? units(model.total) + ' total' : '';
  const capability = model => model?.text ? model.image ? 'Text+vision' : 'Text' : '';
  const routeFor = (id, model) => ({ id, model });
  const cmp = (a, b) => (a.first ?? a.total ?? Infinity) - (b.first ?? b.total ?? Infinity) || a.id.localeCompare(b.id);
  function label(account, model) { return account.name + ' · ' + model.id; }

  async function run(action, value, id, message) {
    if (id) {
      busy.add(id);
      if (message) messages.set(id, message);
      render();
    }
    try {
      return await api.models(action, value);
    } catch (error) {
      messages.set(id || 'global', error.message.replace(/^Error invoking remote method 'models': Error: /, ''));
      return null;
    } finally {
      if (id) busy.delete(id);
      render();
    }
  }

  function selected(id) {
    if (!checked.has(id)) checked.set(id, new Set());
    return checked.get(id);
  }

  function displayHeading(account) {
    const label = el('div', '', 'connection-title');
    label.append(el('strong', account.name), el('span', account.type === 'Codex' ? 'Codex CLI · Rishi sign-in'
      : account.type === 'Claude' ? 'Claude Code' : account.type));
    return label;
  }

  function formatEffort(raw) {
    const value = raw || 'default';
    return value === 'default' ? 'Provider default' : value === 'xhigh' ? 'Extra high' : value[0].toUpperCase() + value.slice(1);
  }

  function reasoning(model, value, change) {
    const picker = el('select');
    picker.setAttribute('aria-label', 'Reasoning effort');
    let levels = Array.isArray(model?.efforts) && model.efforts.length ? model.efforts : ['minimal', 'low', 'medium', 'high', 'xhigh'];
    if (value && value !== 'default' && !levels.includes(value)) levels = [...levels, value];
    picker.replaceChildren(...['default', ...new Set(levels.filter(level => level !== 'default'))]
      .map(level => new Option(formatEffort(level), level)));
    picker.value = value || 'default';
    picker.onchange = () => change(picker.value);
    return picker;
  }

  function row(account, model) {
    const line = el('label', '', 'connection-model');
    const check = el('input');
    check.type = 'checkbox';
    check.checked = selected(account.id).has(model.id);
    check.setAttribute('aria-label', model.id);
    check.onchange = () => {
      if (check.checked) selected(account.id).add(model.id); else selected(account.id).delete(model.id);
      const summary = $('[data-account="' + escapeKey(account.id) + '"] .connection-selection');
      if (summary) summary.textContent = selectionSummary(account);
    };
    const body = el('span', '', 'connection-model-name');
    const title = el('span', model.id);
    title.title = model.id;
    const metrics = [
      Number.isFinite(model.total) ? 'Total ' + units(model.total) : '',
      Number.isFinite(model.visionTime) ? 'Vision ' + units(model.visionTime) : '',
      Number.isFinite(model.rate) ? Math.round(model.rate) + ' chars/s' : '',
      model.detail
    ].filter(Boolean).join(' · ');
    body.append(title);
    if (metrics) { const detail = el('small', metrics); detail.title = metrics; body.append(detail); }
    const state = capability(model) || (model.detail ? 'Check again' : 'Untested');
    const shown = capability(model) && model.shown === false ? ' · Hidden' : '';
    const badge = el('span', state + shown, 'capability-tag');
    badge.title = state + shown;
    line.append(check, body, badge, el('span', time(model) || '—', 'model-time'));
    return line;
  }

  function selectionSummary(account) {
    const count = account.models.filter(model => selected(account.id).has(model.id)).length;
    return count + ' selected · ' + account.models.length + ' models';
  }

  function provider(account) {
    const details = el('details', '', 'connection');
    details.dataset.account = account.id;
    details.open = open.has(account.id);
    const summary = el('summary');
    const indicator = el('span', account.connected === true ? 'Connected' : account.connected === null ? 'Checking connection…' : 'Sign-in required',
      'connection-status' + (account.connected ? ' is-connected' : ''));
    summary.append(displayHeading(account), indicator);
    details.append(summary);
    const body = el('div', '', 'connection-body');
    summary.onclick = event => {
      event.preventDefault();
      if (open.has(account.id)) open.delete(account.id); else open.add(account.id);
      render();
      $('[data-account="' + escapeKey(account.id) + '"] summary')?.focus();
    };
    if (!details.open) return details;
    const isCli = cli.includes(account.type), actions = el('div', '', 'connection-actions');
    const fetch = button(isCli ? 'Refresh models' : 'Fetch models',
      () => run('refresh', { id: account.id }, account.id, 'Fetching models…').then(result => {
        if (result) { messages.delete(account.id); render(); }
      }));
    fetch.disabled = busy.has(account.id) || Boolean(account.progress);
    if (isCli) actions.append(fetch, button(account.connected ? 'Sign in again' : 'Sign in', async () => {
      const result = await run('signin', { id: account.id }, account.id, 'Opening sign-in in your browser…');
      if (result !== null) { messages.set(account.id, 'Complete sign-in in your browser.'); render(); }
    }));
    else actions.append(fetch, button('Edit connection', () => openAccount(account)));
    actions.append(button('Remove provider', async () => {
      if (window.confirm('Remove ' + account.name + ' from Rishi?')) {
        await run('remove', { id: account.id }, account.id);
        open.delete(account.id);
        checked.delete(account.id);
      }
    }));
    body.append(actions);
    if (account.models.length) {
      body.append(el('p', 'Fastest first · Low or provider-default reasoning', 'connection-muted'));
      const list = el('div', '', 'connection-models');
      list.append(...[...account.models].sort(cmp).map(model => row(account, model)));
      body.append(list);
    }
    body.append(el('p', selectionSummary(account), 'connection-selection connection-muted'));
    const tests = el('div', '', 'connection-actions');
    for (const [title, mode] of [['Test selected', 'selected'], ['Test all models', 'all'], ['Measure speed', 'speed']]) {
      const test = button(title, async () => {
        const result = await run('test', { id: account.id, ids: [...selected(account.id)], mode }, account.id, 'Starting tests…');
        if (result) {
          messages.set(account.id, 'Checked ' + result.count + ' of ' + result.size + (result.stopped ? ' · Stopped' : '') +
            (result.rateLimits ? ' · ' + result.rateLimits + ' usage limits' : ''));
          render();
        }
      }, mode === 'selected' ? 'primary' : '');
      test.disabled = busy.has(account.id) || Boolean(account.progress) || !account.models.length;
      tests.append(test);
    }
    if (account.progress) tests.append(button('Stop', () => api.models('stop', { id: account.id })));
    body.append(tests);
    const visibility = el('div', '', 'connection-actions connection-secondary');
    for (const [shown, title] of [[true, 'Show in Answering models'], [false, 'Hide from Answering models']])
      visibility.append(button(title, () => run('show', { id: account.id, ids: [...selected(account.id)], shown }, account.id)));
    body.append(visibility);
    const status = el('p', account.progress || messages.get(account.id), 'connection-muted connection-message');
    status.setAttribute('role', 'status');
    body.append(status);
    const manual = el('details', '', 'connection-manual');
    manual.append(el('summary', 'Enter model ID'));
    const input = el('input');
    input.placeholder = 'Model ID from the provider';
    input.maxLength = 240;
    input.setAttribute('aria-label', 'Model ID');
    const manualRow = el('div', '', 'connection-actions');
    manualRow.append(input, button('Add model ID', () => run('manual', { id: account.id, model: input.value }, account.id)));
    manual.append(manualRow);
    body.append(manual);
    details.append(body);
    return details;
  }

  function openAccount(existing) {
    editing = existing?.id || '';
    const form = $('#connection-form');
    form.reset();
    form.elements.type.replaceChildren(...(existing ? types.filter(type => !cli.includes(type)) : types).map(type => new Option(type)));
    form.elements.type.value = existing?.type || 'OpenAI API';
    form.elements.accountName.value = existing?.name || '';
    form.elements.base.value = existing?.url || '';
    form.elements.responses.checked = existing?.responses ?? true;
    form.elements.key.placeholder = existing ? 'Leave blank to keep the saved key' : '';
    $('#connection-error').textContent = '';
    updateAccountForm(true);
    $('#connection-dialog').showModal();
    form.elements.type.focus();
  }

  function updateAccountForm(initial = false) {
    const form = $('#connection-form'), type = form.elements.type.value;
    const compatible = type.endsWith('-compatible API');
    form.querySelectorAll('[data-api-field]').forEach(node => { node.hidden = cli.includes(type); });
    $('#endpoint-field').hidden = !compatible;
    $('#response-field').hidden = type !== 'OpenAI-compatible API';
    if (!initial) form.elements.responses.checked = type === 'OpenAI API';
    form.elements.accountName.required = !cli.includes(type);
    form.elements.base.required = compatible;
  }

  function renderRoutes() {
    const records = data.accounts.flatMap(account => account.models.filter(model => model.text && model.shown !== false)
      .map(model => ({ account, model, route: routeFor(account.id, model.id) }))).sort((a, b) => cmp(a.model, b.model));
    const lookup = new Map(records.map(item => [key(item.route), item]));
    const main = lookup.get(key(data.main));
    const mainPicker = $('#main-model'), fallbackPicker = $('#fallback-model');
    function option(item) {
      const { account, model, route } = item;
      return new Option([label(account, model), capability(model), time(model)].filter(Boolean).join(' · '), key(route));
    }
    mainPicker.replaceChildren(new Option(records.length ? 'Choose a tested model' : 'Test a model in AI providers', ''), ...records.map(option));
    mainPicker.value = main ? key(main.route) : '';
    mainPicker.title = mainPicker.selectedOptions[0].textContent;
    mainPicker.onchange = () => {
      const record = lookup.get(mainPicker.value);
      if (record) run('main', { ...record.route, effort: 'default' });
    };
    const reasoningArea = $('#main-reasoning');
    const mainEffort = reasoning(main?.model, data.main?.effort, effort => {
      if (main) run('main', { ...main.route, effort });
    });
    mainEffort.disabled = !main;
    reasoningArea.replaceChildren(mainEffort);
    $('#main-model-metadata').replaceChildren(...(main ? [el('span', capability(main.model), 'capability-tag'),
      el('span', time(main.model), 'model-time')] : data.legacy ? [el('span', 'Using the previous model until you select a tested one.', 'connection-muted')] : []));
    $('#multiple-replies').checked = data.multiple;
    const fallbacks = data.fallbacks.map((route, index, list) => {
      const account = data.accounts.find(item => item.id === route.id);
      const model = account?.models.find(item => item.id === route.model);
      const card = el('section', '', 'fallback-model-row');
      const grid = el('div', '', 'answer-model-grid');
      const title = el('strong', (index + 1) + '. ' + (account?.name || 'Provider') + ' · ' + route.model, 'fallback-model-name');
      title.title = title.textContent;
      const metadata = el('div', '', 'answer-model-metadata');
      metadata.append(el('span', capability(model) || 'Retest required', 'capability-tag'), el('span', time(model), 'model-time'));
      const modelText = el('div', '', 'fallback-model-summary');
      modelText.append(title, metadata);
      grid.append(modelText, reasoning(model, route.effort, effort => run('fallback-effort', { ...route, effort })));
      const actions = el('div', '', 'connection-actions');
      const up = button('Move up', () => run('fallback-move', { ...route, up: true }));
      up.disabled = index === 0;
      const down = button('Move down', () => run('fallback-move', { ...route, up: false }));
      down.disabled = index === list.length - 1;
      actions.append(up, down, button('Remove', () => run('fallback-remove', route)));
      if (data.multiple) {
        const toggle = el('label', '', 'inline-switch'), checkbox = el('input');
        checkbox.type = 'checkbox';
        checkbox.checked = Boolean(route.compare);
        checkbox.onchange = () => run('fallback-compare', { ...route, enabled: checkbox.checked });
        toggle.append(checkbox, el('span', 'Include in multiple replies'));
        actions.append(toggle);
      }
      card.append(grid, actions);
      return card;
    });
    $('#fallback-models').replaceChildren(...fallbacks);
    const used = new Set(data.fallbacks.map(key));
    used.add(key(data.main));
    const choices = records.filter(item => !used.has(key(item.route)));
    fallbackPicker.replaceChildren(new Option('Choose a fallback model', ''), ...choices.map(option));
    if (!choices.some(item => key(item.route) === pendingFallback)) pendingFallback = '';
    fallbackPicker.value = pendingFallback;
    fallbackPicker.title = fallbackPicker.selectedOptions[0].textContent;
    fallbackPicker.onchange = () => { pendingFallback = fallbackPicker.value; pendingEffort = 'default'; renderRoutes(); };
    const picked = lookup.get(pendingFallback);
    const fallbackEffort = reasoning(picked?.model, pendingEffort, value => { pendingEffort = value; });
    fallbackEffort.disabled = !picked;
    $('#fallback-reasoning').replaceChildren(fallbackEffort);
    $('#add-fallback').disabled = !picked;
    $('#add-fallback').onclick = () => { if (picked) run('add-fallback', { ...picked.route, effort: pendingEffort }); };
    const legacy = data.accounts.find(account => account.id === data.legacy?.id);
    $('.composer .provider').textContent = main ? label(main.account, main.model) :
      legacy ? legacy.name + ' · ' + data.legacy.model : 'Choose an answer model';
    $('.composer .provider').title = $('.composer .provider').textContent;
  }

  function render() {
    if (!data || !$('#connection-list')) return;
    const list = $('#connection-list');
    const scroll = new Map(Array.from(list.querySelectorAll('[data-account]'), item => [item.dataset.account,
      { models: item.querySelector('.connection-models')?.scrollTop, manual: item.querySelector('.connection-manual')?.open }]));
    const active = document.activeElement;
    const account = active?.closest('[data-account]')?.dataset.account;
    const identity = active?.getAttribute('aria-label') || active?.textContent;
    list.replaceChildren(...data.accounts.map(provider));
    for (const item of list.querySelectorAll('[data-account]')) {
      const previous = scroll.get(item.dataset.account);
      if (!previous) continue;
      const models = item.querySelector('.connection-models'), manual = item.querySelector('.connection-manual');
      if (models) models.scrollTop = previous.models || 0;
      if (manual) manual.open = Boolean(previous.manual);
    }
    if (account) {
      const current = list.querySelector('[data-account="' + escapeKey(account) + '"]');
      const replacement = Array.from(current?.querySelectorAll('summary,button,input[type="checkbox"]') || [])
        .find(node => (node.getAttribute('aria-label') || node.textContent) === identity);
      replacement?.focus({ preventScroll: true });
    }
    $('#model-error').textContent = messages.get('global') || '';
    renderRoutes();
  }

  window.rishiModels = {
    render(value) { data = value; render(); },
    init() {
      $('#add-provider').onclick = () => openAccount();
      $('#close-connection').onclick = () => $('#connection-dialog').close();
      const form = $('#connection-form');
      form.elements.type.onchange = () => updateAccountForm();
      form.onsubmit = async event => {
        event.preventDefault();
        const type = form.elements.type.value;
        const submit = form.querySelector('[type="submit"]');
        submit.disabled = true;
        $('#connection-error').textContent = '';
        try {
          if (cli.includes(type)) {
            await api.models('add-cli', { type });
            open.add(type);
          } else {
            const result = await api.models('account', { id: editing, type, name: form.elements.accountName.value,
              base: form.elements.base.value, key: form.elements.key.value, responses: type === 'OpenAI API' || form.elements.responses.checked });
            open.add(result.id);
            if (!editing) run('refresh', { id: result.id }, result.id, 'Fetching models…').then(view => {
              if (view) { messages.delete(result.id); render(); }
            });
          }
          form.reset();
          $('#connection-dialog').close();
          render();
        } catch (error) {
          $('#connection-error').textContent = error.message.replace(/^Error invoking remote method 'models': Error: /, '');
        } finally { submit.disabled = false; }
      };
      $('#multiple-replies').onchange = event => run('multiple', { enabled: event.target.checked });
    }
  };
})();
