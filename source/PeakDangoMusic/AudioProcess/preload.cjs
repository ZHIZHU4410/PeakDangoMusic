const { ipcRenderer } = require('electron');

const buffers = new Map();
const decoding = new Set();
const emit = message => ipcRenderer.send('audio-state', message);
let context, input, gain, filter, filtered, bypass, pan, dry, echo, delay, feedback, monitor, leftMeter, rightMeter;
let legacyEcho, legacyWet, applySurround;
let current = 0, token = 0, revision = 0, lastCycle = 0;
let next = [];
let voice, anchor = 0, startTime = 0, rate = 1, repeat = false, ended = false;
let mix = { gain: 0, pan: 0, cutoff: 22000, wet: 0, rate: 1 };
let wantsPlayback = false, announceStart = false, resuming;
let voiceStartedAt = 0, lastClockAt = 0, lastClock = 0, missingSince = 0;
let lastAudible = 0, repairs = 0, stableSince = 0;
const waveform = new Float32Array(256);

function createSurround(audio, source, output) {
  const direct = audio.createGain();
  const reflections = audio.createGain();
  const lowPass = audio.createBiquadFilter();
  const stereo = audio.createChannelSplitter(2);
  const leftDelay = audio.createDelay(0.06);
  const rightDelay = audio.createDelay(0.06);
  const leftPan = audio.createStereoPanner();
  const rightPan = audio.createStereoPanner();

  lowPass.type = 'lowpass';
  lowPass.frequency.value = 6500;
  lowPass.Q.value = -3;
  source.connect(direct).connect(output);
  source.connect(lowPass).connect(stereo);
  // Feed short, unequal reflections to opposite sides, including for mono tracks.
  stereo.connect(leftDelay, 1).connect(leftPan).connect(reflections);
  stereo.connect(rightDelay, 0).connect(rightPan).connect(reflections);
  reflections.connect(output);

  let previous;
  return settings => {
    const strength = settings?.enabled ? settings.strength : 0;
    const width = settings?.width ?? 0.8;
    const delay = (settings?.delayMs ?? 16) / 1000;
    if (previous?.strength === strength && previous.width === width && previous.delay === delay) return;
    const now = audio.currentTime;
    const set = (param, value) => {
      if (previous) param.setTargetAtTime(value, now, 0.02);
      else param.value = value;
    };

    set(direct.gain, 1 - strength);
    // At the center, both equal-power pan taps contribute to each channel.
    set(reflections.gain, strength / Math.SQRT2);
    set(leftPan.pan, -width);
    set(rightPan.pan, width);
    set(leftDelay.delayTime, delay);
    set(rightDelay.delayTime, delay * 1.5 + 0.002);
    previous = { strength, width, delay };
  };
}

function initialize() {
  if (context) return;
  context = new AudioContext({ latencyHint: 'playback' });
  input = context.createGain();
  filter = context.createBiquadFilter();
  filter.type = 'lowpass';
  filtered = context.createGain();
  bypass = context.createGain();
  filtered.gain.value = mix.cutoff < 20000 ? 1 : 0;
  bypass.gain.value = 1 - filtered.gain.value;
  pan = context.createStereoPanner();
  gain = context.createGain();
  dry = context.createGain();
  echo = context.createGain();
  gain.gain.value = mix.gain;
  delay = context.createDelay(0.2);
  feedback = context.createGain();
  delay.delayTime.value = mix.delay ?? 0.1;
  feedback.gain.value = mix.feedback ?? 0.42;
  dry.gain.value = mix.dry ?? (1 - mix.wet);
  echo.gain.value = 0;
  legacyEcho = context.createConvolver();
  legacyEcho.normalize = false;
  legacyWet = context.createGain();
  legacyWet.gain.value = 0;
  input.connect(filter).connect(filtered).connect(pan);
  input.connect(bypass).connect(pan);
  const ambience = context.createGain();
  pan.connect(dry).connect(ambience);
  pan.connect(delay).connect(echo).connect(ambience);
  pan.connect(legacyEcho).connect(legacyWet).connect(ambience);
  applySurround = createSurround(context, ambience, gain);
  gain.connect(context.destination);
  delay.connect(feedback).connect(delay);
  monitor = context.createChannelSplitter(2);
  leftMeter = context.createAnalyser();
  rightMeter = context.createAnalyser();
  leftMeter.fftSize = rightMeter.fftSize = waveform.length;
  monitor.connect(leftMeter, 0);
  monitor.connect(rightMeter, 1);
  applyMix();
}

