const { app, BrowserWindow, clipboard, desktopCapturer, dialog, globalShortcut, ipcMain, Menu,
  nativeImage, net, protocol, safeStorage, screen, session, shell, Tray } = require('electron');
const { spawn } = require('node:child_process');
const { Worker } = require('node:worker_threads');
const fs = require('node:fs');
const { access, readFile, writeFile, mkdtemp, rm, rename, stat } = require('node:fs/promises');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const { createHash, randomUUID } = require('node:crypto');
const { createModelSettings, routeKey, limited } = require('./model-settings.cjs');
const documents = require('./reference-documents.cjs');
const { newSession, deleteSession, rememberQuestion, sessionContext } = require('./question-sessions.cjs');

const bundleDir = path.resolve(process.execPath, '../../..');
const outputDir = path.dirname(bundleDir);
const macOutput = [outputDir, path.dirname(outputDir)].find(directory => path.basename(directory).toLowerCase() === 'macos');
const project = macOutput ? path.dirname(macOutput) : outputDir;
const tools = path.join(project, 'tools');
const legacyData = path.join(macOutput || project, 'Margin data');
const dataDir = fs.existsSync(legacyData) ? legacyData : path.join(macOutput || project, 'Rishi data');
const work = path.join(dataDir, 'work');
fs.mkdirSync(work, { recursive: true });
app.setPath('userData', dataDir);
app.setPath('sessionData', path.join(dataDir, 'browser'));
app.setName('Rishi');
protocol.registerSchemesAsPrivileged([{ scheme: 'margin', privileges: { standard: true, secure: true,
  supportFetchAPI: true, corsEnabled: true, stream: true } }]);

const palette = require('./shared/palette.json');
const instructions = fs.readFileSync(path.join(__dirname, 'shared/assistant-prompt.txt'), 'utf8').trim();
const defaults = { theme: 'dark', provider: 'Codex', codexModel: 'gpt-6.2-sol', claudeModel: 'haiku',
  openAiApiModel: '', claudeApiModel: '', openAiApiModels: [], claudeApiModels: [],
  audio: 'system', engine: 'Sherpa', search: false, overlays: false, answerPrompt: '', includeAnswersInContext: false,
  notesWithKnowledge: false };
const library = path.join(dataDir, 'references');
const pdfReader = path.join(__dirname, 'bin', 'pdf-text');
function load(file, fallback) {
  try { return JSON.parse(fs.readFileSync(path.join(dataDir, file), 'utf8')); }
  catch (error) { if (error.code === 'ENOENT') return fallback; throw error; }
}
let settings = { ...defaults, ...load('settings.json', {}) };
let notes = load('notes.json', []);
let answers = load('answers.json', []);
let sessionBook = load('question-sessions.json', null);
let sessionsSaved = Boolean(sessionBook?.sessions?.length);
if (!sessionBook?.sessions?.length) sessionBook = newSession({ sessions: [] });
if (!sessionBook.sessions.some(item => item.id === sessionBook.activeId)) sessionBook.activeId = sessionBook.sessions[0].id;
let savingSessions = Promise.resolve();
let deletingSession = false;
answers = answers.filter(item => !sessionBook.deletedIds?.includes(item.sessionId));
let workspace, listener, transcript, sticky, tray, recording, task, quitting = false, rendererReady = false;
let dismissed = false, savingPreferences = Promise.resolve(), savingNotes = Promise.resolve(), savingAnswers = Promise.resolve();
let currentTranscript = '', comparisonWindows = [];
const models = createModelSettings({ settings, load, save, tools, work, keychain: safeStorage,
  notify: value => { send(workspace, { type: 'models', value }); status(); },
  async makeProbe(vision) {
    const folder = await mkdtemp(path.join(work, 'model-test-'));
    const dispose = () => rm(folder, { recursive: true, force: true });
    const image = path.join(folder, 'sample.jpg');
    const color = Math.random() < .5 ? 'red' : 'blue';
    try {
      if (vision) {
        const pixels = Buffer.alloc(48 * 48 * 4);
        for (let at = 0; at < pixels.length; at += 4) {
          pixels[at + (color === 'red' ? 2 : 0)] = 245;
          pixels[at + 3] = 255;
        }
        await writeFile(image, nativeImage.createFromBitmap(pixels, { width: 48, height: 48 }).toJPEG(90));
      }
      return { folder, image, color, dispose };
    } catch (error) { await dispose(); throw error; }
  }
});
let lastError = '';
const releaseRepo = 'pranaychdey20-lab/rishi-ai-listener';
const updateInstaller = 'Rishi-Setup-Mac.command';
const installedVersion = fs.readFileSync(path.join(__dirname, 'version.txt'), 'utf8').trim();
let pendingUpdate;

function isNewerVersion(offered, current) {
  const version = /^v[0-9]+\.[0-9]+\.[0-9]+$/;
  if (!version.test(offered) || !version.test(current)) return false;
  const left = offered.slice(1).split('.').map(Number), right = current.slice(1).split('.').map(Number);
  const first = left.findIndex((part, index) => part !== right[index]);
  return first >= 0 && left[first] > right[first];
}

