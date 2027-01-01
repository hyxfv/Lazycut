// LazyCut — Quiet Precision Frontend Controller
const post = (action, payload = {}) => {
  window.chrome?.webview?.postMessage({ action, payload });
};

const state = {
  video: null,
  duration: 0,
  fps: 30,
  inTime: 0,
  outTime: 0,
  compress: false,
  loopSelection: false,
  cropEnabled: false,
  cropConfirmed: false,
  crop: { x: 0, y: 0, w: 100, h: 100 },
  proxyFallbackTried: false,
  rafId: null,
  dragDepth: 0,
  lastTimeLabelUpdate: -1,
  lastVolume: 1
};

const el = {
  body: document.body,
  titlebar: document.getElementById('titlebar'),
  activeFilename: document.getElementById('activeFilename'),
  activeSpecs: document.getElementById('activeSpecs'),
  ffmpegBanner: document.getElementById('ffmpegBanner'),
  recentStrip: document.getElementById('recentStrip'),
  recentList: document.getElementById('recentList'),

  videoFrame: document.getElementById('videoFrame'),
  videoViewport: document.getElementById('videoViewport'),
  video: document.getElementById('videoPlayer'),
  proxyPill: document.getElementById('proxyPill'),

  cropOverlay: document.getElementById('cropOverlay'),
  cropBox: document.getElementById('cropBox'),
  cropBar: document.getElementById('cropBar'),
  cropWidthInput: document.getElementById('cropWidthInput'),
  cropHeightInput: document.getElementById('cropHeightInput'),
  btnCropToggle: document.getElementById('btnCropToggle'),

  volumeSlider: document.getElementById('volumeSlider'),
  btnCompress: document.getElementById('btnCompress'),

  currentTime: document.getElementById('currentTimeLabel'),
  totalTime: document.getElementById('totalTimeLabel'),
  inTimeVal: document.getElementById('inTimeVal'),
  outTimeVal: document.getElementById('outTimeVal'),
  durationLabel: document.getElementById('durationLabel'),

  iconPlay: document.getElementById('iconPlay'),
  iconPause: document.getElementById('iconPause'),
  iconVolOn: document.getElementById('iconVolOn'),
  iconVolOff: document.getElementById('iconVolOff'),
  btnLoopCut: document.getElementById('btnLoopCut'),

  ruler: document.getElementById('timelineRuler'),
  track: document.getElementById('timelineTrack'),
  maskLeft: document.getElementById('maskLeft'),
  maskRight: document.getElementById('maskRight'),
  selectionBar: document.getElementById('selectionBar'),
  handleLeft: document.getElementById('handleLeft'),
  handleRight: document.getElementById('handleRight'),
  playhead: document.getElementById('playhead'),

  dropCurtain: document.getElementById('dropCurtain'),
  loadingOverlay: document.getElementById('loadingOverlay'),
  loadingText: document.getElementById('loadingText'),
  exportOverlay: document.getElementById('exportOverlay'),
  exportStatus: document.getElementById('exportStatus'),
  progressFill: document.getElementById('progressFill'),
  toast: document.getElementById('toast')
};

// ==========================================================================
// 1. MAC TRAFFIC-LIGHT CONTROLS & WINDOW DRAG
// ==========================================================================
document.getElementById('btnClose').onclick = () => post('window:close');
document.getElementById('btnMin').onclick = () => post('window:minimize');
document.getElementById('btnMax').onclick = () => post('window:maximize');

el.titlebar.addEventListener('mousedown', (e) => {
  if (!e.target.closest('button')) post('window:drag');
});
el.titlebar.addEventListener('dblclick', (e) => {
  if (!e.target.closest('button')) post('window:maximize');
});

document.getElementById('btnCloseVideo').onclick = resetToEmptyState;
document.getElementById('stagePlayPill').onclick = (e) => { e.stopPropagation(); togglePlay(); };

// ==========================================================================
// 2. FILE IMPORT & DRAG-AND-DROP
// ==========================================================================
document.getElementById('btnOpenEmpty').onclick = () => post('media:browse');
document.getElementById('btnBrowseCenter').onclick = () => post('media:browse');

window.addEventListener('dragenter', (e) => {
  e.preventDefault();
  state.dragDepth++;
  el.dropCurtain.classList.add('visible');
});

window.addEventListener('dragover', (e) => {
  e.preventDefault();
});

window.addEventListener('dragleave', () => {
  state.dragDepth = Math.max(0, state.dragDepth - 1);
  if (state.dragDepth === 0) el.dropCurtain.classList.remove('visible');
});

