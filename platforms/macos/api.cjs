function isApi(provider) { return provider === 'OpenAI API' || provider === 'Claude API'; }
const isClaude = provider => provider === 'Claude API';

async function request(provider, key, route, payload, signal) {
  const claude = isClaude(provider);
  const root = claude ? 'https://api.anthropic.com/v1/' : 'https://api.openai.com/v1/';
  const headers = claude ? { 'x-api-key': key, 'anthropic-version': '2023-06-01' } : { Authorization: 'Bearer ' + key };
  if (payload) headers['Content-Type'] = 'application/json';
  const response = await fetch(root + route, { headers, method: payload ? 'POST' : 'GET', redirect: 'error',
    body: payload ? JSON.stringify(payload) : undefined, signal });
  if (!response.ok) throw new Error(provider + ' returned HTTP ' + response.status + '. Check the key, model access, and billing.');
  return response.json();
}

async function models(provider, key, signal) {
  const result = new Set();
  let cursor = '';
  do {
    const page = await request(provider, key, 'models' + (cursor ? '?after_id=' + encodeURIComponent(cursor) : ''), null, signal);
    for (const { id } of page.data) {
      if (isClaude(provider) || /^(?:gpt-|chatgpt-|ft:gpt-|o\d)/.test(id) &&
          !/(audio|realtime|transcribe|tts|image|moderation|instruct)/.test(id)) result.add(id);
    }
    const next = page.has_more ? page.last_id : '';
    if (next === cursor) break;
    cursor = next;
  } while (cursor);
  return [...result].sort().reverse();
}

async function answer({ settings, key, instructions, prompt, image, signal }) {
  const { readFile } = require('node:fs/promises');
  const claude = isClaude(settings.provider);
  const model = claude ? settings.claudeApiModel : settings.openAiApiModel;
  if (!model) throw new Error('Choose an API model in Settings.');
  const style = [instructions, settings.answerPrompt.trim()].filter(Boolean).join('\n\n');
  const content = [{ type: claude ? 'text' : 'input_text', text: prompt }];
  if (image) {
    const data = (await readFile(image)).toString('base64');
    content.push(claude ? { type: 'image', source: { type: 'base64', media_type: 'image/jpeg', data } }
      : { type: 'input_image', image_url: 'data:image/jpeg;base64,' + data });
  }
  const messages = [{ role: 'user', content }];
  const body = claude ? { model, max_tokens: 4096, system: style, messages }
    : { model, instructions: style, input: messages, store: false };
  if (settings.search) body.tools = claude ? [{ type: 'web_search_20250305', name: 'web_search', max_uses: 3 }] : [{ type: 'web_search' }];
  const response = await request(settings.provider, key, claude ? 'messages' : 'responses', body, signal);
  const text = (claude ? response.content : response.output.flatMap(item => item.content || []))
    .map(block => block.text).filter(Boolean).join('\n\n');
  if (!text) throw new Error('The API returned no answer text.');
  return text;
}

module.exports = { isApi, models, answer };
