const { copyFile, readFile, mkdir, rm, stat } = require('node:fs/promises');
const path = require('node:path');
const { randomUUID } = require('node:crypto');

const pictures = new Set(['.png', '.jpeg', '.jpg', '.bmp', '.tiff', '.tif']);
const documents = ['pdf', 'docx', 'doc', 'pptx', 'md', 'txt', 'csv', 'tsv', ...Array.from(pictures, item => item.slice(1))];
const ignored = new Set('what which where when would could should does from this these those with they have there their about explain show tell please using image diagram screenshot page picture document notes answer figure visual'.split(' '));
const terms = text => new Set((text.toLowerCase().match(/[\p{L}\p{N}]{3,}/gu) || []).filter(word => !ignored.has(word) && /\p{L}/u.test(word)));
const wantsImage = /\b(diagrams?|pictures?|images?|photos?|charts?|graphs?|figures?|visuals?|scanned|illustrations?|pages?)\b/i;

async function importDocument(filename, library, run, reader) {
  if ((await stat(filename)).size > 25 * 1024 * 1024) throw new Error('File is larger than 25 MB.');
  const ext = path.extname(filename).toLowerCase();
  const id = randomUUID(), name = path.basename(filename), signal = AbortSignal.timeout(40000);
  await mkdir(library, { recursive: true, mode: 0o700 });
  let text = '', pages, stored;
  try {
    if (ext === '.docx' || ext === '.doc') text = await run('/usr/bin/textutil', ['-convert', 'txt', '-stdout', filename], signal);
    else if (ext === '.pdf') {
      const parsed = JSON.parse(await run(reader, ['--index', filename], signal));
      if (!Array.isArray(parsed) || !parsed.length) throw new Error('No pages were found.');
      let remaining = 700000;
      pages = parsed.map(page => {
        const clipped = typeof page === 'string' ? page.slice(0, remaining).trim() : '';
        remaining = Math.max(0, remaining - clipped.length);
        return clipped;
      });
      stored = id + '.pdf';
      await copyFile(filename, path.join(library, stored));
    } else if (pictures.has(ext)) {
      stored = id + '.jpg';
      text = await run(reader, ['--image', filename, path.join(library, stored)], signal);
    } else if (ext === '.pptx') {
      const xml = await run('/usr/bin/unzip', ['-p', filename, 'ppt/slides/slide*.xml'], signal);
      text = [...xml.matchAll(/<a:t>([^<]*)<\/a:t>/g)].map(match => match[1]
        .replace(/&(?:amp|lt|gt|quot|apos);/g, entity => ({ '&amp;': '&', '&lt;': '<', '&gt;': '>', '&quot;': '"', '&apos;': "'" })[entity])).join('\n');
    } else if (documents.includes(ext.slice(1))) text = await readFile(filename, 'utf8');
    else throw new Error('This file type is unavailable.');
    if (!pages && !stored && !text.trim()) throw new Error('No readable text was found.');
    return { id, name, text: text.trim().slice(0, 240000), ...(pages ? { pages } : {}), ...(stored ? { stored } : {}) };
  } catch (error) {
    if (stored) await rm(path.join(library, stored), { force: true }).catch(() => {});
    throw error;
  }
}

