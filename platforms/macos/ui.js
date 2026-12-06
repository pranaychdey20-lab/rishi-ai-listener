const api = window.margin;
const mode = location.search.slice(1) || 'main';
const $ = selector => document.querySelector(selector);
const $$ = selector => [...document.querySelectorAll(selector)];
const state = { page: 'listen', selected: null };
document.body.dataset.mode = mode;
document.body.append(document.getElementById(mode).content.cloneNode(true));

const icons = {
  mic: '<rect x="9" y="3" width="6" height="12" rx="3"/><path d="M5 11a7 7 0 1 0 14 0M12 18v4M9 22h6"/>',
  notes: '<rect x="5" y="3" width="14" height="18" rx="2"/><path d="M8 7h8M8 11h8M8 15h6"/>',
  answers: '<path d="M4 5h16v11H9l-5 4z"/>',
  screen: '<rect x="3" y="4" width="18" height="13" rx="2"/><path d="M12 17v4m-4 0h8M7 9V8h2m8 1V8h-2M7 12v1h2m8-1v1h-2"/>',
  settings: '<path d="m10 3-.6 2.4L7 6.8l-2.4-.7-1.2 2.1 1.8 1.8v2.9l-1.8 1.7 1.2 2.1 2.4-.7 2.4 1.5.6 2.5h2.5l.6-2.5 2.4-1.5 2.4.7 1.3-2.1-1.8-1.7V10l1.8-1.8-1.3-2.1-2.4.7-2.4-1.4-.6-2.4z"/><circle cx="11.3" cy="11.5" r="3"/>'
};
for (const node of $$('[data-icon]')) {
  node.setAttribute('aria-hidden', 'true');
  node.innerHTML = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.45" stroke-linecap="round" stroke-linejoin="round">' +
    icons[node.dataset.icon] + '</svg>';
}
for (const node of $$('.mark')) for (const height of [8, 15, 22, 14, 8]) {
  const bar = document.createElement('i');
  bar.style.height = height + 'px';
  node.append(bar);
}
function theme(value) {
  const name = value === 'light' ? 'light' : 'dark';
  document.documentElement.dataset.theme = name;
  for (const [key, token] of Object.entries(state.palette[name])) {
    const color = Array.isArray(token) ? 'linear-gradient(' + token.join(',') + ')' : token;
    document.documentElement.style.setProperty('--' + key, color);
  }
}
function report(text) {
  const message = $('.notice');
  if (!message) return;
  message.textContent = text;
  message.hidden = !text;
}
function preferences(value) {
  state.settings = value;
  theme(value.theme);
  if (mode !== 'main') return;
  for (const control of $$('[data-setting]')) {
    const current = value[control.dataset.setting];
    if (control.type === 'checkbox') control.checked = current;
    else control.value = current;
  }
  if (!$('#prompt').matches(':focus')) $('#prompt').value = value.answerPrompt;
  $('#history-sticky').hidden = !value.overlays;
}
function save(value) { return api.save(value).catch(error => report(error.message)); }
function navigate(page) {
  state.page = page;
  for (const section of $$('[data-view]')) section.hidden = section.dataset.view !== page;
  for (const button of $$('nav [data-page]')) {
    if (button.dataset.page === page) button.setAttribute('aria-current', 'page');
    else button.removeAttribute('aria-current');
  }
  $('.workspace').scrollTop = 0;
}
function status(message) {
  Object.assign(state, { listening: message.listening, busy: message.busy });
  for (const node of $$('[data-status]')) node.textContent = message.text ??
    (state.listening ? 'Listening' : state.busy ? 'Preparing an answer' : 'Ready');
  const listen = $('#listen-button');
  listen.lastElementChild.textContent = state.listening ? 'Stop listening' : 'Start listening';
  listen.disabled = false;
  $('#screen-button').disabled = state.busy || state.listening;
  $('.composer button[type="submit"]').disabled = state.busy || state.listening || !$('#question').value.trim();
}
function button(text, action) {
  const element = document.createElement('button');
  element.textContent = text;
  element.onclick = action;
  return element;
}
function showNotes(notes) {
  const count = notes.length;
  $('.note-count').textContent = count ? count + (count === 1 ? ' document ready to use.' : ' documents ready to use.')
    : 'Add documents to give your answers context.';
  $('#notes-list').replaceChildren(...notes.map(note => {
    const row = document.createElement('div'), title = document.createElement('span');
    row.className = 'card';
    title.textContent = note.name;
    row.append(title, button('Remove', () => api.removeNote(note.id).then(showNotes).catch(error => report(error.message))));
    return row;
  }));
}
function showHistory(answers) {
  state.answers = answers;
  const ids = new Set(state.sessions.map(session => session.id));
  const earlier = answers.filter(item => !ids.has(item.sessionId));
  const picker = $('#answer-session');
  if (!earlier.length && state.viewedSession === '') state.viewedSession = state.activeId;
  const choices = state.sessions.map(session => new Option(session.name, session.id));
  if (earlier.length) choices.push(new Option('Earlier answers', ''));
  picker.replaceChildren(...choices);
  picker.value = state.viewedSession;
  $('#delete-session').hidden = state.viewedSession === '';
  const visible = state.viewedSession === '' ? earlier : answers.filter(item => item.sessionId === state.viewedSession);
  state.selected = visible.find(item => item.id === state.selected?.id) || visible[0];
  $('#history-detail').hidden = !state.selected;
  const list = $('#answer-list');
  list.replaceChildren(...visible.map(item => {
    const row = button((item.question || item.body.split('\n')[0]).slice(0, 85), () => {
      state.selected = item;
      showHistory(state.answers);
    });
    row.setAttribute('aria-pressed', item === state.selected);
    return row;
  }));
  const comparisons = $('#history-comparisons');
  comparisons.replaceChildren();
  if (state.selected) {
    window.marginRenderAnswer($('#history-body'), state.selected.body);
    for (const item of state.selected.comparisons || []) {
      const details = document.createElement('details'), label = document.createElement('summary'), content = document.createElement('div');
      label.textContent = item.provider;
      content.className = 'answer-content';
      const copy = button('Copy', () => api.copy(item.body));
      copy.setAttribute('aria-label', 'Copy answer from ' + item.provider);
      details.append(label, content, copy);
      details.ontoggle = () => { if (details.open && !content.hasChildNodes()) window.marginRenderAnswer(content, item.body); };
      comparisons.append(details);
    }
  }
  else list.textContent = 'Completed answers in this session will appear here.';
}