function applyMix() {
  if (!context) return;
  const now = context.currentTime;
  gain.gain.setTargetAtTime(mix.gain, now, 0.025);
  pan.pan.setTargetAtTime(mix.pan, now, 0.025);
  filter.frequency.setTargetAtTime(Math.min(mix.cutoff, context.sampleRate * 0.49), now, 0.025);
  const lowPassActive = mix.cutoff < 20000;
  filtered.gain.setTargetAtTime(lowPassActive ? 1 : 0, now, 0.025);
  bypass.gain.setTargetAtTime(lowPassActive ? 0 : 1, now, 0.025);
  const feedbackLevel = Math.min(0.7, Math.max(0, mix.feedback ?? 0.42));
  delay.delayTime.setTargetAtTime(Math.min(0.19, Math.max(0.025, mix.delay ?? 0.1)), now, 0.055);
  feedback.gain.setTargetAtTime(feedbackLevel, now, 0.055);
  dry.gain.setTargetAtTime(mix.dry ?? (1 - mix.wet), now, 0.025);
  const echoLevel = mix.echo ?? (mix.wet * (1 - feedbackLevel));
  if (mix.legacyEcho && !legacyEcho.buffer) {
    // A feedback DelayNode is limited to a render block. Use the legacy 1 ms impulse response.
    const taps = 16;
    const frames = context.sampleRate * mix.delay;
    const response = context.createBuffer(1, Math.round(taps * frames) + 1, context.sampleRate);
    const samples = response.getChannelData(0);
    for (let tap = 1; tap <= taps; tap++) samples[Math.round(tap * frames)] = feedbackLevel ** (tap - 1);
    legacyEcho.buffer = response;
  }
  echo.gain.setTargetAtTime(mix.legacyEcho ? 0 : echoLevel, now, 0.025);
  legacyWet.gain.setTargetAtTime(mix.legacyEcho ? echoLevel : 0, now, 0.025);
  applySurround(mix.surround);
  if (rate !== mix.rate) {
    anchor = rawPosition();
    startTime = now;
    rate = mix.rate;
    if (voice) voice.playbackRate.setValueAtTime(rate, now);
  }
}

function duration() { return buffers.get(current)?.duration ?? 0; }
function rawPosition(time = context?.currentTime ?? 0) {
  return voice ? anchor + Math.max(0, time - startTime) * rate : anchor;
}
function position(time) {
  const length = duration();
  const raw = rawPosition(time);
  return repeat && length > 0 ? raw % length : Math.min(raw, length);
}
function report(type = 'sample') {
  if (!current) return;
  const length = duration();
  const clock = context.getOutputTimestamp().contextTime || context.currentTime;
  if (repeat && voice && length > 0) {
    const cycle = Math.floor(rawPosition(clock) / length);
    if (cycle > lastCycle) {
      revision += cycle - lastCycle;
      lastCycle = cycle;
    }
  }
  emit({ type, id: current, token, revision, playing: !!voice && context.state === 'running',
    rate, position: Math.round(position(clock) * 1000), duration: Math.round(length * 1000) });
}
function detach() {
  if (!voice) return;
  const old = voice;
  voice = null;
  old.onended = null;
  old.stop();
  old.disconnect();
}

function resetOutputCheck() {
  voiceStartedAt = lastClockAt = performance.now();
  lastClock = context?.getOutputTimestamp().contextTime ?? 0;
  missingSince = stableSince = 0;
  lastAudible = position();
}

function resumeContext() {
  if (resuming === context) return;
  const output = context;
  resuming = output;
  output.resume().then(() => {
    if (context === output && wantsPlayback) startVoice();
  }).catch(() => {
    // The clock watchdog can rebuild a suspended or closed device context.
  }).finally(() => {
    if (resuming === output) resuming = undefined;
  });
}

function startVoice() {
  if (!wantsPlayback || !current || voice) return;
  if (context.state !== 'running') {
    resumeContext();
    return;
  }
  const source = context.createBufferSource();
  source.buffer = buffers.get(current);
  source.loop = repeat;
  source.playbackRate.value = rate;
  startTime = context.currentTime;
  voice = source;
  source.connect(input);
  source.connect(monitor);
  source.onended = () => {
    if (voice !== source) return;
    voice = null;
    wantsPlayback = false;
    source.disconnect();
    anchor = duration();
    ended = true;
    next = next.filter(id => buffers.has(id));
    if (next.length > 0) {
      play(next.shift());
    } else {
      report('ended');
    }
  };
  source.start(startTime, anchor);
  resetOutputCheck();
  if (announceStart) {
    announceStart = false;
    report('started');
  }
}
function play(id) {
  if (!buffers.has(id)) throw new Error('曲目缓存已清除');
  detach();
  current = id;
  anchor = 0;
  ended = false;
  lastCycle = 0;
  revision++;
  wantsPlayback = announceStart = true;
  repairs = 0;
  resetOutputCheck();
  startVoice();
}
function seek(fraction) {
  if (!current) return;
  detach();
  anchor = duration() * Math.min(0.999, Math.max(0, fraction));
  ended = false;
  lastCycle = 0;
  revision++;
  repairs = 0;
  resetOutputCheck();
  startVoice();
  report();
}
function toggle() {
  if (!current) return;
  if (wantsPlayback) {
    anchor = position();
    wantsPlayback = false;
    detach();
    lastCycle = 0;
  } else {
    if (ended) {
      anchor = 0;
      revision++;
    }
    ended = false;
    wantsPlayback = true;
    repairs = 0;
    resetOutputCheck();
    startVoice();
  }
  report();
}
function setRepeat(value) {
  if (repeat === value) return;
  if (voice && repeat) {
    anchor = position();
    detach();
    repeat = false;
    lastCycle = 0;
    startVoice();
  } else {
    repeat = value;
    if (voice) voice.loop = repeat;
  }
}

