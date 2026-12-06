const { spawn } = require('node:child_process');
const { createInterface } = require('node:readline');
const { access, mkdir, readFile } = require('node:fs/promises');
const { constants } = require('node:fs');
const path = require('node:path');
const os = require('node:os');

const cliDirs = [...(process.env.PATH || '').split(path.delimiter).filter(Boolean), '/opt/homebrew/bin',
  '/usr/local/bin', path.join(os.homedir(), '.local/bin'), '/usr/bin', '/bin'];
const catalog = {
  Codex: ['gpt-6.2-sol', 'gpt-6.2-astra', 'gpt-6.1-sol', 'gpt-6.1-terra', 'gpt-6-sol', 'gpt-6-astra', 'gpt-6-luna', 'gpt-5.6-luna', 'gpt-5.6-terra', 'gpt-5.6-sol'],
  Claude: ['haiku', 'sonnet', 'opus']
};

async function connection(provider, tools, cwd) {
  const codex = provider === 'Codex';
  const dirs = [path.join(tools, 'bin'), ...cliDirs];
  const binary = codex ? 'codex' : 'claude';
  let file;
  // Codex is installed for Rishi during setup. Its account is isolated from desktop Codex.
  for (const directory of codex ? dirs.slice(0, 1) : dirs) {
    const candidate = path.join(directory, binary);
    try { await access(candidate, constants.X_OK); file = candidate; break; }
    catch { /* Try the next CLI location. */ }
  }
  if (!file) throw new Error('Could not find ' + binary + '. Run the Rishi installer to set up the CLI.');
  const env = { ...process.env, PATH: dirs.join(path.delimiter) };
  if (codex) {
    env.CODEX_HOME = path.join(path.dirname(cwd), 'codex-cli');
    delete env.CODEX_API_KEY;
    delete env.OPENAI_API_KEY;
    await mkdir(env.CODEX_HOME, { mode: 0o700, recursive: true });
  }
  return { file, env };
}

async function command(provider, args, tools, cwd, signal) {
  const { file, env } = await connection(provider, tools, cwd);
  return new Promise((resolve, reject) => {
    const child = spawn(file, args, { cwd, signal, env, stdio: ['ignore', 'pipe', 'pipe'] });
    let output = '';
    child.stdout.setEncoding('utf8').on('data', chunk => { output = (output + chunk).slice(-16000); });
    child.stderr.resume();
    child.once('error', reject);
    child.once('close', code => resolve({ code, output }));
  });
}

async function connected(provider, tools, cwd) {
  try {
    const result = await command(provider, provider === 'Codex' ? ['login', 'status'] : ['auth', 'status'], tools, cwd, AbortSignal.timeout(5000));
    if (provider === 'Codex') return result.code === 0;
    return result.code === 0 && JSON.parse(result.output).loggedIn === true;
  } catch { return false; }
}

async function signIn(provider, tools, cwd, done) {
  const { file, env } = await connection(provider, tools, cwd);
  const codex = provider === 'Codex';
  closeIdle();
  if (await connected(provider, tools, cwd)) {
    const loggedOut = await command(provider, codex ? ['logout'] : ['auth', 'logout'], tools, cwd, AbortSignal.timeout(12000));
    if (loggedOut.code !== 0) throw new Error('Could not disconnect the current CLI account.');
  }
  const child = spawn(file, codex ? ['login'] : ['auth', 'login'], { cwd, env, stdio: 'ignore' });
  return new Promise((resolve, reject) => {
    child.once('spawn', resolve);
    child.once('error', reject);
    child.once('close', code => done(code === 0));
  });
}