async function checkUpdate() {
  const response = await net.fetch('https://api.github.com/repos/' + releaseRepo + '/releases/latest', { signal: AbortSignal.timeout(25000) });
  if (!response.ok) throw new Error('Could not check GitHub for updates.');
  const release = await response.json();
  pendingUpdate = undefined;
  if (release.draft || release.prerelease || !isNewerVersion(release.tag_name, installedVersion)) return '';
  const url = 'https://github.com/' + releaseRepo + '/releases/download/' + release.tag_name + '/' + updateInstaller;
  const asset = release.assets.find(item => item.name === updateInstaller && item.browser_download_url === url &&
    /^sha256:[0-9a-f]{64}$/.test(item.digest));
  if (!asset) throw new Error('GitHub has no verified macOS installer for this release.');
  pendingUpdate = { tag: release.tag_name, url, digest: asset.digest.slice(7) };
  return pendingUpdate.tag;
}

async function applyUpdate(tag) {
  const update = pendingUpdate;
  if (!update || tag !== update.tag) throw new Error('Check for updates again.');
  if (recording || task || deletingSession) throw new Error('Finish your current work before updating.');
  const response = await net.fetch(update.url, { signal: AbortSignal.timeout(25000) });
  if (!response.ok) throw new Error('Could not download the macOS installer.');
  const data = Buffer.from(await response.arrayBuffer());
  if (createHash('sha256').update(data).digest('hex') !== update.digest) throw new Error('The installer did not pass verification.');
  if (recording || task || deletingSession) throw new Error('Finish your current work before updating.');
  const dir = path.join(outputDir, '.work');
  fs.mkdirSync(dir, { recursive: true });
  const script = path.join(dir, 'update-' + tag + '.command');
  await writeFile(script, data, { mode: 0o700 });
  const log = fs.openSync(path.join(dir, 'update.log'), 'a');
  try {
    await new Promise((resolve, reject) => {
      const child = spawn('/bin/bash', [script, outputDir, tag, String(process.pid)], {
        cwd: outputDir, detached: true, stdio: ['ignore', log, log]
      });
      child.once('error', reject);
      child.once('spawn', () => { child.unref(); resolve(); });
    });
  } finally { fs.closeSync(log); }
  app.quit();
}

async function save(file, value) {
  const target = path.join(dataDir, file);
  const temp = target + '.' + randomUUID() + '.tmp';
  try { await writeFile(temp, JSON.stringify(value, null, 2), { mode: 0o600 }); await rename(temp, target); }
  finally { await rm(temp, { force: true }); }
}

function sessionsState() {
  return { activeId: sessionBook.activeId, sessions: sessionBook.sessions.map(({ id, name }) => ({ id, name })) };
}

function updateSessions(update) {
  const operation = savingSessions.then(async () => {
    const next = update(sessionBook);
    if (!sessionsSaved || next !== sessionBook) {
      await save('question-sessions.json', next);
      sessionsSaved = true;
      sessionBook = next;
    }
    return sessionsState();
  });
  savingSessions = operation.catch(() => {});
  return operation;
}

function send(window, message) { if (window && !window.isDestroyed()) window.webContents.send('ui', message); }
function display() { return screen.getDisplayNearestPoint(screen.getCursorScreenPoint()); }
function status() {
  const route = models.routes().main;
  const text = recording ? 'Listening' : task ? 'Preparing an answer' : route ? 'Ready · ' + models.label(route) : 'Choose an answer model';
  send(workspace, { type: 'status', text, listening: Boolean(recording), busy: Boolean(task) });
  tray?.setTitle(recording ? '●' : task ? '…' : lastError ? '!' : '');
  tray?.setToolTip('Rishi · ' + (lastError || text));
}
function state() {
  return { settings, modelSettings: models.view(), transcript: currentTranscript, palette, answers, installedVersion, ...sessionsState(), notes: notes.map(({ id, name }) => ({ id, name })),
    listening: Boolean(recording), busy: Boolean(task) };
}
function makeWindow(mode, options) {
  const window = new BrowserWindow({ show: false, backgroundColor: palette[settings.theme]?.Paper || palette.dark.Paper,
    backgroundMaterial: 'none', webPreferences: { preload: path.join(__dirname, 'preload.cjs'), sandbox: true,
      contextIsolation: true, nodeIntegration: false, backgroundThrottling: mode !== 'main' }, ...options });
  window.setContentProtection(true);
  window.webContents.setWindowOpenHandler(() => ({ action: 'deny' }));
  window.webContents.on('will-navigate', event => event.preventDefault());
  window.on('close', event => { if (!quitting) { event.preventDefault(); window.hide(); } });
  return window;
}
function loadWindow(window, mode) { return window.loadURL('margin://app/index.html?' + mode); }
function showWorkspace(history = false) {
  workspace.show();
  workspace.focus();
  if (lastError) send(workspace, { type: 'error', text: lastError });
  if (history) send(workspace, { type: 'navigate', page: 'answers' });
}
function showListener() {
  if (!settings.overlays) return;
  const area = display().workArea;
  const width = Math.min(552, area.width - 12), height = 119;
  listener.setBounds({ x: Math.round(area.x + (area.width - width) / 2), y: area.y + area.height - height - 3, width, height });
  send(listener, { type: 'wave', time: 0, level: 0 });
  listener.showInactive();
  if (recording?.engine === 'Sherpa') {
    const transcriptWidth = width - 30, transcriptHeight = 87;
    const capsuleTop = area.y + area.height - height - 3 + 20;
    transcript.setBounds({ x: Math.round(area.x + (area.width - transcriptWidth) / 2),
      y: capsuleTop - 8 - transcriptHeight + 14, width: transcriptWidth, height: transcriptHeight });
    send(transcript, { type: 'transcript', words: recording.partial });
    transcript.showInactive();
  }
}
function hideListener() { listener.hide(); transcript.hide(); }
function closeComparisons() {
  for (const item of comparisonWindows) {
    item.window.removeAllListeners('close');
    item.window.destroy();
  }
  comparisonWindows = [];
  if (savedStickyBounds) { sticky.setBounds(savedStickyBounds); savedStickyBounds = null; }
}