window.addEventListener('drop', (e) => {
  e.preventDefault();
  state.dragDepth = 0;
  el.dropCurtain.classList.remove('visible');

  const files = e.dataTransfer?.files;
  if (files && files.length > 0 && window.chrome?.webview?.postMessageWithAdditionalObjects) {
    window.chrome.webview.postMessageWithAdditionalObjects({ action: 'media:drop' }, files);
  }
});

// ==========================================================================
// 3. STATE TRANSITIONS (Empty <-> Editor)
// ==========================================================================
function loadVideoIntoWorkspace(info) {
  stopPlayheadLoop();
  cancelPendingSeek();
  state.video = info;
  state.duration = Math.max(0.1, info.DurationSeconds || 1);
  state.fps = info.FrameRate || 30;
  state.inTime = 0;
  state.outTime = state.duration;
  state.lastTimeLabelUpdate = 0;
  state.loopSelection = false;
  state.proxyFallbackTried = !info.IsBrowserNative;
  el.btnLoopCut.classList.remove('active');

  state.cropConfirmed = false;
  state.crop = { x: 0, y: 0, w: 100, h: 100 };
  clearCroppedPreview();
  setCropEditorOpen(false);

  el.activeFilename.textContent = info.FileName;
  el.activeSpecs.textContent = `${info.Width}×${info.Height} · ${info.FrameRate.toFixed(2)} fps · ${info.VideoCodec.toUpperCase()}`;
  el.proxyPill.classList.toggle('hidden', info.IsBrowserNative);
  el.totalTime.textContent = formatTime(state.duration);
  el.currentTime.textContent = formatTime(0);

  el.videoFrame.classList.remove('ready');
  el.videoFrame.classList.add('paused');
  el.playhead.classList.remove('visible');

  el.video.src = info.PlayableUrl;
  el.video.volume = parseFloat(el.volumeSlider.value) / 100;
  el.video.load();
  updatePlayIcons(true);

  el.body.dataset.state = 'editor';
  buildRuler(state.duration);
  renderSelection();
  renderPlayhead(0);
}

function resetToEmptyState() {
  stopPlayheadLoop();
  cancelPendingSeek();
  el.video.pause();
  el.video.removeAttribute('src');
  el.video.load();
  state.video = null;
  state.cropConfirmed = false;
  clearCroppedPreview();
  setCropEditorOpen(false);
  el.playhead.classList.remove('visible');
  el.activeFilename.textContent = '';
  el.activeSpecs.textContent = '';
  el.body.dataset.state = 'empty';
}

el.video.addEventListener('loadeddata', () => {
  el.videoFrame.classList.add('ready');
  if (state.cropConfirmed) applyCroppedPreview();
});

el.video.addEventListener('error', () => {
  if (!state.video) return;
  el.videoFrame.classList.remove('ready');

  if (!state.proxyFallbackTried) {
    state.proxyFallbackTried = true;
    post('media:requestProxyFallback', state.video.FilePath);
    return;
  }

  showToast('Video preview could not be decoded.');
});

// ==========================================================================
// 4. PLAYBACK & BOUNDED PREVIEW TIMELINE
// ==========================================================================
function updatePlayIcons(isPaused) {
  el.iconPlay.classList.toggle('hidden', !isPaused);
  el.iconPause.classList.toggle('hidden', isPaused);
  el.videoFrame.classList.toggle('paused', isPaused);
}

function togglePlay() {
  if (!state.video) return;
  if (el.video.paused) {
    if (el.video.currentTime >= state.outTime - 0.02 || el.video.currentTime < state.inTime - 0.02) {
      el.video.currentTime = state.inTime;
    }
    el.video.play().catch(() => {
      if (!state.proxyFallbackTried && state.video) {
        state.proxyFallbackTried = true;
        post('media:requestProxyFallback', state.video.FilePath);
      } else {
        showToast('Video playback could not be started.');
      }
    });
  } else {
    el.video.pause();
  }
}

