class Capture extends AudioWorkletProcessor {
  constructor() {
    super();
    this.position = 0;
    this.buffer = new Float32Array(3200);
    this.port.onmessage = () => this.flush(true);
  }
  flush(final = false) {
    const chunk = this.buffer.slice(0, this.position);
    this.port.postMessage({ samples: chunk, final }, [chunk.buffer]);
    this.position = 0;
  }
  process(inputs) {
    const channels = inputs[0];
    if (!channels.length) return true;
    for (let frame = 0; frame < channels[0].length; frame++) {
      let sample = 0;
      for (const channel of channels) sample += channel[frame];
      this.buffer[this.position++] = sample / channels.length;
      if (this.position === this.buffer.length) this.flush();
    }
    return true;
  }
}
registerProcessor('margin-audio', Capture);