let savedStickyBounds;
function layoutComparisons() {
  if (!settings.overlays || dismissed) return;
  const visible = comparisonWindows.filter(item => !item.hidden);
  if (!visible.length) {
    if (savedStickyBounds) { sticky.setBounds(savedStickyBounds); savedStickyBounds = null; }
    if (transcript.isVisible() && !recording) showSavedTranscript();
    return;
  }
  const area = display().workArea, gap = 10;
  savedStickyBounds ||= sticky.getBounds();
  const width = Math.min(savedStickyBounds.width, Math.floor((area.width - 36 - gap * visible.length) / (visible.length + 1)));
  const height = Math.min(savedStickyBounds.height, area.height - 32);
  const x = area.x + area.width - width - 24, y = area.y + area.height - height - 24;
  sticky.setBounds({ x, y, width, height });
  visible.forEach((item, index) => {
    item.window.setBounds({ x: x - (index + 1) * (width + gap), y, width, height });
    if (item.ready) item.window.showInactive();
  });
  if (transcript.isVisible() && !recording) showSavedTranscript();
}

function comparisons(routes) {
  if (!settings.overlays || dismissed) return;
  comparisonWindows = routes.map(route => {
    const window = makeWindow('sticky', { frame: false, width: 470, height: 390, minWidth: 145, minHeight: 215,
      alwaysOnTop: true, skipTaskbar: true, acceptFirstMouse: true });
    const item = { route, window, value: 'Preparing an answer…', pending: true };
    loadWindow(window, 'sticky').then(() => {
      if (window.isDestroyed()) return;
      item.ready = true;
      send(window, { type: 'answer', value: item.value, pending: item.pending, label: models.label(route) });
      layoutComparisons();
    }).catch(() => {});
    return item;
  });
  layoutComparisons();
}

function updateComparison(route, value, pending) {
  const item = comparisonWindows.find(item => item.route.id === route.id && item.route.model === route.model);
  if (!item || item.hidden) return;
  Object.assign(item, { value, pending });
  send(item.window, { type: 'answer', value, pending, label: models.label(route) });
}

function hideComparison(route) {
  const item = comparisonWindows.find(item => item.route.id === route.id && item.route.model === route.model);
  if (!item) return;
  item.hidden = true;
  item.window.hide();
  layoutComparisons();
}

function hideAnswers() {
  dismissed = true;
  sticky.hide();
  closeComparisons();
}

function showSticky(value, pending = false) {
  if (!settings.overlays || dismissed) return;
  send(sticky, { type: 'answer', value, pending });
  if (sticky.isVisible()) return;
  const area = display().workArea;
  const [width, height] = sticky.getSize();
  sticky.setPosition(Math.max(area.x, area.x + area.width - width - 24), Math.max(area.y, area.y + area.height - height - 24));
  sticky.showInactive();
}

function fail(error) {
  lastError = error.message;
  send(workspace, { type: 'error', text: lastError });
  if (settings.overlays) showSticky(lastError);
  status();
}
function toggle() {
  if (!rendererReady) return;
  workspace.webContents.executeJavaScript('window.marginToggleCapture()', true).catch(fail);
}

async function run(program, args, signal) {
  return new Promise((resolve, reject) => {
    const child = spawn(program, args, { cwd: work, signal, stdio: ['ignore', 'pipe', 'pipe'] });
    let output = '', error = '';
    child.stdout.setEncoding('utf8').on('data', chunk => { output += chunk; });
    child.stderr.setEncoding('utf8').on('data', chunk => { error = (error + chunk).slice(-4000); });
    child.on('error', reject);
    child.on('close', code => code === 0 ? resolve(output) : reject(new Error(error.trim().split('\n').at(-1) || 'The local tool exited with code ' + code)));
  });
}