function processLines(file, args, env, cwd) {
  const child = spawn(file, args, { cwd, env, stdio: ['pipe', 'pipe', 'pipe'] });
  let error = '';
  child.stderr.setEncoding('utf8').on('data', chunk => { error = (error + chunk).slice(-4000); });
  child.on('error', problem => { error = problem.message; });
  child.stdin.on('error', problem => { if (problem.code !== 'EPIPE') error = problem.message; });
  const lines = createInterface({ input: child.stdout, crlfDelay: Infinity });
  const iterator = lines[Symbol.asyncIterator]();
  return {
    alive: () => child.exitCode === null && child.signalCode === null,
    send(message) { child.stdin.write(JSON.stringify(message) + '\n'); },
    end() { child.stdin.end(); },
    close() { lines.close(); if (child.exitCode === null && child.pid) child.kill(); },
    async next(signal) {
      signal.throwIfAborted();
      for (;;) {
        const { done, value } = await iterator.next();
        signal.throwIfAborted();
        if (done) throw new Error(error.trim().split('\n').at(-1) || 'The provider stopped before returning an answer.');
        try { return JSON.parse(value); } catch { /* Skip CLI banners. */ }
      }
    }
  };
}

let idle, timer, generation = 0;
function closeIdle() {
  generation++;
  clearTimeout(timer);
  idle?.io.close();
  idle = undefined;
}

async function read(io, signal, match) {
  for (;;) {
    const message = await io.next(signal);
    if (message.id != null && message.method) {
      io.send({ id: message.id, error: { code: -32601, message: 'This client only supports answering questions.' } });
    } else if (match(message)) return message;
  }
}

async function rpc(conn, method, params, signal) {
  const id = ++conn.id;
  conn.io.send({ id, method, params });
  const message = await read(conn.io, signal, item => item.id === id);
  if (message.error) throw new Error(message.error.message);
  return message.result;
}

async function useCodex(tools, work, search, signal, operation) {
  const { file, env } = await connection('Codex', tools, work);
  const lease = generation;
  clearTimeout(timer);
  let conn = idle;
  idle = undefined;
  if (conn && (conn.file !== file || conn.home !== env.CODEX_HOME || conn.search !== search || !conn.io.alive())) {
    conn.io.close();
    conn = undefined;
  }
  const fresh = !conn;
  if (fresh) {
    const args = ['app-server', '--listen', 'stdio://', '--disable', 'shell_tool', '--disable', 'plugins',
      '--disable', 'remote_plugin', '-c', 'web_search="' + (search ? 'live' : 'disabled') + '"',
      '-c', 'mcp_servers={}', '-c', 'project_doc_max_bytes=0'];
    conn = { io: processLines(file, args, env, work), file, home: env.CODEX_HOME, search, id: 0 };
  }
  const abort = () => conn.io.close();
  signal.addEventListener('abort', abort, { once: true });
  let reusable = false;
  try {
    signal.throwIfAborted();
    if (fresh) {
      await rpc(conn, 'initialize', { clientInfo: { name: 'rishi_study', title: 'Rishi', version: '2.1.0' },
        capabilities: { experimentalApi: true } }, signal);
      conn.io.send({ method: 'initialized' });
    }
    const result = await operation(conn);
    reusable = !signal.aborted && generation === lease && conn.io.alive();
    return result;
  } finally {
    signal.removeEventListener('abort', abort);
    if (!reusable) conn.io.close();
    else {
      clearTimeout(timer);
      idle?.io.close();
      idle = conn;
      timer = setTimeout(closeIdle, 120000);
      timer.unref();
    }
  }
}

async function models(provider, tools, work, signal) {
  if (provider !== 'Codex') return catalog[provider].map(id => ({ id, vision: true }));
  return useCodex(tools, work, false, signal, async conn => {
    const models = [];
    const seen = new Set();
    let cursor;
    do {
      const result = await rpc(conn, 'model/list', { limit: 100, ...(cursor ? { cursor } : {}) }, signal);
      for (const model of result.data || []) {
        const id = model.model || model.id;
        if (id && !model.hidden) models.push({ id, vision: model.inputModalities?.includes('image'),
          efforts: model.supportedReasoningEfforts?.map(item => item.reasoningEffort) });
      }
      cursor = result.nextCursor;
      if (seen.has(cursor)) break;
      seen.add(cursor);
    } while (cursor);
    return models;
  });
}

