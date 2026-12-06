const { copyFile, readFile, mkdir, rm, stat } = require('node:fs/promises');
const path = require('node:path');
const { randomUUID } = require('node:crypto');

const pictures = new Set(['.png', '.jpeg', '.jpg', '.bmp', '.tiff', '.tif']);
const documents = ['pdf', 'docx', 'doc', 'pptx', 'md', 'txt', 'csv', 'tsv', ...Array.from(pictures, item => item.slice(1))];
const ignored = new Set('what which where when would could should does from this these those with they have there their about explain show tell please using image diagram screenshot page picture document notes answer figure visual'.split(' '));
const terms = text => new Set((text.toLowerCase().match(/[\p{L}\p{N}]{3,}/gu) || []).filter(word => !ignored.has(word) && /\p{L}/u.test(word)));
const wantsImage = /\b(diagrams?|pictures?|images?|photos?|charts?|graphs?|figures?|visuals?|scanned|illustrations?|pages?|boards?|frames?)\b/i;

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
      const entries = (await run('/usr/bin/unzip', ['-Z1', filename], signal)).split(/\r?\n/)
        .filter(item => /^ppt\/slides\/slide\d+\.xml$/.test(item))
        .sort((a, b) => +a.match(/\d+/)[0] - +b.match(/\d+/)[0]);
      if (!entries.length) throw new Error('No slides were found.');
      const xml = await run('/usr/bin/unzip', ['-p', filename, ...entries], signal);
      const paragraphs = value => [...value.matchAll(/<a:t>([^<]*)<\/a:t>/g)].map(match => match[1]
        .replace(/&(?:amp|lt|gt|quot|apos);/g, entity => ({ '&amp;': '&', '&lt;': '<', '&gt;': '>', '&quot;': '"', '&apos;': "'" })[entity])).join('\n');
      const slideXml = [...xml.matchAll(/<p:sld\b[\s\S]*?<\/p:sld>/g)];
      text = slideXml.length === entries.length ? slideXml.map((slide, i) => 'Slide ' + (i + 1) + '\n' + paragraphs(slide[0])).join('\n') : paragraphs(xml);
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

const lectureIndex = new WeakMap();
const lectureHeading = /^[ \t]*(?:\d+\.[ \t]+)?(Lecture[ \t]+\d+)[ \t]*[—–:-][ \t]*([^()\r\n]+(?:\r?\n[^\r\n()]{1,100})?)[ \t]*\(\d{1,2}:\d{2}(?::\d{2})?\)[ \t]*\r?$/gim;
const figureCaption = /\bfig(?:ure)?\.?[ \t]*\d+[ \t]*[·.:\-—–]/i;
const lectureAction = /\b(how|solv\w*|deriv\w*|methods?|steps?|boards?|frames?|work(?:ed|ing)?)\b/i;

function lectureTerms(value) {
  const result = terms(value);
  for (const word of ['solving', 'solve', 'reading', 'finding', 'calculating', 'deriving', 'method', 'methods']) result.delete(word);
  return result;
}

function indexLectures(note) {
  const sections = [];
  let section;
  function add(page, text) {
    if (section && text.trim()) section.passages.push({ page, text: text.trim() });
  }
  note.pages.forEach((text, index) => {
    let start = 0;
    for (const heading of text.matchAll(lectureHeading)) {
      add(index + 1, text.slice(start, heading.index));
      const title = heading[2].trim().replace(/\s+/g, ' ');
      section = { label: heading[1] + ' › ' + title, terms: lectureTerms(title), passages: [] };
      sections.push(section);
      start = heading.index + heading[0].length;
    }
    add(index + 1, text.slice(start));
  });
  return sections.filter(section => section.passages.length);
}

function focusedLecture(note, question, wanted, pagesRequested) {
  if (!note.pages || wanted.size < 2 || pagesRequested.length || /\b(compare|versus|vs)\b/i.test(question)) return;
  if (!lectureIndex.has(note)) lectureIndex.set(note, indexLectures(note));
  return lectureIndex.get(note).filter(section => section.terms.size > 1 && [...section.terms].every(word => wanted.has(word)))
    .sort((a, b) => b.terms.size - a.terms.size)[0];
}