function startPlayheadLoop() {
  if (state.rafId != null) return;
  el.playhead.classList.add('visible');

  const tick = () => {
    if (!state.video || el.video.paused || el.video.ended) {
      state.rafId = null;
      return;
    }

    let t = el.video.currentTime;

    if (t >= state.outTime - 0.01) {
      if (state.loopSelection) {
        el.video.currentTime = state.inTime;
        t = state.inTime;
      } else {
        el.video.pause();
        el.video.currentTime = state.inTime;
        renderPlayhead(state.inTime);
        el.currentTime.textContent = formatTime(state.inTime);
        state.rafId = null;
        return;
      }
    }

    renderPlayhead(t);
    if (state.lastTimeLabelUpdate < 0 || t < state.lastTimeLabelUpdate || t - state.lastTimeLabelUpdate >= 0.05) {
      el.currentTime.textContent = formatTime(t);
      state.lastTimeLabelUpdate = t;
    }
    state.rafId = requestAnimationFrame(tick);
  };

  state.rafId = requestAnimationFrame(tick);
}

function stopPlayheadLoop() {
  if (state.rafId != null) {
    cancelAnimationFrame(state.rafId);
    state.rafId = null;
  }
}

el.video.addEventListener('play', () => {
  updatePlayIcons(false);
  startPlayheadLoop();
});

el.video.addEventListener('pause', () => {
  updatePlayIcons(true);
  stopPlayheadLoop();
  el.playhead.classList.remove('visible');
});

el.video.addEventListener('ended', () => {
  updatePlayIcons(true);
  stopPlayheadLoop();
  el.playhead.classList.remove('visible');
});

el.video.addEventListener('click', togglePlay);
document.getElementById('btnPlayPause').onclick = togglePlay;

// Latest-target seek scheduler.
//
// Chromium can only decode one seek at a time. Never assign currentTime while
// a previous seek is still in flight, and never spin requestAnimationFrame
// while waiting for `seeked`. During pointer scrubbing we update the playhead
// immediately but issue bounded preview seeks (at most ~8/sec). On release,
// the latest requested timestamp is always flushed.
let pendingSeekTime = null;
let seekRafId = null;
let seekInFlight = false;
let seekCooldownTimer = null;
let lastSeekStartedAt = 0;
const MIN_SEEK_INTERVAL_MS = 120;

function cancelPendingSeek() {
  pendingSeekTime = null;
  seekInFlight = false;
  if (seekRafId != null) cancelAnimationFrame(seekRafId);
  seekRafId = null;
  if (seekCooldownTimer != null) clearTimeout(seekCooldownTimer);
  seekCooldownTimer = null;
}

function scheduleSeekFlush(force = false) {
  if (seekRafId != null || !state.video || pendingSeekTime == null) return;
  if (seekInFlight || el.video.seeking) return;
  if (force && seekCooldownTimer != null) {
    clearTimeout(seekCooldownTimer);
    seekCooldownTimer = null;
  }

  const wait = force ? 0 : Math.max(0, MIN_SEEK_INTERVAL_MS - (performance.now() - lastSeekStartedAt));
  if (wait > 0) {
    if (seekCooldownTimer == null) {
      seekCooldownTimer = window.setTimeout(() => {
        seekCooldownTimer = null;
        scheduleSeekFlush(true);
      }, wait);
    }
    return;
  }

  seekRafId = requestAnimationFrame(() => {
    seekRafId = null;
    if (!state.video || pendingSeekTime == null || seekInFlight || el.video.seeking) return;

    const target = pendingSeekTime;
    pendingSeekTime = null;
    if (Math.abs(el.video.currentTime - target) < 0.015) return;

    lastSeekStartedAt = performance.now();
    seekInFlight = true;
    try {
      el.video.currentTime = target;
      // Some media implementations can complete an effectively identical
      // seek without a useful `seeking` transition. `seeked` releases the lock.
    } catch (error) {
      seekInFlight = false;
      showToast('Could not seek to that position.');
    }
  });
}

function scheduleVideoSeek(timeSec, options = {}) {
  const { force = false } = options;
  pendingSeekTime = clamp(timeSec, 0, state.duration);
  renderPlayhead(pendingSeekTime);
  el.currentTime.textContent = formatTime(pendingSeekTime);
  scheduleSeekFlush(force);
}

el.video.addEventListener('seeking', () => {
  seekInFlight = true;
});

el.video.addEventListener('seeked', () => {
  seekInFlight = false;
  if (pendingSeekTime != null) scheduleSeekFlush();
});

el.video.addEventListener('error', () => {
  seekInFlight = false;
});

function stepFrame(frames) {
  if (!state.video) return;
  el.video.pause();
  const baseTime = pendingSeekTime ?? el.video.currentTime;
  const next = clamp(baseTime + (frames / state.fps), state.inTime, state.outTime);
  scheduleVideoSeek(next);
}

document.getElementById('btnStepBack').onclick = () => stepFrame(-1);
document.getElementById('btnStepFwd').onclick = () => stepFrame(1);