function referenceLocation(note, page, offset) {
  const headings = [];
  const extract = (text, end) => {
    for (const found of text.slice(0, end).matchAll(/^[ \t]*(?:(#{1,6})[ \t]+([^\r\n]{1,100})|(module|unit|chapter|lecture|section|topic|subtopic)[ \t]*(?:[:–—-][ \t]*|[ \t]+(?:[0-9]+(?:\.[0-9]+)*|[ivxlcdm]+)\b)[^\r\n]{0,90})\r?$/gim)) {
      const section = found[3]?.toLowerCase();
      const level = found[1] ? found[1].length - 1 : section === 'subtopic' ? 2 : section === 'section' || section === 'topic' ? 1 : 0;
      headings[level] = found[2]?.trim() || found[0].trim();
      headings.length = level + 1;
    }
  };
  if (page) {
    for (let n = 0; n < page - 1; n++) extract(note.pages[n], note.pages[n].length);
    extract(note.pages[page - 1], offset);
  } else extract(note.text || '', offset);
  const trail = headings.filter(Boolean).slice(0, 3).join(' › ');
  return (page ? ' · page ' + page : '') + (trail ? ' · ' + trail : '');
}

function contextFor(notes, question, previous, allowVisuals) {
  const wanted = terms(question), history = terms(previous);
  const lower = question.toLowerCase();
  const pagesRequested = Array.from(lower.matchAll(/\bpage\s+(\d+)\b/g), match => Number(match[1]));
  const named = note => {
    const base = path.basename(note.name, path.extname(note.name)).toLowerCase();
    return lower.includes(note.name.toLowerCase()) || (base.length > 3 && lower.includes(base));
  };
  const score = (source, from = wanted) => {
    const set = terms(source);
    return Array.from(from).reduce((sum, token) => sum + Number(set.has(token)), 0);
  };
  const pdfCount = pagesRequested.length ? notes.filter(item => item.pages).length : 0;
  const entries = notes.flatMap(note => {
    const direct = named(note);
    const titleScore = score(path.basename(note.name, path.extname(note.name)));
    const pages = Array.isArray(note.pages) ? note.pages.map((text, i) => ({ text, page: i + 1 })) :
      [{ text: note.text || '', page: 0 }];
    const chunks = pages.flatMap(({ text, page }) => {
      const parts = [];
      for (let offset = 0; ; offset += 1300) {
        parts.push({ text: text.slice(offset, offset + 1500), page, offset, pageLength: text.length });
        if (offset + 1500 >= text.length) break;
      }
      return parts;
    });
    return chunks.map(({ text, page, offset, pageLength }) => {
      const explicitPage = pagesRequested.includes(page) && (direct || pdfCount === 1);
      const relevance = score(text);
      return { note, text, page, offset, pageLength, direct, explicitPage, titleScore, relevance,
        rank: (explicitPage ? 100 : 0) + (direct ? 30 : 0) + titleScore * 3 + relevance * 4 + Math.min(3, score(text, history)) };
    });
  }).sort((a, b) => b.rank - a.rank);
  const textEntries = entries.filter(item => item.rank > 0 && item.text);
  const bestByDocument = new Map();
  for (const entry of textEntries) if (!bestByDocument.has(entry.note.id)) bestByDocument.set(entry.note.id, entry);
  const selected = [];
  let used = 0;
  for (const item of new Set([...bestByDocument.values(), ...textEntries])) {
    const excerpt = '[' + item.note.name + referenceLocation(item.note, item.page, item.offset) + ']\n' + item.text;
    const size = excerpt.length + (selected.length ? 2 : 0);
    if (used + size > 6500) continue;
    selected.push(excerpt);
    used += size;
    if (selected.length === 4) break;
  }
  const excerpts = selected.join('\n\n');
  if (!allowVisuals) return { excerpts, visuals: [] };
  const explicit = wantsImage.test(question);
  const compare = /\b(compare|both|side.by.side)\b/i.test(question);
  const textMatch = textEntries.some(item => item.relevance > 0 && item.text.length > 60);
  const seen = new Set();
  const visuals = entries.filter(item => {
    if (!item.note.stored || (!item.page && !item.note.stored.endsWith('.jpg'))) return false;
    if (item.explicitPage) return true;
    if (item.page && pagesRequested.length) return false;
    const topical = item.relevance > 0 || item.titleScore > 0 || item.direct;
    if (!topical) return false;
    if (explicit) return item.direct || item.relevance > 0 || item.titleScore > 0;
    return !textMatch && (!item.page || item.pageLength < 100) && (item.direct || item.titleScore > 0);
  }).filter(item => {
    const key = item.note.id + ':' + item.page;
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  }).slice(0, compare ? 2 : 1);
  return { excerpts, visuals };
}

async function renderVisuals(items, library, folder, reader, run, signal) {
  const images = [];
  for (const { note, page } of items) {
    if (!new RegExp('^' + note.id + '\\.(pdf|jpg)$', 'i').test(note.stored) || !/^[a-f0-9-]{36}$/i.test(note.id)) continue;
    const source = path.join(library, note.stored);
    if (!page) images.push(source);
    else {
      const output = path.join(folder, note.id + '-' + page + '.jpg');
      try {
        await run(reader, ['--render', source, String(page), output], AbortSignal.any([signal, AbortSignal.timeout(9000)]));
        images.push(output);
      } catch { signal.throwIfAborted(); }
    }
  }
  return images;
}

module.exports = { documents, importDocument, contextFor, renderVisuals };