const modelRoot = path.join(tools, 'sherpa', 'nemotron', 'sherpa-onnx-nemotron-speech-streaming-en-0.6b-560ms-int8-2026-04-25');
function startSherpa() {
  const worker = new Worker(path.join(__dirname, 'sherpa.cjs'), { workerData: modelRoot });
  const started = new Promise((resolve, reject) => {
    worker.on('error', reject);
    worker.on('message', message => {
      if (message.type === 'ready') resolve();
      if (message.type === 'error') reject(new Error(message.message));
    });
  });
  return { worker, started, error: null };
}

function wave(chunks) {
  const size = chunks.reduce((total, chunk) => total + chunk.length, 0);
  const buffer = Buffer.alloc(44 + size * 2);
  buffer.write('RIFF'); buffer.writeUInt32LE(buffer.length - 8, 4); buffer.write('WAVEfmt ', 8);
  buffer.writeUInt32LE(16, 16); buffer.writeUInt16LE(1, 20); buffer.writeUInt16LE(1, 22);
  buffer.writeUInt32LE(16000, 24); buffer.writeUInt32LE(32000, 28);
  buffer.writeUInt16LE(2, 32); buffer.writeUInt16LE(16, 34); buffer.write('data', 36); buffer.writeUInt32LE(size * 2, 40);
  let offset = 44;
  for (const chunk of chunks) for (const sample of chunk) {
    buffer.writeInt16LE(Math.round(Math.max(-1, Math.min(1, sample)) * 32767), offset);
    offset += 2;
  }
  return buffer;
}
async function finishSpeech(capture, folder, signal) {
  if (!capture.frames || capture.peak < 0.001) throw new Error('No audio was captured. Check the audio source and macOS recording permissions.');
  if (capture.sherpa) {
    await capture.sherpa.started;
    const { worker, error } = capture.sherpa;
    if (error) throw error;
    return new Promise((resolve, reject) => {
      const stop = () => reject(signal.reason);
      signal.addEventListener('abort', stop, { once: true });
      worker.once('error', reject);
      worker.on('message', message => {
        if (message.type === 'final') resolve(message.text);
        if (message.type === 'error') reject(new Error(message.message));
      });
      worker.postMessage({ type: 'stop' });
    }).finally(() => worker.terminate());
  }
  const model = path.join(tools, 'whisper', 'ggml-large-v3-turbo-q5_0.bin');
  try { await access(model); } catch { throw new Error('Open the Rishi installer to repair this copy and add Whisper.'); }
  const input = path.join(folder, 'speech.wav'), output = path.join(folder, 'speech');
  await writeFile(input, wave(capture.chunks));
  const bin = await executable('whisper-cli', [path.join(process.resourcesPath, 'app', 'voice', 'bin'), path.join(tools, 'bin')]);
  await run(bin, ['-m', model, '-f', input, '-l', 'en', '-nt', '-np', '-otxt', '-of', output], signal);
  return (await readFile(output + '.txt', 'utf8')).trim();
}

function stopTask() {
  hideListener();
  const previous = task;
  task = undefined;
  previous?.abort(new Error('Cancelled'));
  hideAnswers();
}