function sectionExcerpt(section) {
  const paragraphs = [];
  let remaining = 3900;
  for (const { page, text } of section.passages) {
    const label = '[page ' + page + ']\n';
    remaining -= label.length + 2;
    if (remaining < 80) break;
    let clipped = text;
    if (text.length > remaining) {
      const boundary = text.lastIndexOf(' ', remaining - 1);
      clipped = text.slice(0, boundary > remaining - 100 ? boundary : remaining) + '…';
    }
    paragraphs.push(label + clipped);
    remaining -= clipped.length;
  }
  return paragraphs.join('\n\n');
}

const deckWords = /\b(slides?|presentation|deck|powerpoint)\b/i;
const deckOverview = /\b(script|slides|deck|list|outline|overview|summary|summari[sz]e|available|all|each|every)\b/i;
const slideRange = /\bslides?\s+(\d{1,5})(?:\s*(?:to|through|[-–])\s*(\d{1,5}))?\b|\b(first|last)\s+slide\b/i;
const deckBoilerplate = /\b(presentation|slides?|deck|powerpoint|prep\s*note|speaking|script|brief|available|write|show|list|there|pdf|docx|pptx)\b/gi;
const speakingScript = /^[ \t]*(?:[A-Z]\.\s*)?(?:[\w-]+[ \t]+){0,4}(?:talk|speaking script)[^\r\n]*\r?\n([\s\S]*?)(?=^[ \t]*[A-Z]\.[ \t]+|(?![\s\S]))/im;
const deckTerms = value => terms(value.replaceAll('_', ' ').replace(deckBoilerplate, ' '));
function clipDeckText(value, limit) {
  if (value.length <= limit) return value;
  if (limit === 0) return '';
  const at = value.lastIndexOf(' ', limit - 1);
  return value.slice(0, at > limit * .75 ? at : limit).trimEnd() + '…';
}

function presentationContext(notes, question, previous) {
  if (!deckWords.test(question)) return null;
  const range = question.match(slideRange);
  if (!range && !deckOverview.test(question)) return null;
  const current = deckTerms(question), prior = deckTerms(previous);
  const decks = notes.flatMap(note => {
    const extension = path.extname(note.name).toLowerCase(), name = path.basename(note.name, extension);
    const slides = extension === '.pdf' && note.pages && deckWords.test(name.replace(/[_-]/g, ' ')) ? note.pages :
      extension === '.pptx' ? (note.text || '').split(/^[ \t]*Slide[ \t]+\d+[ \t]*\r?$/im).slice(1) : [];
    if (!slides.length) return [];
    const words = deckTerms(name);
    return [{ note, slides, words, key: name.toLowerCase() + '|' + slides.length,
      direct: [...words].filter(word => current.has(word)).length, prior: [...words].filter(word => prior.has(word)).length }];
  }).sort((a, b) => b.direct - a.direct || b.prior - a.prior);
  const distinct = decks.filter((item, index) => decks.findIndex(deck => deck.key === item.key) === index);
  const [best, next] = distinct;
  if (!best) return null;
  if (next && best.direct === next.direct && best.prior === next.prior)
    return 'Multiple presentation decks match. Ask which deck to use: ' + distinct.slice(0, 5).map(item => item.note.name).join(', ') + '.';

  const count = best.slides.length;
  const first = range ? +(range[1] || (range[3]?.toLowerCase() === 'last' ? count : 1)) : 1;
  const last = range ? +(range[2] || first) : count;
  if (first < 1 || last > count || first > last)
    return best.note.name + ' has ' + count + ' slides. The requested slide or range is outside this deck.';

  const brief = /\b(brief|short|list|outline|script|available)\b/i.test(question);
  const perSlide = Math.min(first === last ? 3700 : brief ? 460 : 720, Math.floor(12000 / (last - first + 1)));
  const items = [
    '[' + best.note.name + ' · actual deck · ' + count + ' slides]',
    'The actual deck controls slide count, titles, order, and what appears on slides. Use matching speaking notes for spoken wording. If asked for the slide list, give every requested slide in order, even when the script groups adjacent slides.'
  ];
  for (let i = first; i <= last; i++) {
    const body = (best.slides[i - 1] || '').replace(/\s+/g, ' ').trim();
    items.push('Slide ' + i + ': ' + (body ? clipDeckText(body, perSlide) : '(no selectable text)'));
  }
  if (first < last && /\b(script|talk|speak\w*)\b/i.test(question)) {
    const prep = notes.filter(note => /\.(docx|md|txt)$/i.test(note.name)).flatMap(note => {
      const text = note.text || '', head = text.slice(0, 800);
      const overlap = [...deckTerms(head)].filter(word => best.words.has(word)).length;
      const talk = text.match(speakingScript)?.[1], declared = head.match(/\b(\d{1,5})\s+slides\b/i);
      return overlap && talk && slideRange.test(talk) && (!declared || +declared[1] === count) ?
        [{ note, talk, overlap, declared: Boolean(declared) }] : [];
    }).sort((a, b) => Number(b.declared) - Number(a.declared) || b.overlap - a.overlap)[0];
    if (prep) items.push('', '[' + prep.note.name + ' · brief speaking notes]', clipDeckText(prep.talk.trim(), 2600));
  }
  return items.join('\n');
}

