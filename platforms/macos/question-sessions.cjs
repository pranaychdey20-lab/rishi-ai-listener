const { randomUUID } = require('node:crypto');

function lastSessionNumber(book) {
  return book.sessions.reduce((best, item) => Math.max(best, Number(/^Session (\d+)$/.exec(item.name)?.[1] || 0)), book.lastNumber || 0);
}

function newSession(book) {
  const lastNumber = lastSessionNumber(book);
  const session = { id: randomUUID(), name: 'Session ' + (lastNumber + 1), questions: [] };
  return { ...book, activeId: session.id, lastNumber: lastNumber + 1, sessions: [...book.sessions, session] };
}

function deleteSession(book, id) {
  if (!book.sessions.some(session => session.id === id)) return book;
  const sessions = book.sessions.filter(session => session.id !== id);
  const next = { ...book, sessions, lastNumber: lastSessionNumber(book), deletedIds: [...(book.deletedIds || []), id] };
  if (!sessions.length) return newSession(next);
  return { ...next, activeId: id === book.activeId ? sessions.at(-1).id : book.activeId };
}

function compactQuestion(text) {
  const clean = text.trim().replace(/\s+/g, ' ');
  return clean.length <= 460 ? clean : clean.slice(0, 160) + ' … ' + clean.slice(-297);
}

function rememberQuestion(book, id, text) {
  const session = book.sessions.find(item => item.id === id);
  const question = compactQuestion(text);
  if (!session || !question || session.questions.at(-1) === question) return book;
  const next = { ...session, questions: [...session.questions, question] };
  return { ...book, sessions: book.sessions.map(item => item.id === id ? next : item) };
}

function sessionContext(session, question, answers, includeAnswers) {
  const current = compactQuestion(question);
  const words = new Set(current.toLowerCase().match(/[a-z0-9]{4,}/g) || []);
  const entries = session.questions.map((text, index) => {
    const terms = new Set(text.toLowerCase().match(/[a-z0-9]{4,}/g) || []);
    return { text, index, rank: [...terms].filter(word => words.has(word)).length };
  }).filter(item => item.text !== current);
  const related = entries.filter(item => item.rank > 0).sort((left, right) => right.rank - left.rank || right.index - left.index);
  const questions = [...new Set([...entries.slice(-2), ...related])].slice(0, 5)
    .sort((left, right) => left.index - right.index).map(item => '- ' + item.text).join('\n');
  const excerpts = includeAnswers ? answers.filter(item => item.sessionId === session.id && item.body?.trim() &&
    (!current || compactQuestion(item.question || '') !== current)).slice(0, 2).reverse().map(item => {
    const body = item.body.trim();
    return 'Question: ' + (compactQuestion(item.question || '') || 'Question from screenshot') +
      '\nAnswer: ' + (body.length > 900 ? body.slice(0, 630) + '\n…\n' + body.slice(-267) : body);
  }).join('\n\n') : '';
  return { questions, excerpts };
}

module.exports = { newSession, deleteSession, rememberQuestion, sessionContext };