async function ask(source, prepare, { replace = '' } = {}) {
  if (task || recording || deletingSession) return;
  const controller = new AbortController();
  const signal = controller.signal;
  const timeout = setTimeout(() => controller.abort(new Error('The request timed out.')), 300000);
  task = controller;
  dismissed = false;
  lastError = '';
  let folder;
  const prefs = { ...settings };
  const currentSession = sessionBook.sessions.find(item => item.id === sessionBook.activeId);
  status();
  showSticky('Preparing an answer…', true);
  try {
    folder = await mkdtemp(path.join(work, 'request-'));
    const { question, image } = await prepare(folder, signal);
    signal.throwIfAborted();
    if (!question.trim() && !image) throw new Error('No clear speech was detected. Try capturing the question again.');
    if (source !== 'Typed' && !image) {
      currentTranscript = question;
      send(workspace, { type: 'saved-transcript', value: question });
      send(transcript, { type: 'saved-transcript', value: question });
      if (settings.overlays) showSavedTranscript();
    }
    const routes = models.routes();
    if (!routes.main) throw new Error('Test a model in AI providers, then select it under Answering models.');
    const previousId = replace && answers.find(item => item.question === replace && item.sessionId === currentSession.id)?.id;
    const priorQuestions = replace ? currentSession.questions?.filter(item => {
      const text = typeof item === 'string' ? item : item.text ?? item.question;
      return text !== replace;
    }) : currentSession.questions;
    const { questions, excerpts } = sessionContext({ ...currentSession, questions: priorQuestions }, question,
      previousId ? answers.filter(item => item.id !== previousId) : answers, prefs.includeAnswersInContext);
    await updateSessions(book => {
      signal.throwIfAborted();
      const next = replace ? { ...book, sessions: book.sessions.map(item => item.id !== currentSession.id ? item :
        { ...item, questions: (item.questions || []).filter(entry => (typeof entry === 'string' ? entry : entry.text ?? entry.question) !== replace) }) } : book;
      return rememberQuestion(next, currentSession.id, question);
    });
    signal.throwIfAborted();
    const compare = routes.multiple ? routes.fallbacks.filter(route => route.compare).slice(0, 3) : [];
    comparisons(compare);
    const inventory = /\b(?:what|which|list)\b.{0,60}\b(?:documents|files|notes|pdfs)\b.{0,50}\b(?:available|imported|right now|can|refer|access)\b/i.test(question);
    const allowVisuals = !image && [routes.main, ...routes.fallbacks].some(route => models.canUseImages(route));
    const context = inventory ? { excerpts: notes.map(note => note.name).join('\n'), visuals: [] } :
      documents.contextFor(notes, question, questions, allowVisuals);
    const request = image ? 'Read the attached screenshot and answer the visible questions. Say if an essential part is unreadable.'
      : source === 'Typed' ? question : 'Answer this question transcribed from speech. Flag unclear numbers or technical terms.\n' + question;
    const prompt = request + (!context.presentation && questions ? '\n\nEarlier questions:\n' + questions : '') +
      (!context.presentation && excerpts ? '\n\nEarlier answer excerpts:\n' + excerpts : '') +
      (context.excerpts ? '\n\n' + (inventory ? 'Available documents:\n' : 'Relevant document excerpts:\n') + context.excerpts : '') +
      (prefs.notesWithKnowledge && context.excerpts ? '\nUse these documents first. Label any background knowledge needed to fill a gap.' : '') +
      (prefs.search ? '\nKeep private documents and conversation out of web search queries.' : '');
    let rendered;
    const visuals = () => rendered ||= context.visuals.length ?
      documents.renderVisuals(context.visuals, library, folder, pdfReader, run, signal) : Promise.resolve([]);
    let mainRoute = routes.main;
    const results = new Map();
    function start(route, asComparison) {
      const key = routeKey(route.id, route.model);
      if (results.has(key)) return results.get(key);
      let updated = 0, partial = '';
      const update = value => {
        if (task !== controller || signal.aborted) return;
        partial = value;
        if (Date.now() - updated < 80) return;
        updated = Date.now();
        if (mainRoute.id === route.id && mainRoute.model === route.model) showSticky(value, true);
        else if (asComparison) updateComparison(route, value, true);
      };
      const operation = (async () => {
        const images = image ? [image] : models.canUseImages(route) ? await visuals() : [];
        const visualLabel = !image && images.length ? '\n\nAttached references:\n' + context.visuals.slice(0, images.length)
          .map(({ note, page }) => note.name + (page ? ', page ' + page : '')).join('\n') : '';
        const params = { cwd: folder, prompt: prompt + visualLabel, instructions, answerPrompt: prefs.answerPrompt,
          search: prefs.search, signal, update, images };
        try { return await models.run(route, params); }
        catch (error) {
          if (image || !images.length || signal.aborted || !/image|vision|multimodal|modality|media type/i.test(error.message) || limited(error)) throw error;
          return models.run(route, { ...params, prompt, images: [] });
        }
      })().then(result => {
        if (asComparison && task === controller) updateComparison(route, result.text, false);
        return { result, route };
      }, error => {
        if (asComparison && task === controller && !signal.aborted) updateComparison(route, error.message, false);
        return { error, route };
      });
      const entry = { operation, partial: () => partial };
      results.set(key, entry);
      return entry;
    }
    start(routes.main, false);
    for (const route of compare) start(route, true);
    let output;
    for (const route of [routes.main, ...routes.fallbacks]) {
      signal.throwIfAborted();
      mainRoute = route;
      hideComparison(route);
      const entry = start(route, false);
      if (entry.partial()) showSticky(entry.partial(), true);
      output = await entry.operation;
      if (!output.error || !limited(output.error)) break;
    }
    signal.throwIfAborted();
    if (output?.error) throw output.error;
    const item = { id: randomUUID(), created: new Date().toISOString(), source, question, body: output.result.text,
      provider: models.label(output.route), sessionId: currentSession.id };
    showSticky(item.body);
    const saveAnswer = savingAnswers.then(async () => {
      signal.throwIfAborted();
      const next = [item, ...answers.filter(answer => answer.id !== previousId)].slice(0, 250);
      await save('answers.json', next);
      answers = next;
      send(workspace, { type: 'history', answers });
    });
    savingAnswers = saveAnswer.catch(() => {});
    await saveAnswer;
    const secondary = await Promise.all(compare.map(route => start(route, true).operation));
    signal.throwIfAborted();
    const savedComparisons = secondary.filter(entry => entry.result && routeKey(entry.route.id, entry.route.model) !==
      routeKey(output.route.id, output.route.model)).map(entry => ({ body: entry.result.text, provider: models.label(entry.route) }));
    if (savedComparisons.length) {
      const append = savingAnswers.then(async () => {
        signal.throwIfAborted();
        if (!answers.some(answer => answer.id === item.id)) return;
        const next = answers.map(answer => answer.id === item.id ? { ...answer, comparisons: savedComparisons } : answer);
        await save('answers.json', next);
        answers = next;
        send(workspace, { type: 'history', answers });
      });
      savingAnswers = append.catch(() => {});
      await append;
    }
  } catch (error) {
    if (task === controller && signal.reason?.message !== 'Cancelled') fail(signal.aborted ? signal.reason : error);
  } finally {
    clearTimeout(timeout);
    if (task === controller) { task = undefined; status(); }
    if (!signal.aborted) controller.abort();
    if (folder) await rm(folder, { recursive: true, force: true }).catch(() => {});
  }
}