function hasSignal(analyser) {
  analyser.getFloatTimeDomainData(waveform);
  return waveform.some(value => Math.abs(value) > 0.0002);
}

function expectsSignal(buffer, at) {
  const start = Math.max(0, Math.floor((at - 0.04) * buffer.sampleRate));
  const end = Math.min(buffer.length, start + Math.floor(0.065 * buffer.sampleRate));
  for (let channel = 0; channel < Math.min(2, buffer.numberOfChannels); channel++) {
    const source = buffer.getChannelData(channel);
    for (let i = start; i < end; i += 19)
      if (Math.abs(source[i]) > 0.002) return true;
  }
  return false;
}

function recoverOutput(resetDevice) {
  detach();
  anchor = Math.min(lastAudible, Math.max(0, duration() - 0.01));
  lastCycle = 0;
  revision++;
  if (++repairs > 3) {
    wantsPlayback = announceStart = false;
    emit({ type: 'playError', id: current, token, error: '音频设备没有输出，检查 Windows 播放设备后可重试' });
    report();
    return;
  }
  if (resetDevice) {
    const stale = context;
    context = undefined;
    stale.close().catch(() => {});
    initialize();
  }
  resetOutputCheck();
  startVoice();
}

function checkOutput() {
  if (!wantsPlayback || !current) return;
  const now = performance.now();
  const clock = context.getOutputTimestamp().contextTime;
  if (clock > lastClock) {
    lastClock = clock;
    lastClockAt = now;
  }
  if (now - lastClockAt > 1500) {
    recoverOutput(true);
    return;
  }
  if (context.state !== 'running') {
    resumeContext();
    return;
  }
  if (!voice) {
    startVoice();
    return;
  }
  if (now - voiceStartedAt < 300 || mix.gain < 0.001) return;

  if (hasSignal(leftMeter) || hasSignal(rightMeter)) {
    lastAudible = position(clock || context.currentTime);
    missingSince = 0;
    stableSince ||= now;
    if (now - stableSince > 900) repairs = 0;
  } else {
    stableSince = 0;
    if (!expectsSignal(voice.buffer, position())) {
      // Respect an intentionally silent intro or rest in the track.
      missingSince = 0;
      lastAudible = position(clock || context.currentTime);
      return;
    }
    missingSince ||= now;
    if (now - missingSince > 560) recoverOutput(false);
  }
}

async function decode(id, bytes) {
  decoding.add(id);
  try {
    initialize();
    const data = bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength);
    const buffer = await context.decodeAudioData(data);
    if (!decoding.has(id)) return;
    const cost = buffer.length * buffer.numberOfChannels * 4;
    if (!Number.isFinite(buffer.duration) || buffer.duration <= 0)
      throw new Error('音频没有可用的采样');
    buffers.set(id, buffer);
    emit({ type: 'loaded', id, bytes: cost });
  } catch (error) {
    if (decoding.has(id))
      emit({ type: 'loadError', id, error: error.name === 'EncodingError' ? '音频格式无法解码，请切换音质或音源' : error.message });
  } finally {
    decoding.delete(id);
  }
}

ipcRenderer.on('command', (_event, command) => {
  const { type, id } = command;
  try {
    switch (type) {
      case 'decode': decode(id, command.bytes); break;
      case 'drop': decoding.delete(id); if (current !== id) buffers.delete(id); break;
      case 'play':
        token = command.token;
        next = [];
        repeat = command.repeat;
        play(id);
        break;
      case 'stop':
        wantsPlayback = announceStart = false;
        detach();
        token = command.token;
        next = [];
        current = 0;
        anchor = 0;
        break;
      case 'next':
        if (command.token === token && command.current === current) next = command.ids;
        break;
      case 'repeat':
        if (command.token === token) setRepeat(command.repeat);
        break;
      case 'pause': if (command.token === token) toggle(); break;
      case 'seek': if (command.token === token) seek(command.fraction); break;
      case 'mix': mix = command; applyMix(); break;
    }
  } catch (error) {
    emit({ type: 'playError', id, token, error: error.message });
  }
});
setInterval(() => {
  try { checkOutput(); }
  catch (error) {
    wantsPlayback = announceStart = false;
    detach();
    emit({ type: 'playError', id: current, token, error: error.message });
  }
  report();
}, 60);