function showSessions({ activeId, sessions, answers }) {
  if (answers) state.answers = answers;
  Object.assign(state, { activeId, sessions, viewedSession: activeId });
  showHistory(state.answers);
}

async function changeSession(operation) {
  const picker = $('#answer-session'), create = $('#new-session'), remove = $('#delete-session');
  picker.disabled = create.disabled = remove.disabled = true;
  try { showSessions(await operation); }
  catch (error) { report(error.message); showHistory(state.answers); }
  finally { picker.disabled = create.disabled = remove.disabled = false; }
}

let capture, switching = false;
function release(record) {
  for (const stream of record.streams) for (const track of stream.getTracks()) track.stop();
  if (record.context) record.context.close().catch(() => {});
}
async function toggle() {
  if (switching) return;
  switching = true;
  try {
    if (capture) {
      const record = capture;
      capture = undefined;
      try {
        await new Promise(resolve => {
          record.flushed = resolve;
          record.node.port.postMessage('flush');
          setTimeout(resolve, 250);
        });
      } finally { release(record); }
      api.recording('stop').catch(error => report(error.message));
      return;
    }
    const next = { streams: [] };
    report('');
    try {
      const options = await api.recording('start');
      if (!options) return;
      if (options.audio !== 'microphone') {
        const display = await navigator.mediaDevices.getDisplayMedia({ video: { displaySurface: 'monitor', frameRate: { max: 1 } }, audio: true });
        next.streams.push(display);
        if (!display.getAudioTracks().some(track => track.readyState === 'live'))
          throw new Error('Allow System Audio Recording for Rishi in macOS System Settings.');
      }
      if (options.audio !== 'system') {
        next.streams.push(await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true }, video: false }));
      }
      const context = next.context = new AudioContext({ sampleRate: 16000 });
      await context.audioWorklet.addModule('audio-worklet.js');
      const node = next.node = new AudioWorkletNode(context, 'margin-audio');
      node.port.onmessage = event => {
        if (event.data.samples?.length) api.samples(event.data.samples);
        if (event.data.final) next.flushed?.();
      };
      const gain = context.createGain();
      gain.gain.value = 1 / next.streams.length;
      for (const stream of next.streams) {
        const audioOnly = new MediaStream(stream.getAudioTracks());
        context.createMediaStreamSource(audioOnly).connect(gain);
      }
      gain.connect(node).connect(context.destination);
      await context.resume();
      capture = next;
      await api.recording('ready');
    } catch (error) {
      capture = undefined;
      release(next);
      await api.recording('abort', error.message);
      report(error.message);
    }
  } finally { switching = false; }
}