function showSavedTranscript() {
  if (!currentTranscript || !settings.overlays) return;
  const area = display().workArea, bounds = sticky.getBounds(), height = 106;
  transcript.setBounds({ x: bounds.x, y: Math.max(area.y, bounds.y - height - 5), width: bounds.width, height });
  send(transcript, { type: 'saved-transcript', value: currentTranscript });
  transcript.showInactive();
}

async function screenshot() {
  if (task || recording) return;
  const target = display();
  const reopen = workspace.isVisible();
  workspace.hide();
  hideListener();
  hideAnswers();
  try {
    await new Promise(resolve => setTimeout(resolve, 160));
    const width = Math.min(2400, target.size.width * target.scaleFactor);
    const sources = await desktopCapturer.getSources({ types: ['screen'],
      thumbnailSize: { width, height: Math.round(width * target.size.height / target.size.width) } });
    const source = sources.find(item => item.display_id === String(target.id));
    if (!source || source.thumbnail.isEmpty()) throw new Error('Could not read this screen. Allow Screen Recording for Rishi in System Settings.');
    if (reopen) showWorkspace();
    await ask('Screenshot', async folder => {
      const image = path.join(folder, 'screen.jpg');
      await writeFile(image, source.thumbnail.toJPEG(91));
      return { question: '', image };
    });
  } finally { if (reopen && !workspace.isVisible()) showWorkspace(); }
}

function mainOnly(event) { return event.sender === workspace.webContents && event.senderFrame === workspace.webContents.mainFrame; }
function localOnly(event) {
  return [workspace, listener, transcript, sticky, ...comparisonWindows.map(item => item.window)].some(window =>
    window && !window.isDestroyed() && window.webContents === event.sender && event.senderFrame === window.webContents.mainFrame);
}
function handle(name, fn, allowed = mainOnly) {
  ipcMain.handle(name, (event, ...args) => { if (!allowed(event)) throw new Error('Unavailable in this window.'); return fn(...args); });
}
function on(name, fn, allowed = mainOnly) {
  ipcMain.on(name, (event, ...args) => { if (allowed(event)) fn(event, ...args); });
}