el.btnLoopCut.onclick = () => {
  if (!state.video) return;
  state.loopSelection = !state.loopSelection;
  el.btnLoopCut.classList.toggle('active', state.loopSelection);
  if (state.loopSelection) {
    el.video.currentTime = state.inTime;
    el.video.play().catch(() => {});
  }
};

// ==========================================================================
// 5. VOLUME CONTROL (SMOOTH SLIDER + MUTE TOGGLE)
// ==========================================================================
function syncVolumeUi() {
  const muted = el.video.muted || el.video.volume <= 0.001;
  el.iconVolOn.classList.toggle('hidden', muted);
  el.iconVolOff.classList.toggle('hidden', !muted);
}

el.volumeSlider.addEventListener('input', () => {
  const v = parseFloat(el.volumeSlider.value) / 100;
  if (v > 0) state.lastVolume = v;
  el.video.muted = v <= 0;
  el.video.volume = v;
  syncVolumeUi();
});

document.getElementById('btnMute').onclick = () => {
  if (el.video.muted || el.video.volume <= 0.001) {
    const restore = state.lastVolume > 0.05 ? state.lastVolume : 0.75;
    el.video.muted = false;
    el.video.volume = restore;
    el.volumeSlider.value = String(Math.round(restore * 100));
  } else {
    state.lastVolume = el.video.volume > 0 ? el.video.volume : 0.75;
    el.video.muted = true;
    el.volumeSlider.value = '0';
  }
  syncVolumeUi();
};

// ==========================================================================
// 6. CROP TOOL (CUSTOM RESOLUTION + LIVE CROPPED PREVIEW ON CONFIRM)
// ==========================================================================
function setCropEditorOpen(open) {
  state.cropEnabled = open;
  el.cropOverlay.classList.toggle('hidden', !open);
  el.cropBar.classList.toggle('hidden', !open);
  el.btnCropToggle.classList.toggle('active', open || state.cropConfirmed);

  if (open) {
    el.video.pause();
    clearCroppedPreview();
    if (!state.cropConfirmed && state.crop.x === 0 && state.crop.y === 0 && state.crop.w === 100 && state.crop.h === 100) {
      state.crop = { x: 10, y: 10, w: 80, h: 80 };
    }
    renderCropBox();
  } else if (state.cropConfirmed) {
    applyCroppedPreview();
  }
}

el.btnCropToggle.onclick = () => {
  if (!state.video) return;
  setCropEditorOpen(!state.cropEnabled);
};

function applyCroppedPreview() {
  if (!state.video || !state.cropConfirmed) return;
  const { x, y, w, h } = state.crop;
  if (x <= 0.2 && y <= 0.2 && w >= 99.6 && h >= 99.6) {
    clearCroppedPreview();
    return;
  }

  const stageRect = document.getElementById('videoStage').getBoundingClientRect();
  const maxW = Math.max(200, stageRect.width - 8);
  const maxH = Math.max(160, stageRect.height - 8);

  const cropPxW = (w / 100) * state.video.Width;
  const cropPxH = (h / 100) * state.video.Height;
  const scale = Math.min(maxW / cropPxW, maxH / cropPxH);

  const viewW = Math.round(cropPxW * scale);
  const viewH = Math.round(cropPxH * scale);
  const fullW = (100 / w) * viewW;
  const fullH = (100 / h) * viewH;
  const offsetX = -(x / 100) * fullW;
  const offsetY = -(y / 100) * fullH;

  el.videoViewport.style.width = `${viewW}px`;
  el.videoViewport.style.height = `${viewH}px`;
  el.video.style.maxWidth = 'none';
  el.video.style.maxHeight = 'none';
  el.video.style.width = `${fullW}px`;
  el.video.style.height = `${fullH}px`;
  el.video.style.transform = `translate3d(${offsetX}px, ${offsetY}px, 0)`;
}

function clearCroppedPreview() {
  el.videoViewport.style.width = '';
  el.videoViewport.style.height = '';
  el.video.style.maxWidth = '';
  el.video.style.maxHeight = '';
  el.video.style.width = '';
  el.video.style.height = '';
  el.video.style.transform = '';
}