async function answer({ provider, model, effort, prompt, instructions, images = [], cwd, work, tools, signal, search, update = () => {} }) {
  const start = performance.now();
  let first, last, outputTokens;
  const sendText = value => {
    if (!value.trim()) return;
    last = performance.now() - start;
    first ??= last;
    update(value);
  };
  let text;
  if (provider === 'Claude') {
    const { file, env } = await connection(provider, tools, work);
    const args = ['--print', '--input-format', 'stream-json', '--output-format', 'stream-json', '--verbose',
      '--include-partial-messages', '--no-session-persistence', '--strict-mcp-config', '--setting-sources', '',
      '--disable-slash-commands', '--permission-mode', 'dontAsk', '--tools', search ? 'WebSearch,WebFetch' : ''];
    if (instructions) args.push('--system-prompt', instructions);
    if (model) args.push('--model', model);
    if (effort && effort !== 'default') args.push('--effort', effort === 'minimal' ? 'low' : effort);
    if (search) args.push('--allowedTools', 'WebSearch,WebFetch');
    const content = [{ type: 'text', text: prompt }];
    for (const image of images) content.push({ type: 'image', source: { type: 'base64', media_type: 'image/jpeg',
      data: (await readFile(image)).toString('base64') } });
    const io = processLines(file, args, env, cwd);
    const abort = () => io.close();
    signal.addEventListener('abort', abort, { once: true });
    try {
      io.send({ type: 'user', message: { role: 'user', content }, parent_tool_use_id: null, session_id: '' });
      io.end();
      let delta = '';
      for (;;) {
        const message = await io.next(signal);
        if (message.event?.delta?.type === 'text_delta') sendText(delta += message.event.delta.text);
        if (message.type === 'result') {
          if (message.is_error || !message.result?.trim()) throw new Error(message.result || message.errors?.join(' ') || 'Claude returned no answer.');
          text = message.result.trim();
          outputTokens = message.usage?.output_tokens;
          break;
        }
      }
    } finally { signal.removeEventListener('abort', abort); io.close(); }
  } else {
    text = await useCodex(tools, work, search, signal, async conn => {
      const thread = await rpc(conn, 'thread/start', { cwd, approvalPolicy: 'never', sandbox: 'read-only', ephemeral: true,
        baseInstructions: instructions || 'Answer directly.', developerInstructions: instructions || 'Answer directly.',
        ...(model ? { model } : {}) }, signal);
      const threadId = thread.thread.id;
      const input = [{ type: 'text', text: prompt, text_elements: [] }, ...images.map(image => ({ type: 'localImage', path: image }))];
      const id = ++conn.id;
      conn.io.send({ id, method: 'turn/start', params: { threadId, input, ...(effort && effort !== 'default' ? { effort } : {}) } });
      let body = '', final = '', delta = '', itemId;
      for (;;) {
        const message = await read(conn.io, signal, item => item.id === id || item.params?.threadId === threadId);
        if (message.id === id && message.error) throw new Error(message.error.message);
        const data = message.params;
        if (message.method === 'item/agentMessage/delta') {
          if (itemId !== data.itemId) { itemId = data.itemId; delta = ''; }
          sendText(delta += data.delta);
        }
        if (message.method === 'item/completed' && data?.item?.type === 'agentMessage') {
          body = data.item.text;
          if (data.item.phase === 'final_answer') final = body;
        }
        if (message.method === 'thread/tokenUsage/updated') outputTokens = data.tokenUsage?.last?.outputTokens;
        if (message.method === 'turn/completed') {
          if (data.turn.status !== 'completed') throw new Error(data.turn.error?.message || data.turn.status);
          return (final || body || delta).trim();
        }
      }
    });
  }
  if (!text) throw new Error('The CLI returned no answer.');
  return { text, first, total: performance.now() - start, rate: last - first > 50 ? text.length * 1000 / (last - first) : undefined, outputTokens };
}

module.exports = { answer, catalog, models, signIn, connected, closeIdle };
