const { spawn } = require('node:child_process');
const { createInterface } = require('node:readline');
const { access, readFile } = require('node:fs/promises');
const { constants } = require('node:fs');
const path = require('node:path');
const os = require('node:os');

const rootPath = process.env.PATH || '';
const cliDirs = [...rootPath.split(path.delimiter).filter(Boolean), '/opt/homebrew/bin',
  '/usr/local/bin', path.join(os.homedir(), '.local/bin'), '/usr/bin', '/bin'];

async function executable(name, dirs = cliDirs) {
  for (const directory of dirs) {
    const filename = path.join(directory, name);
    try { await access(filename, constants.X_OK); return filename; }
    catch { /* Try the next PATH entry. */ }
  }
  throw new Error(`Could not find ${name}. Add its executable to the Rishi tools folder or use an existing signed-in installation.`);
}

function processLines(file, args, cwd, signal) {
  const child = spawn(file, args, { cwd, signal, env: { ...process.env, PATH: cliDirs.join(path.delimiter) },
    stdio: ['pipe', 'pipe', 'pipe'] });
  let error = '';
  child.stderr.setEncoding('utf8').on('data', chunk => { error = (error + chunk).slice(-4000); });
  child.on('error', problem => { error = problem.message; });
  child.stdin.on('error', problem => { if (problem.code !== 'EPIPE') error = problem.message; });
  const lines = createInterface({ input: child.stdout });
  return {
    send(message) { child.stdin.write(JSON.stringify(message) + '\n'); },
    end() { child.stdin.end(); },
    close() { lines.close(); if (child.exitCode === null && child.pid) child.kill(); },
    async *messages() {
      for await (const line of lines) {
        try { yield JSON.parse(line); }
        catch { /* Discard provider banners. */ }
      }
      signal.throwIfAborted();
      throw new Error(error.trim().split('\n').at(-1) || 'The provider stopped before returning an answer.');
    }
  };
}

async function answer({ settings, prompt, instructions, image, cwd, tools, signal, update }) {
  const claude = settings.provider === 'Claude';
  const cli = await executable(claude ? 'claude' : 'codex', [path.join(tools, 'bin'), ...cliDirs]);
  const preferences = settings.answerPrompt.trim();
  const style = preferences ? instructions + '\n\nThe user set these preferences for how answers should be written:\n' + preferences : instructions;
  if (claude) {
    const args = ['--print', '--input-format', 'stream-json', '--output-format', 'stream-json', '--verbose',
      '--include-partial-messages', '--no-session-persistence', '--strict-mcp-config', '--setting-sources', '',
      '--disable-slash-commands', '--permission-mode', 'dontAsk', '--tools', settings.search ? 'WebSearch,WebFetch' : '',
      '--system-prompt', style];
    if (settings.claudeModel) args.push('--model', settings.claudeModel);
    if (settings.search) args.push('--allowedTools', 'WebSearch,WebFetch');
    const content = [{ type: 'text', text: prompt }];
    if (image) content.push({ type: 'image', source: { type: 'base64', media_type: 'image/jpeg',
      data: (await readFile(image)).toString('base64') } });
    const process = processLines(cli, args, cwd, signal);
    try {
      process.send({ type: 'user', message: { role: 'user', content }, parent_tool_use_id: null, session_id: '' });
      process.end();
      let delta = '';
      for await (const message of process.messages()) {
        const part = message.event?.delta;
        if (part?.type === 'text_delta') update(delta += part.text);
        if (message.type === 'result') {
          if (message.is_error || !message.result?.trim()) throw new Error(message.result || message.errors?.join(' ') || 'Claude returned no answer.');
          return message.result.trim();
        }
      }
    } finally { process.close(); }
    return;
  }

  const args = ['app-server', '--listen', 'stdio://', '--disable', 'shell_tool', '--disable', 'plugins',
    '--disable', 'remote_plugin', '-c', `web_search="${settings.search ? 'live' : 'disabled'}"`,
    '-c', 'mcp_servers={}', '-c', 'project_doc_max_bytes=0'];
  const process = processLines(cli, args, cwd, signal);
  try {
    process.send({ id: 1, method: 'initialize', params: { clientInfo: { name: 'rishi_study', title: 'Rishi', version: '1.0.0' },
      capabilities: { experimentalApi: true } } });
    let threadId, last = '', final = '', delta = '', itemId;
    for await (const message of process.messages()) {
      if (message.id != null) {
        if (message.method) {
          process.send({ id: message.id, error: { code: -32601, message: 'This client only supports answering questions.' } });
          continue;
        }
        if (message.error) throw new Error(message.error.message);
        if (message.id === 1) {
          process.send({ method: 'initialized' });
          process.send({ id: 2, method: 'thread/start', params: { cwd, approvalPolicy: 'never', sandbox: 'read-only',
            ephemeral: true, baseInstructions: instructions, developerInstructions: style,
            ...(settings.codexModel ? { model: settings.codexModel } : {}) } });
        }
        if (message.id === 2) {
          threadId = message.result.thread.id;
          const input = [{ type: 'text', text: prompt, text_elements: [] }];
          if (image) input.push({ type: 'localImage', path: image });
          process.send({ id: 3, method: 'turn/start', params: { threadId, input, effort: 'low' } });
        }
        continue;
      }
      const data = message.params;
      if (!threadId || data?.threadId !== threadId) continue;
      if (message.method === 'item/agentMessage/delta') {
        if (itemId !== data.itemId) { itemId = data.itemId; delta = ''; }
        update(delta += data.delta);
      }
      if (message.method === 'item/completed' && data.item?.type === 'agentMessage') {
        last = data.item.text;
        if (data.item.phase === 'final_answer') final = last;
      }
      if (message.method === 'turn/completed') {
        if (data.turn.status !== 'completed') throw new Error(data.turn.error?.message || data.turn.status);
        const body = (final || last).trim();
        if (!body) throw new Error('Codex returned no answer.');
        return body;
      }
    }
  } finally { process.close(); }
}

module.exports = { answer, executable };