function renderCropBox(syncResolutionInputs = true) {
  const { x, y, w, h } = state.crop;
  el.cropBox.style.left = `${x}%`;
  el.cropBox.style.top = `${y}%`;
  el.cropBox.style.width = `${w}%`;
  el.cropBox.style.height = `${h}%`;
  el.cropOverlay.style.setProperty('--crop-x', `${x}%`);
  el.cropOverlay.style.setProperty('--crop-y', `${y}%`);
  el.cropOverlay.style.setProperty('--crop-w', `${w}%`);
  el.cropOverlay.style.setProperty('--crop-h', `${h}%`);

  if (state.video && syncResolutionInputs) {
    const pxW = Math.max(2, Math.round((w / 100) * state.video.Width));
    const pxH = Math.max(2, Math.round((h / 100) * state.video.Height));
    if (document.activeElement !== el.cropWidthInput) el.cropWidthInput.value = String(pxW);
    if (document.activeElement !== el.cropHeightInput) el.cropHeightInput.value = String(pxH);
  }
}

function sanitizeDigits(inputEl) {
  inputEl.value = inputEl.value.replace(/[^0-9]/g, '');
}

el.cropWidthInput.addEventListener('input', () => sanitizeDigits(el.cropWidthInput));
el.cropHeightInput.addEventListener('input', () => sanitizeDigits(el.cropHeightInput));

function applyResolutionInputs() {
  if (!state.video || !state.video.Width || !state.video.Height) return;
  const reqW = parseInt(el.cropWidthInput.value, 10);
  const reqH = parseInt(el.cropHeightInput.value, 10);
  if (!Number.isFinite(reqW) && !Number.isFinite(reqH)) return;

  const targetW = clamp(Number.isFinite(reqW) ? reqW : Math.round((state.crop.w / 100) * state.video.Width), 2, state.video.Width);
  const targetH = clamp(Number.isFinite(reqH) ? reqH : Math.round((state.crop.h / 100) * state.video.Height), 2, state.video.Height);

  const wPct = (targetW / state.video.Width) * 100;
  const hPct = (targetH / state.video.Height) * 100;

  let xPct = state.crop.x;
  let yPct = state.crop.y;
  if (xPct + wPct > 100) xPct = Math.max(0, 100 - wPct);
  if (yPct + hPct > 100) yPct = Math.max(0, 100 - hPct);

  state.crop = { x: xPct, y: yPct, w: wPct, h: hPct };
  renderCropBox();
}

el.cropWidthInput.addEventListener('change', applyResolutionInputs);
el.cropHeightInput.addEventListener('change', applyResolutionInputs);

document.getElementById('btnResetCrop').onclick = () => {
  state.cropConfirmed = false;
  state.crop = { x: 0, y: 0, w: 100, h: 100 };
  clearCroppedPreview();
  renderCropBox();
  el.btnCropToggle.classList.toggle('active', state.cropEnabled);
};

document.getElementById('btnConfirmCrop').onclick = () => {
  if (!state.video) return;
  applyResolutionInputs();
  state.cropConfirmed = true;
  setCropEditorOpen(false);
  const pxW = Math.max(2, Math.round((state.crop.w / 100) * state.video.Width));
  const pxH = Math.max(2, Math.round((state.crop.h / 100) * state.video.Height));
  showToast(`Crop confirmed (${pxW} × ${pxH})`);
};

// Coalesced crop dragging so moving/resizing the crop box feels smooth at 60fps
let cropDrag = null;
let pendingCrop = null;
let cropRafId = null;

function queueCropRender(nextCrop) {
  pendingCrop = nextCrop;
  if (cropRafId != null) return;
  cropRafId = requestAnimationFrame(() => {
    cropRafId = null;
    if (!pendingCrop) return;
    state.crop = pendingCrop;
    pendingCrop = null;
    renderCropBox(false);
  });
}

el.cropBox.addEventListener('pointerdown', (e) => {
  e.preventDefault();
  e.stopPropagation();
  const handle = e.target.dataset.handle || 'move';
  const rect = el.cropOverlay.getBoundingClientRect();
  el.cropBox.setPointerCapture(e.pointerId);
  cropDrag = {
    handle,
    rect,
    startX: e.clientX,
    startY: e.clientY,
    orig: { ...state.crop }
  };
});

