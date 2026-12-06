const { readFile } = require('node:fs/promises');
const endpoints = {
  'OpenAI API': 'https://api.openai.com/v1/',
  'Claude API': 'https://api.anthropic.com/v1/',
  'Groq API': 'https://api.groq.com/openai/v1/'
};
const types = [...Object.keys(endpoints), 'OpenAI-compatible API', 'Anthropic-compatible API'];
const anthropic = type => type === 'Claude API' || type === 'Anthropic-compatible API';

function endpoint(type, value) {
  if (!types.includes(type)) throw new Error('Choose an API format.');
  const input = endpoints[type] || value?.trim();
  if (!input) throw new Error('Enter the API base URL, including its version path.');
  let url;
  try { url = new URL(input); } catch { throw new Error('Enter a valid API base URL.'); }
  if (url.username || url.password || url.search || url.hash ||
      (url.protocol !== 'https:' && !(url.protocol === 'http:' && ['localhost', '127.0.0.1', '[::1]'].includes(url.hostname))))
    throw new Error('Use an HTTPS API base URL, or HTTP on your own device. Put the key in the API key field.');
  return url.href.replace(/\/+$/, '') + '/';
}

async function request(account, key, route, payload, signal) {
  const headers = anthropic(account.type) ? { 'x-api-key': key, 'anthropic-version': '2023-06-01' }
    : { Authorization: 'Bearer ' + key };
  if (payload) headers['Content-Type'] = 'application/json';
  const response = await fetch(endpoint(account.type, account.url) + route, { headers, method: payload ? 'POST' : 'GET',
    redirect: 'error', body: payload ? JSON.stringify(payload) : undefined, signal });
  if (!response.ok) {
    const text = await response.text();
    let detail = '';
    try { detail = JSON.parse(text).error?.message || ''; } catch { /* Optional provider detail. */ }
    if (typeof detail !== 'string') detail = '';
    if (key) detail = detail.split(key).join('[hidden]');
    const error = new Error('HTTP ' + response.status + (detail ? ' · ' + detail.slice(0, 320) : ''));
    error.status = response.status;
    throw error;
  }
  return response;
}

async function models(account, key, signal) {
  const result = new Set(), cursors = new Set();
  let cursor = '';
  do {
    const page = await (await request(account, key, 'models' + (cursor ? '?after_id=' + encodeURIComponent(cursor) : ''), null, signal)).json();
    if (!Array.isArray(page.data)) throw new Error('The provider did not return a model list.');
    for (const item of page.data) if (typeof item.id === 'string' && item.id.length <= 240) result.add(item.id);
    cursor = page.has_more && typeof page.last_id === 'string' ? page.last_id : '';
    if (cursors.has(cursor)) break;
    cursors.add(cursor);
  } while (cursor);
  return Array.from(result).sort();
}

async function* events(response) {
  const decoder = new TextDecoder();
  let pending = '';
  for await (const chunk of response.body) {
    pending += decoder.decode(chunk, { stream: true });
    let end;
    while ((end = pending.indexOf('\n')) !== -1) {
      const line = pending.slice(0, end).trim();
      pending = pending.slice(end + 1);
      if (line.startsWith('data:') && line !== 'data: [DONE]') yield JSON.parse(line.slice(5));
    }
  }
  const final = (pending + decoder.decode()).trim();
  if (final.startsWith('data:') && final !== 'data: [DONE]') yield JSON.parse(final.slice(5));
}

function effortFor(account, model, effort) {
  if (!effort || effort === 'default') return {};
  if (anthropic(account.type)) return /opus-4-[5-9]|sonnet-4-[6-9]/i.test(model) ?
    { thinking: { type: 'adaptive' }, output_config: { effort } } : {};
  if (account.type === 'OpenAI API' && !/^(?:o[134]|gpt-[56])/i.test(model)) return {};
  if (account.type === 'Groq API' && !/gpt-oss|qwen/i.test(model)) return {};
  if (/generativelanguage\.googleapis\.com/i.test(account.url || '') && /gemini/.test(model))
    return { reasoning_effort: effort === 'minimal' ? 'low' : effort };
  if (account.responses) return { reasoning: { effort } };
  return { reasoning_effort: effort };
}

