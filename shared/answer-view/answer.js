'use strict';

const markdown = window.markdownit({ html: false, linkify: true, breaks: false });
const displayPairs = [['$$', '$$'], ['\\[', '\\]']];
const inlinePairs = [...displayPairs, ['\\(', '\\)'], ['$', '$']];

function closingAt(text, marker, start) {
  for (let i = start; i < text.length; i += 1) {
    if (text.startsWith(marker, i)) {
      if (marker !== '$' || (!/\s/.test(text[i - 1] || '') && !/\d/.test(text[i + 1] || ''))) return i;
    }
    if (text[i] === '\\') i += 1;
  }
  return -1;
}

function mathInline(state, silent) {
  const source = state.src;
  const start = state.pos;
  const pair = inlinePairs.find(([open]) => source.startsWith(open, start));
  if (!pair) return false;
  const [open, close] = pair;
  const contentStart = start + open.length;
  if (open === '$' && /\s/.test(source[contentStart] || ' ')) return false;
  const end = closingAt(source, close, contentStart);
  if (end <= contentStart || end >= state.posMax || source.slice(contentStart, end).includes('\n')) return false;
  if (!silent) {
    const token = state.push('math_inline', '', 0);
    token.content = source.slice(contentStart, end);
    token.meta = { display: displayPairs.includes(pair) };
  }
  state.pos = end + close.length;
  return true;
}

function mathBlock(state, startLine, endLine, silent) {
  if (state.sCount[startLine] - state.blkIndent >= 4) return false;
  const lineText = line => state.src.slice(state.bMarks[line] + state.tShift[line], state.eMarks[line]);
  const opening = lineText(startLine);
  const pair = displayPairs.find(([open]) => opening.startsWith(open));
  if (!pair) return false;
  const [open, close] = pair;
  let text = opening.slice(open.length);
  for (let line = startLine; line < endLine; line += 1) {
    if (line !== startLine) text = lineText(line);
    const end = closingAt(text, close, 0);
    if (end < 0) continue;
    if (text.slice(end + close.length).trim() !== '') return false;
    if (!silent) {
      const first = opening.slice(open.length);
      const body = line === startLine ? text.slice(0, end)
        : [first, ...Array.from({ length: line - startLine - 1 }, (_, n) => lineText(startLine + n + 1)), text.slice(0, end)].join('\n');
      const token = state.push('math_block', '', 0);
      token.content = body;
      token.block = true;
      state.line = line + 1;
    }
    return true;
  }
  return false;
}

function renderMath(token, display, block) {
  const markup = katex.renderToString(token.content.trim(), { displayMode: display, throwOnError: false, trust: false,
    strict: 'ignore', maxExpand: 500, maxSize: 20, errorColor: '#ffbda8' });
  return block ? `<div class="math-display">${markup}</div>\n` : `<span class="math-inline">${markup}</span>`;
}

markdown.inline.ruler.before('escape', 'math_inline', mathInline);
markdown.block.ruler.before('paragraph', 'math_block', mathBlock, { alt: ['paragraph', 'blockquote', 'list'] });
markdown.renderer.rules.math_inline = (tokens, index) => renderMath(tokens[index], tokens[index].meta.display);
markdown.renderer.rules.math_block = (tokens, index) => renderMath(tokens[index], true, true);
markdown.renderer.rules.table_open = () => '<div class="table-scroll" tabindex="0" role="region" aria-label="Answer table"><table>\n';
markdown.renderer.rules.table_close = () => '</table></div>\n';
markdown.renderer.rules.image = (tokens, index) => markdown.utils.escapeHtml(tokens[index].content);
const renderFence = markdown.renderer.rules.fence;
markdown.renderer.rules.fence = (tokens, index, options, env, renderer) => {
  const lines = tokens[index].content.trim().split('\n');
  const firstRow = lines[0].trimStart().startsWith('|') ? 0 : 1;
  if (lines.length - firstRow >= 2 && lines.slice(firstRow).every(line => /^\s*\|.*\|\s*$/.test(line))) {
    const table = markdown.parse(lines.slice(firstRow).join('\n'), env);
    if (table.some(token => token.type === 'table_open')) {
      const title = firstRow ? `<p>${markdown.utils.escapeHtml(lines[0])}</p>\n` : '';
      return title + renderer.render(table, options, env);
    }
  }
  return renderFence(tokens, index, options, env, renderer);
};

const answer = document.querySelector('#answer');
window.marginRenderAnswer = (target, text) => {
  try { target.innerHTML = markdown.render(text); }
  catch { target.textContent = text; }
};
const bridge = window.chrome && window.chrome.webview;
if (bridge && answer) {
  bridge.addEventListener('message', event => {
    const { markdown: text, theme } = event.data || {};
    if (typeof text !== 'string') return;
    const top = document.documentElement.scrollTop;
    document.documentElement.dataset.theme = theme === 'light' ? 'light' : 'dark';
    window.marginRenderAnswer(answer, text);
    document.documentElement.scrollTop = top;
  });
  document.addEventListener('click', event => {
    const link = event.target.closest('a[href]');
    if (!link) return;
    event.preventDefault();
    if (event.isTrusted && /^https?:\/\//i.test(link.getAttribute('href'))) bridge.postMessage('link:' + link.href);
  });
  bridge.postMessage('ready');
}