el.cropBox.addEventListener('pointermove', (e) => {
  if (!cropDrag) return;
  const samples = typeof e.getCoalescedEvents === 'function' ? e.getCoalescedEvents() : null;
  const pointer = samples && samples.length ? samples[samples.length - 1] : e;
  const dx = ((pointer.clientX - cropDrag.startX) / cropDrag.rect.width) * 100;
  const dy = ((pointer.clientY - cropDrag.startY) / cropDrag.rect.height) * 100;
  let { x, y, w, h } = cropDrag.orig;

  if (cropDrag.handle === 'move') {
    x = clamp(x + dx, 0, 100 - w);
    y = clamp(y + dy, 0, 100 - h);
  } else {
    if (cropDrag.handle.includes('e')) w = clamp(w + dx, 4, 100 - x);
    if (cropDrag.handle.includes('s')) h = clamp(h + dy, 4, 100 - y);
    if (cropDrag.handle.includes('w')) {
      const nx = clamp(x + dx, 0, x + w - 4);
      w += (x - nx);
      x = nx;
    }
    if (cropDrag.handle.includes('n')) {
      const ny = clamp(y + dy, 0, y + h - 4);
      h += (y - ny);
      y = ny;
    }
  }

  queueCropRender({ x, y, w, h });
});

const endCropDrag = () => {
  if (!cropDrag) return;
  if (pendingCrop) {
    state.crop = pendingCrop;
    pendingCrop = null;
  }
  renderCropBox();
  cropDrag = null;
};
el.cropBox.addEventListener('pointerup', endCropDrag);
el.cropBox.addEventListener('pointercancel', endCropDrag);

function getExportCropPayload() {
  if (!state.cropConfirmed || !state.video) return null;
  const { x, y, w, h } = state.crop;
  if (x <= 0.2 && y <= 0.2 && w >= 99.6 && h >= 99.6) return null;

  return {
    X: Math.round((x / 100) * state.video.Width),
    Y: Math.round((y / 100) * state.video.Height),
    Width: Math.max(2, Math.round((w / 100) * state.video.Width)),
    Height: Math.max(2, Math.round((h / 100) * state.video.Height))
  };
}

// ==========================================================================
// 7. SINGLE-TRACK TIMELINE
// ==========================================================================
const MIN_CLIP_SEC = 0.1;

function buildRuler(duration) {
  el.ruler.innerHTML = '';
  const tickCount = 7;
  const frag = document.createDocumentFragment();
  for (let i = 0; i <= tickCount; i++) {
    const pct = (i / tickCount) * 100;
    const sec = (i / tickCount) * duration;
    const span = document.createElement('span');
    span.className = 'ruler-tick';
    span.style.left = `${pct}%`;
    span.textContent = formatRuler(sec);
    frag.appendChild(span);
  }
  el.ruler.appendChild(frag);
}

function renderSelection() {
  const dur = state.duration || 1;
  const leftPct = (state.inTime / dur) * 100;
  const rightPct = (state.outTime / dur) * 100;

  el.selectionBar.style.left = `${leftPct}%`;
  el.selectionBar.style.width = `${Math.max(0.5, rightPct - leftPct)}%`;
  el.maskLeft.style.width = `${leftPct}%`;
  el.maskRight.style.width = `${100 - rightPct}%`;

  el.inTimeVal.textContent = formatTime(state.inTime);
  el.outTimeVal.textContent = formatTime(state.outTime);
  el.durationLabel.textContent = formatTime(Math.max(0, state.outTime - state.inTime));
}

function renderPlayhead(timeSec) {
  const width = el.track.clientWidth || 1;
  const ratio = clamp(timeSec / (state.duration || 1), 0, 1);
  el.playhead.style.transform = `translate3d(${ratio * width}px, 0, 0)`;
}

window.addEventListener('resize', () => {
  if (!state.video) return;
  renderPlayhead(el.video.currentTime);
  if (state.cropConfirmed && !state.cropEnabled) applyCroppedPreview();
});

let dragState = null;

el.track.addEventListener('pointerdown', (e) => {
  if (!state.video) return;
  const rect = el.track.getBoundingClientRect();
  const ratio = clamp((e.clientX - rect.left) / rect.width, 0, 1);
  const pointerSec = ratio * state.duration;

  let mode = 'scrub';
  if (e.target.closest('#handleLeft')) mode = 'left';
  else if (e.target.closest('#handleRight')) mode = 'right';
  else if (e.target.closest('#selectionBar')) mode = 'shift';

  el.track.setPointerCapture(e.pointerId);
  el.video.pause();

  if (mode === 'left') el.handleLeft.classList.add('dragging');
  if (mode === 'right') el.handleRight.classList.add('dragging');

  dragState = {
    mode,
    rect,
    startX: e.clientX,
    origIn: state.inTime,
    origOut: state.outTime
  };

  if (mode === 'scrub') {
    const clampedSec = clamp(pointerSec, state.inTime, state.outTime);
    scheduleVideoSeek(clampedSec);
  }
});