async function answer({ account, model, key, effort, instructions, prompt, images = [],
  search, signal, update = () => {}, probe = false }) {
  const start = performance.now();
  const claude = anthropic(account.type);
  const responses = !claude && Boolean(account.responses);
  const route = claude ? 'messages' : responses ? 'responses' : 'chat/completions';
  const content = [{ type: responses ? 'input_text' : 'text', text: prompt }];
  for (const filename of images) {
    const data = (await readFile(filename)).toString('base64');
    const url = 'data:image/jpeg;base64,' + data;
    if (claude) content.push({ type: 'image', source: { type: 'base64', media_type: 'image/jpeg', data } });
    else if (responses) content.push({ type: 'input_image', image_url: url, detail: probe ? 'low' : 'auto' });
    else content.push({ type: 'image_url', image_url: { url, ...(probe ? { detail: 'low' } : {}) } });
  }
  const messages = [{ role: 'user', content }];
  const body = claude ? { model, max_tokens: probe ? 96 : 4096, system: instructions || undefined, messages }
    : responses ? { model, instructions: instructions || undefined, input: messages, store: false, ...(probe ? { max_output_tokens: 96 } : {}) }
      : { model, messages: instructions ? [{ role: 'system', content: instructions }, ...messages] : messages };
  if (probe && !claude && !responses) body.max_tokens = 96;
  if (search && claude) body.tools = [{ type: 'web_search_20250305', name: 'web_search', max_uses: 3 }];
  if (search && responses) body.tools = [{ type: 'web_search' }];
  const reasoning = effortFor(account, model, effort);
  let response;
  try { response = await request(account, key, route, { ...body, ...reasoning, stream: true }, signal); }
  catch (error) {
    if (![400, 422].includes(error.status)) throw error;
    if (Object.keys(reasoning).length && /effort|reasoning|thinking|output_config|unknown|unsupported/i.test(error.message))
      response = await request(account, key, route, { ...body, stream: true }, signal);
    else if (body.max_tokens && !claude && /max_tokens|completion_tokens/i.test(error.message)) {
      const { max_tokens, ...rest } = body;
      response = await request(account, key, route, { ...rest, ...reasoning, stream: true, max_completion_tokens: max_tokens }, signal);
    } else if (/stream/i.test(error.message)) response = await request(account, key, route, { ...body, ...reasoning }, signal);
    else throw error;
  }

  let text = '', first, last, outputTokens;
  const add = delta => {
    if (!delta) return;
    text += delta;
    if (delta.trim()) {
      last = performance.now() - start;
      first ??= last;
    }
    update(text);
  };
  const getText = data => claude ? data.content?.filter(block => block.type === 'text').map(block => block.text).join('\n\n')
    : responses ? data.output_text || data.output?.flatMap(item => item.content || []).filter(block => block.type === 'output_text').map(block => block.text).join('\n\n')
      : data.choices?.[0]?.message?.content;
  if (response.headers.get('content-type')?.includes('text/event-stream')) {
    for await (const data of events(response)) {
      if (data.error || data.type === 'response.failed') throw new Error('The provider stopped before completing the response.');
      if (data.type === 'response.output_text.delta') add(data.delta);
      else if (data.type === 'content_block_delta' && data.delta?.type === 'text_delta') add(data.delta.text);
      else if (!claude && !responses && typeof data.choices?.[0]?.delta?.content === 'string') add(data.choices[0].delta.content);
      if (!text && data.type === 'response.completed') text = getText(data.response) || '';
      const usage = data.response?.usage || data.usage;
      outputTokens = usage?.output_tokens ?? usage?.completion_tokens ?? outputTokens;
    }
  } else {
    const data = await response.json();
    text = getText(data) || '';
    outputTokens = data.usage?.output_tokens ?? data.usage?.completion_tokens;
  }
  if (typeof text !== 'string' || !text.trim()) throw new Error('The API returned no answer text.');
  return { text: text.trim(), first, total: performance.now() - start, rate: last - first > 50 ? text.length * 1000 / (last - first) : undefined, outputTokens };
}

module.exports = { types, endpoints, endpoint, models, answer };