let last = '';
const wave = mode === 'listener' ? $('.wave') : null;
const bars = wave ? Array.from({ length: 57 }, (_, index) => {
  const bar = document.createElement('i'), x = index - 28;
  const gaussian = (value, width) => Math.exp(-value * value / width);
  const envelope = gaussian(x - 1, 10) + .58 * gaussian(x + 11, 8) + .49 * gaussian(x - 14, 9) + .08 * gaussian(x, 240);
  bar.style.opacity = Math.min(1, .12 + .86 * Math.sqrt(envelope) + .23 * gaussian(x, 290));
  if (x > 9) bar.className = 'rose';
  wave.append(bar);
  return { bar, envelope };
}) : [];
const reducedMotion = matchMedia('(prefers-reduced-motion: reduce)');
function drawWave(message) {
  const strength = Math.min(1, message.level * 4);
  bars.forEach(({ bar, envelope }, index) => {
    const movement = reducedMotion.matches ? 1 : .93 + .07 * Math.sin(index * .48 + message.time * .008);
    bar.style.height = (3 + (25 + 11 * strength) * envelope * movement) + 'px';
  });
}
if (wave) drawWave({ time: 0, level: 0 });
function showAnswer(value, pending, label) {
  const body = $('.answer-content'), atEnd = body.scrollHeight - body.scrollTop - body.clientHeight < 12;
  window.marginRenderAnswer(body, value);
  last = value;
  if (atEnd && pending) body.scrollTop = body.scrollHeight;
  $('.answer-status').textContent = pending ? 'Answering' : 'Answer';
  $('#cancel').hidden = !pending;
  const model = $('.sticky-model');
  model.hidden = !label;
  model.textContent = label || '';
  model.title = label || '';

}

function setTranscript(value) {
  const editor = mode === 'transcript' ? $('.transcript-input') : $('#transcript-edit');
  if (!editor) return;
  if (mode === 'main') $('#last-transcript').hidden = !value;
  editor.value = value || '';
}

function bindTranscript(editor) {
  editor.onkeydown = event => {
    if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
      event.preventDefault();
      api.editTranscript(editor.value).catch(error => report(error.message));
    }
    if (event.key === 'Escape' && mode === 'transcript') api.close();
  };
}

