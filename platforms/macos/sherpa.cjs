const { parentPort, workerData: model } = require('node:worker_threads');
const path = require('node:path');

try {
  const { OnlineRecognizer } = require('sherpa-onnx-node');
  const recognizer = new OnlineRecognizer({
    featConfig: { sampleRate: 16000, featureDim: 80 },
    modelConfig: { transducer: {
      encoder: path.join(model, 'encoder.int8.onnx'),
      decoder: path.join(model, 'decoder.int8.onnx'),
      joiner: path.join(model, 'joiner.int8.onnx')
    }, tokens: path.join(model, 'tokens.txt'), numThreads: 4, provider: 'cpu', debug: false },
    enableEndpoint: false, decodingMethod: 'modified_beam_search', maxActivePaths: 4
  });
  const stream = recognizer.createStream();
  let previous = '';
  function decode() {
    while (recognizer.isReady(stream)) recognizer.decode(stream);
    return recognizer.getResult(stream).text || '';
  }
  parentPort.on('message', ({ type, samples }) => {
    try {
      if (type === 'audio') {
        stream.acceptWaveform({ samples, sampleRate: 16000 });
        const text = decode();
        if (text !== previous) { previous = text; parentPort.postMessage({ type: 'partial', text }); }
      }
      if (type === 'stop') {
        stream.acceptWaveform({ samples: new Float32Array(12000), sampleRate: 16000 });
        stream.inputFinished();
        parentPort.postMessage({ type: 'final', text: decode() });
      }
    } catch (error) { parentPort.postMessage({ type: 'error', message: error.message }); }
  });
  parentPort.postMessage({ type: 'ready' });
} catch (error) { parentPort.postMessage({ type: 'error', message: error.message }); }