app.whenReady().then(async () => {
  app.dock?.hide();
  protocol.handle('margin', request => {
    const url = new URL(request.url);
    const filename = path.resolve(__dirname, '.' + decodeURIComponent(url.pathname));
    if (url.hostname !== 'app' || !filename.startsWith(__dirname + path.sep) ||
        !/^(?:index\.html|ui\.(?:css|js)|model-settings\.js|audio-worklet\.js|shared\/answer-view\/)/.test(path.relative(__dirname, filename)))
      return new Response('', { status: 404 });
    return net.fetch(pathToFileURL(filename).href);
  });
  workspace = makeWindow('main', { width: 1100, height: 758, minWidth: 720, minHeight: 530,
    title: 'Rishi', titleBarStyle: 'hiddenInset', trafficLightPosition: { x: 16, y: 18 } });
  listener = makeWindow('listener', { frame: false, transparent: true, backgroundColor: '#00000000', hasShadow: false,
    width: 552, height: 119, resizable: false,
    alwaysOnTop: true, skipTaskbar: true, acceptFirstMouse: true });
  transcript = makeWindow('transcript', { frame: false, transparent: true, backgroundColor: '#00000000', hasShadow: false,
    width: 522, height: 87, resizable: false, acceptFirstMouse: true, alwaysOnTop: true, skipTaskbar: true });
  sticky = makeWindow('sticky', { frame: false, width: 470, height: 390, minWidth: 145, minHeight: 215,
    alwaysOnTop: true, skipTaskbar: true, acceptFirstMouse: true });
  const icon = nativeImage.createFromPath(path.join(__dirname, 'tray.png')).resize({ width: 18, height: 18 });
  tray = new Tray(icon);
  tray.setContextMenu(Menu.buildFromTemplate([
    { label: 'Open Rishi', click: () => showWorkspace() },
    { label: 'Start or stop listening', click: toggle },
    { label: 'Read screen', click: () => screenshot().catch(fail) },
    { label: 'Answers', click: () => showWorkspace(true) }, { type: 'separator' }, { role: 'quit' }
  ]));
  tray.on('click', () => showWorkspace());
  session.defaultSession.setPermissionRequestHandler((contents, permission, callback, details) => {
    const local = contents === workspace.webContents && details.requestingUrl?.startsWith('margin://app/');
    callback(Boolean(local && (permission === 'display-capture' && settings.audio !== 'microphone' ||
      permission === 'media' && details.mediaTypes?.every(type => type === 'audio'))));
  });
  session.defaultSession.setDisplayMediaRequestHandler(async (request, callback) => {
    if (request.frame !== workspace.webContents.mainFrame || !recording || recording.audio === 'microphone') return callback({});
    try {
      const sources = await desktopCapturer.getSources({ types: ['screen'], thumbnailSize: { width: 0, height: 0 } });
      const video = sources.find(item => item.display_id === String(recording.displayId));
      callback(video ? { video, audio: 'loopback' } : {});
    } catch { callback({}); }
  }, { useSystemPicker: true });
  handle('state', state, localOnly);
  handle('check-update', checkUpdate);
  handle('apply-update', applyUpdate);
  const storePreferences = async value => {
    const next = { ...settings };
    for (const [key, options] of Object.entries({ theme: ['dark', 'light'],
      audio: ['system', 'microphone', 'both'], engine: ['Whisper', 'Sherpa'] })) {
      if (options.includes(value[key])) next[key] = value[key];
    }
    for (const key of ['search', 'overlays', 'includeAnswersInContext', 'notesWithKnowledge'])
      if (typeof value[key] === 'boolean') next[key] = value[key];
    if (typeof value.answerPrompt === 'string') next.answerPrompt = value.answerPrompt.trim().slice(0, 6000);
    await save('settings.json', next);
    settings = next;
    if (!settings.overlays) { hideListener(); hideAnswers(); }
    for (const view of [workspace, listener, transcript, sticky, ...comparisonWindows.map(item => item.window)]) send(view, { type: 'preferences', settings });
    status();
    return settings;
  };
  handle('preferences', value => {
    const operation = savingPreferences.then(() => storePreferences(value));
    savingPreferences = operation.catch(() => {});
    return operation;
  });
  handle('models', (action, value) => models.edit(action, value));
  handle('import-note', async () => {
    const pick = await dialog.showOpenDialog(workspace, { properties: ['openFile', 'multiSelections'],
      filters: [{ name: 'Relevant documents', extensions: documents.documents }] });
    const operation = savingNotes.then(async () => {
      const failures = [], next = [...notes];
      for (const filename of pick.filePaths) {
        try {
          const note = await documents.importDocument(filename, library, run, pdfReader);
          next.push(note);
        } catch (error) { failures.push(path.basename(filename) + ' — ' + error.message); }
      }
      if (next.length !== notes.length) { await save('notes.json', next); notes = next; }
      return { notes: state().notes, failures };
    });
    savingNotes = operation.catch(() => {});
    return operation;
  });
  handle('remove-note', id => {
    const operation = savingNotes.then(async () => {
      const removed = notes.find(item => item.id === id);
      if (!removed) return state().notes;
      const next = notes.filter(item => item.id !== id);
      await save('notes.json', next);
      notes = next;
      if (/^[a-f0-9-]{36}\.(?:jpg|pdf)$/i.test(removed.stored || ''))
        await rm(path.join(library, removed.stored), { force: true }).catch(() => {});
      return state().notes;
    });
    savingNotes = operation.catch(() => {});
    return operation;
  });
  handle('edit-transcript', value => {
    if (typeof value !== 'string' || !value.trim() || !currentTranscript) return false;
    const previous = currentTranscript;
    const question = value.trim().slice(0, 30000);
    if (question === previous || recording) return false;
    stopTask();
    return ask('Edited transcript', async () => ({ question }), { replace: previous });
  }, event => mainOnly(event) || event.sender === transcript.webContents && event.senderFrame === transcript.webContents.mainFrame);
  handle('delete-session', async id => {
    if (task || recording || deletingSession) throw new Error('Finish the current question before deleting a session.');
    deletingSession = true;
    try {
      const selection = await updateSessions(book => deleteSession(book, id));
      answers = answers.filter(item => item.sessionId !== id);
      await save('answers.json', answers);
      send(workspace, { type: 'history', answers });
      return { ...selection, answers };
    } finally { deletingSession = false; }
  });
  handle('new-session', () => updateSessions(newSession));
  handle('select-session', id => updateSessions(book => {
    if (!book.sessions.some(item => item.id === id)) throw new Error('Choose an existing session.');
    return id === book.activeId ? book : { ...book, activeId: id };
  }));
  handle('ask', question => {
    if (typeof question === 'string' && question.trim()) return ask('Typed', async () => ({ question: question.trim().slice(0, 30000) }));
  });
  handle('screenshot', () => screenshot().catch(fail));
  handle('recording', async (phase, message) => {
    if (phase === 'start') {
      if (recording || deletingSession) return false;
      stopTask();
      hideListener();
      const capture = { audio: settings.audio, engine: settings.engine, displayId: display().id,
        chunks: [], frames: 0, peak: 0, started: Date.now(), partial: '' };
      recording = capture;
      lastError = '';
      status();
      if (capture.engine === 'Sherpa') {
        try {
          await access(path.join(modelRoot, 'encoder.int8.onnx')).catch(() => { throw new Error('Open the Rishi installer to repair this copy and add Nemotron.'); });
          capture.sherpa = startSherpa();
          capture.sherpa.worker.on('message', message => {
            if (message.type === 'partial') {
              capture.partial = message.text;
              if (recording === capture && transcript.isVisible()) send(transcript, { type: 'transcript', words: message.text });
            }
            if (message.type === 'error') capture.sherpa.error = new Error(message.message);
          });
          capture.sherpa.worker.on('error', error => { capture.sherpa.error = error; });
          capture.sherpa.started.catch(error => { capture.sherpa.error = error; });
        } catch (error) { capture.sherpa?.worker.terminate(); recording = undefined; status(); throw error; }
      }
      return { audio: capture.audio };
    }
    if (!recording) {
      if (phase === 'abort' && typeof message === 'string') fail(new Error(message.slice(0, 2000)));
      return false;
    }
    if (phase === 'ready') { recording.started = Date.now(); showListener(); return true; }
    const capture = recording;
    recording = undefined;
    hideListener();
    status();
    if (phase === 'abort') {
      capture.sherpa?.worker.terminate();
      if (typeof message === 'string') fail(new Error(message.slice(0, 2000)));
      return true;
    }
    if (phase === 'stop') {
      const source = capture.audio === 'microphone' ? 'Microphone' : capture.audio === 'both' ? 'System audio + mic' : 'System audio';
      try { await ask(source, async (folder, signal) => ({ question: await finishSpeech(capture, folder, signal) })); }
      finally { capture.sherpa?.worker.terminate(); }
    }
  });
  on('samples', (_event, samples) => {
    if (!recording || !ArrayBuffer.isView(samples) || samples.length > 3200 || !samples.length) return;
    let power = 0;
    for (const sample of samples) power += sample * sample;
    const level = Math.sqrt(power / samples.length);
    recording.peak = Math.max(recording.peak, level);
    recording.frames += samples.length;
    if (recording.sherpa) recording.sherpa.worker.postMessage({ type: 'audio', samples });
    else recording.chunks.push(samples);
    if (listener.isVisible()) send(listener, { type: 'wave', level, time: Date.now() - recording.started });
    if (recording.frames >= 16000 * 1200 && !recording.stopping) { recording.stopping = true; toggle(); }
  });
  on('toggle', toggle, localOnly);
  on('hide', event => {
    const window = BrowserWindow.fromWebContents(event.sender);
    if (window === sticky) { hideAnswers(); hideListener(); }
    else {
      const comparison = comparisonWindows.find(item => item.window === window);
      if (comparison) hideComparison(comparison.route);
      else window?.hide();
    }
  }, localOnly);
  on('open-history', () => showWorkspace(true), localOnly);
  on('open-answer', (_event, id) => { const entry = answers.find(item => item.id === id); if (entry) { closeComparisons(); hideListener(); dismissed = false; showSticky(entry.body); } });
  on('copy', (_event, text) => { if (typeof text === 'string') clipboard.writeText(text.slice(0, 500000)); }, localOnly);
  on('cancel', stopTask, localOnly);
  on('link', (_event, value) => {
    try { const url = new URL(value); if (['https:', 'http:'].includes(url.protocol)) shell.openExternal(url.href); }
    catch { /* Ignore non-web links. */ }
  }, localOnly);
  await Promise.all([loadWindow(workspace, 'main'), loadWindow(listener, 'listener'),
    loadWindow(transcript, 'transcript'), loadWindow(sticky, 'sticky')]);
  rendererReady = true;
  for (const [keys, action] of [['Alt+Space', toggle], ['Alt+Shift+Space', () => screenshot().catch(fail)],
    ['Control+Alt+Space', () => { hideAnswers(); hideListener(); }]]) {
    if (!globalShortcut.register(keys, action)) send(workspace, { type: 'error', text: 'Shortcut unavailable — ' + keys });
  }
  showWorkspace();
  status();
  models.checkConnections();
}).catch(error => {
  dialog.showErrorBox('Could not open Rishi', error.message);
  app.quit();
});
app.on('before-quit', () => { quitting = true; task?.abort(); models.stop(); recording?.sherpa?.worker.terminate(); globalShortcut.unregisterAll(); });
app.on('activate', () => { if (workspace) showWorkspace(); });
app.on('second-instance', () => { if (workspace) showWorkspace(); });
if (!app.requestSingleInstanceLock()) app.exit(0);