document.addEventListener('click', event => {
  const link = event.target.closest('a[href]');
  if (!link) return;
  event.preventDefault();
  if (event.isTrusted) api.link(link.href);
});
if (mode === 'main') window.marginToggleCapture = toggle;
api.events(message => {
  if (message.type === 'preferences') preferences(message.settings);
  if (mode === 'main') {
    if (message.type === 'status') status(message);
    if (message.type === 'navigate') navigate(message.page);
    if (message.type === 'history') showHistory(message.answers);
    if (message.type === 'error') report(message.text);
    if (message.type === 'models') window.rishiModels.render(message.value);
    if (message.type === 'saved-transcript') setTranscript(message.value);
  }
  if (mode === 'listener' && message.type === 'wave') drawWave(message);
  if (mode === 'transcript' && message.type === 'transcript') {
    const editor = $('.transcript-input');
    editor.hidden = true;
    $('.transcript-words').hidden = false;
    $('#transcript-label').textContent = 'Live transcript';
    let words = message.words || 'Waiting for speech…';
    if (words.length > 65) {
      const cut = words.indexOf(' ', words.length - 65);
      if (cut >= 0 && cut < words.length - 16) words = '…' + words.slice(cut + 1);
    }
    $('.transcript-words').textContent = words;
  }
  if (mode === 'transcript' && message.type === 'saved-transcript') {
    setTranscript(message.value);
    $('#transcript-label').textContent = 'Transcript';
    $('.transcript-words').hidden = true;
    $('.transcript-input').hidden = false;
  }
  if (mode === 'sticky' && message.type === 'answer') showAnswer(message.value, message.pending, message.label);
});
api.state().then(initial => {
  state.palette = initial.palette;
  preferences(initial.settings);
  if (mode === 'listener') return void ($('#stop').onclick = api.toggle);
  if (mode === 'transcript') { bindTranscript($('.transcript-input')); return; }
  if (mode === 'sticky') {
    $('#close').onclick = api.close;
    $('#cancel').onclick = api.cancel;
    $('#copy').onclick = () => api.copy(last);
    $('#history').onclick = api.history;
    window.addEventListener('keydown', event => { if (event.key === 'Escape') api.close(); });
    return;
  }
  status(initial);
  $('#update-status').textContent = 'Installed version ' + initial.installedVersion;
  $('#check-update').onclick = async () => {
    const button = $('#check-update'), status = $('#update-status');
    button.disabled = true;
    status.textContent = 'Checking GitHub…';
    try {
      const tag = await api.checkUpdate();
      status.textContent = tag ? tag + ' is available.' : 'Rishi is up to date.';
      if (tag && window.confirm('Install Rishi ' + tag + '? Rishi will reopen when setup finishes.')) {
        status.textContent = 'Downloading the installer…';
        await api.applyUpdate(tag);
      }
    } catch (error) { status.textContent = error.message; }
    finally { button.disabled = false; }
  };
  showNotes(initial.notes);
  state.answers = initial.answers;
  showSessions(initial);
  $('#answer-session').onchange = event => {
    const id = event.target.value;
    if (id) changeSession(api.selectSession(id));
    else { state.viewedSession = ''; showHistory(state.answers); }
  };
  $('#new-session').onclick = () => changeSession(api.newSession());
  $('#delete-session').onclick = () => {
    const item = state.sessions.find(session => session.id === state.viewedSession);
    if (item && window.confirm('Delete ' + item.name + ' and its saved questions and answers?'))
      changeSession(api.deleteSession(item.id));
  };
  for (const node of $$('[data-page]')) node.onclick = () => { report(''); navigate(node.dataset.page); };
  for (const node of $$('[data-setting]')) node.onchange = () => save({
    [node.dataset.setting]: node.type === 'checkbox' ? node.checked : node.value
  });
  window.rishiModels.init();
  window.rishiModels.render(initial.modelSettings);
  if (initial.transcript) setTranscript(initial.transcript);
  bindTranscript($('#transcript-edit'));
  $('#prompt-form').onsubmit = async event => {
    event.preventDefault();
    if (await save({ answerPrompt: $('#prompt').value })) report('Answer prompt saved.');
  };
  $('form.composer').onsubmit = event => {
    event.preventDefault();
    report('');
    api.ask($('#question').value).catch(error => report(error.message));
  };
  $('#question').oninput = () => status(state);
  $('#question').onkeydown = event => {
    if (event.key === 'Enter' && (event.metaKey || event.ctrlKey)) { event.preventDefault(); event.target.form.requestSubmit(); }
  };
  $('#listen-button').onclick = api.toggle;
  $('#screen-button').onclick = () => { report(''); api.screenshot().catch(error => report(error.message)); };
  $('#import').onclick = async () => {
    const control = $('#import');
    control.disabled = true;
    try {
      const result = await api.note();
      showNotes(result.notes);
      report(result.failures.join(' • '));
    } catch (error) { report(error.message); }
    finally { control.disabled = false; }
  };
  $('#history-copy').onclick = () => { if (state.selected) api.copy(state.selected.body); };
  $('#history-sticky').onclick = () => { if (state.selected) api.sticky(state.selected.id); };
}).catch(error => report(error.message));