el.track.addEventListener('pointermove', (e) => {
  if (!dragState || !state.video) return;
  const { mode, rect, startX, origIn, origOut } = dragState;
  const ratio = clamp((e.clientX - rect.left) / rect.width, 0, 1);
  const pointerSec = ratio * state.duration;

  if (mode === 'scrub') {
    const clampedSec = clamp(pointerSec, state.inTime, state.outTime);
    scheduleVideoSeek(clampedSec);
  } else if (mode === 'left') {
    state.inTime = clamp(pointerSec, 0, state.outTime - MIN_CLIP_SEC);
    renderSelection();
    scheduleVideoSeek(state.inTime);
  } else if (mode === 'right') {
    state.outTime = clamp(pointerSec, state.inTime + MIN_CLIP_SEC, state.duration);
    renderSelection();
    scheduleVideoSeek(state.outTime);
  } else if (mode === 'shift') {
    const deltaSec = ((e.clientX - startX) / rect.width) * state.duration;
    const span = origOut - origIn;
    let nextIn = clamp(origIn + deltaSec, 0, state.duration - span);
    state.inTime = nextIn;
    state.outTime = nextIn + span;
    renderSelection();
    scheduleVideoSeek(state.inTime);
  }
});

const endDrag = () => {
  if (!dragState) return;
  el.handleLeft.classList.remove('dragging');
  el.handleRight.classList.remove('dragging');
  dragState = null;
  // Flush the final pointer position as soon as the current decode seek ends.
  scheduleSeekFlush(true);
};
el.track.addEventListener('pointerup', endDrag);
el.track.addEventListener('pointercancel', endDrag);

document.getElementById('btnSetIn').onclick = () => {
  if (!state.video) return;
  state.inTime = clamp(el.video.currentTime, 0, state.outTime - MIN_CLIP_SEC);
  renderSelection();
};

document.getElementById('btnSetOut').onclick = () => {
  if (!state.video) return;
  state.outTime = clamp(el.video.currentTime, state.inTime + MIN_CLIP_SEC, state.duration);
  renderSelection();
};

// ==========================================================================
// 8. COMPRESS TOGGLE & EXPORT ACTIONS
// ==========================================================================
el.btnCompress.onclick = () => {
  state.compress = !state.compress;
  el.btnCompress.classList.toggle('active', state.compress);
  el.btnCompress.setAttribute('aria-pressed', String(state.compress));
};

function triggerExport(saveAs) {
  if (!state.video) return;
  el.video.pause();
  const cropPayload = getExportCropPayload();
  const label = state.compress
    ? (cropPayload ? 'Cropping & compressing...' : 'Compressing clip...')
    : (cropPayload ? 'Cropping clip...' : 'Cutting...');
  showExportModal(label);

  post(saveAs ? 'media:exportAs' : 'media:export', {
    InputPath: state.video.FilePath,
    OutputPath: null,
    StartSeconds: state.inTime,
    EndSeconds: state.outTime,
    Compress: state.compress,
    Crop: cropPayload
  });
}

document.getElementById('btnCutNow').onclick = () => triggerExport(false);
document.getElementById('btnSaveAs').onclick = () => triggerExport(true);
document.getElementById('btnCancelExport').onclick = () => post('media:cancel');

// ==========================================================================
// 9. KEYBOARD SHORTCUTS
// ==========================================================================
window.addEventListener('keydown', (e) => {
  if (e.target.tagName === 'INPUT') {
    if (e.key === 'Enter' && (e.target === el.cropWidthInput || e.target === el.cropHeightInput)) {
      applyResolutionInputs();
      e.target.blur();
    }
    return;
  }

  if (e.ctrlKey && e.key.toLowerCase() === 'o') {
    e.preventDefault();
    post('media:browse');
    return;
  }
  if (!state.video) return;

  if (e.ctrlKey && e.key.toLowerCase() === 's') {
    e.preventDefault();
    triggerExport(false);
    return;
  }
  if (e.code === 'Space') { e.preventDefault(); togglePlay(); }
  else if (e.key === 'ArrowLeft') { e.preventDefault(); stepFrame(e.shiftKey ? -10 : -1); }
  else if (e.key === 'ArrowRight') { e.preventDefault(); stepFrame(e.shiftKey ? 10 : 1); }
  else if (e.key.toLowerCase() === 'i') document.getElementById('btnSetIn').click();
  else if (e.key.toLowerCase() === 'o') document.getElementById('btnSetOut').click();
  else if (e.key.toLowerCase() === 'p') el.btnLoopCut.click();
  else if (e.key.toLowerCase() === 'm') document.getElementById('btnMute').click();
  else if (e.key.toLowerCase() === 'c') el.btnCropToggle.click();
});