function contextFor(notes, question, previous, allowVisuals) {
  const presentation = presentationContext(notes, question, previous);
  if (presentation !== null && (!allowVisuals || !wantsImage.test(question)))
    return { excerpts: presentation, visuals: [], presentation: true };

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
  const sectionTerms = lectureTerms(question);
  const entries = notes.flatMap(note => {
    const direct = named(note);
    const section = focusedLecture(note, question, sectionTerms, pagesRequested);
    if (section) {
      const first = section.passages[0].page;
      const last = section.passages.at(-1).page;
      const label = ' · ' + section.label + ' · ' + (first === last ? 'page ' + first : 'pages ' + first + '–' + last);
      const board = section.passages.find(part => figureCaption.test(part.text));
      return [{ note, text: sectionExcerpt(section), label, board, direct, relevance: section.terms.size,
        rank: 1000 + section.terms.size }];
    }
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
    const excerpt = '[' + item.note.name + (item.label || referenceLocation(item.note, item.page, item.offset)) + ']\n' + item.text;
    const size = excerpt.length + (selected.length ? 2 : 0);
    if (used + size > 6500) continue;
    selected.push(excerpt);
    used += size;
    if (selected.length === 4) break;
  }
  const excerpts = presentation ?? selected.join('\n\n');
  if (!allowVisuals) return { excerpts, visuals: [] };
  const explicit = wantsImage.test(question);
  const compare = /\b(compare|both|side.by.side)\b/i.test(question);
  const textMatch = textEntries.some(item => item.relevance > 0 && item.text.length > 60);
  const seen = new Set();
  const boardRequested = explicit || lectureAction.test(question);
  const namedNotes = notes.filter(named);
  const visuals = entries.filter(item => {
    if (namedNotes.length && !namedNotes.includes(item.note)) return false;
    if (item.label) return Boolean(item.note.stored && item.board && boardRequested);
    if (!item.note.stored || (!item.page && !item.note.stored.endsWith('.jpg'))) return false;
    if (item.explicitPage) return true;
    if (item.page && pagesRequested.length) return false;
    const topical = item.relevance > 0 || item.titleScore > 0 || item.direct;
    if (!topical) return false;
    if (explicit) return item.direct || item.relevance > 0 || item.titleScore > 0;
    return !textMatch && (!item.page || item.pageLength < 100) && (item.direct || item.titleScore > 0);
  }).map(item => item.board ? { ...item, page: item.board.page } : item).filter(item => {
    const key = item.note.id + ':' + item.page;
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  }).slice(0, compare ? 2 : 1);
  return { excerpts, visuals, presentation: presentation !== null };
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
