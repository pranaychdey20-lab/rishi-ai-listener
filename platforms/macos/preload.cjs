const { contextBridge, ipcRenderer } = require('electron');

contextBridge.exposeInMainWorld('margin', {
  checkUpdate: () => ipcRenderer.invoke('check-update'),
  applyUpdate: tag => ipcRenderer.invoke('apply-update', tag),
  state: () => ipcRenderer.invoke('state'),
  save: settings => ipcRenderer.invoke('preferences', settings),
  models: (action, value) => ipcRenderer.invoke('models', action, value),
  editTranscript: value => ipcRenderer.invoke('edit-transcript', value),
  note: () => ipcRenderer.invoke('import-note'),
  removeNote: id => ipcRenderer.invoke('remove-note', id),
  ask: question => ipcRenderer.invoke('ask', question),
  screenshot: () => ipcRenderer.invoke('screenshot'),
  recording: (phase, value) => ipcRenderer.invoke('recording', phase, value),
  samples: samples => ipcRenderer.send('samples', samples),
  toggle: () => ipcRenderer.send('toggle'),
  close: () => ipcRenderer.send('hide'),
  deleteSession: id => ipcRenderer.invoke('delete-session', id),
  newSession: () => ipcRenderer.invoke('new-session'),
  selectSession: id => ipcRenderer.invoke('select-session', id),
  history: () => ipcRenderer.send('open-history'),
  sticky: id => ipcRenderer.send('open-answer', id),
  copy: text => ipcRenderer.send('copy', text),
  cancel: () => ipcRenderer.send('cancel'),
  link: url => ipcRenderer.send('link', url),
  events: callback => ipcRenderer.on('ui', (_event, message) => callback(message))
});