// ==========================================================================
// 10. C# HOST BRIDGE MESSAGES
// ==========================================================================
window.chrome?.webview?.addEventListener('message', (event) => {
  const { event: evt, data } = event.data;
  switch (evt) {
    case 'app:init':
      el.ffmpegBanner.classList.toggle('hidden', data.FfmpegReady);
      renderRecent(data.Recent || []);
      break;

    case 'recent:updated':
      renderRecent(data || []);
      break;

    case 'media:loading':
      el.loadingText.textContent = `Opening ${data.fileName}...`;
      el.loadingOverlay.classList.add('visible');
      break;

    case 'media:loaded':
      el.loadingOverlay.classList.remove('visible');
      loadVideoIntoWorkspace(data);
      break;

    case 'media:proxyReady':
      el.loadingOverlay.classList.remove('visible');
      if (state.video && data.PlayableUrl) {
        el.proxyPill.classList.remove('hidden');
        el.video.src = data.PlayableUrl;
        el.video.load();
      }
      break;

    case 'export:progress':
      el.exportStatus.textContent = data.Status;
      el.progressFill.style.transform = `scaleX(${clamp(data.Percent / 100, 0, 1)})`;
      break;

    case 'export:canceled':
      hideExportModal();
      break;

    case 'export:complete':
      hideExportModal();
      if (data.Success) {
        const meta = `${formatBytes(data.OutputSizeBytes)} · ${data.ElapsedSeconds.toFixed(1)}s`;
        showToast(`Saved cut (${meta})`, data.OutputPath);
      } else {
        showToast(data.ErrorMessage || 'Export failed.');
      }
      break;

    case 'app:error':
      el.loadingOverlay.classList.remove('visible');
      hideExportModal();
      showToast(data.message || 'An error occurred.');
      break;
  }
});

function renderRecent(items) {
  el.recentList.innerHTML = '';
  if (!items || items.length === 0) {
    el.recentStrip.classList.add('hidden');
    return;
  }
  el.recentStrip.classList.remove('hidden');
  items.slice(0, 4).forEach(item => {
    const btn = document.createElement('button');
    btn.className = 'recent-item';
    btn.textContent = item.Name;
    btn.onclick = () => post('media:openPath', item.Path);
    el.recentList.appendChild(btn);
  });
}

function showExportModal(text) {
  el.exportStatus.textContent = text;
  el.progressFill.style.transform = 'scaleX(0)';
  el.exportOverlay.classList.add('visible');
}

function hideExportModal() {
  el.exportOverlay.classList.remove('visible');
}

function showToast(message, revealPath = null) {
  el.toast.innerHTML = '';
  const span = document.createElement('span');
  span.textContent = message;
  el.toast.appendChild(span);

  if (revealPath) {
    const btn = document.createElement('button');
    btn.textContent = 'Show in Folder';
    btn.onclick = () => post('shell:reveal', revealPath);
    el.toast.appendChild(btn);
  }

  el.toast.classList.add('visible');
  clearTimeout(window._toastTimer);
  window._toastTimer = setTimeout(() => el.toast.classList.remove('visible'), 5500);
}

// ==========================================================================
// UTILITIES
// ==========================================================================
function clamp(v, min, max) {
  return Math.max(min, Math.min(max, v));
}

function formatTime(sec) {
  const s = Math.max(0, sec || 0);
  const hrs = Math.floor(s / 3600);
  const mins = Math.floor((s % 3600) / 60);
  const rem = (s % 60).toFixed(2).padStart(5, '0');
  if (hrs > 0) return `${hrs}:${String(mins).padStart(2, '0')}:${rem}`;
  return `${String(mins).padStart(2, '0')}:${rem}`;
}

function formatRuler(sec) {
  const s = Math.round(Math.max(0, sec || 0));
  const mins = Math.floor(s / 60);
  const rem = s % 60;
  return `${String(mins).padStart(2, '0')}:${String(rem).padStart(2, '0')}`;
}

function formatBytes(bytes) {
  if (!bytes) return '0 B';
  const units = ['B', 'KB', 'MB', 'GB'];
  const i = Math.min(units.length - 1, Math.floor(Math.log(bytes) / Math.log(1024)));
  return `${(bytes / Math.pow(1024, i)).toFixed(1)} ${units[i]}`;
}
