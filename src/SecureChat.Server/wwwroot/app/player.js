(() => {
  const $ = (id) => document.getElementById(id);
  const video = $('detachedVideo');
  const message = $('playerMessage');
  const titleEl = $('playerTitle');
  const seek = $('pcSeek');
  const rates = [0.5, 1, 1.25, 1.5, 2];

  function formatTime(seconds) {
    const value = Number.isFinite(seconds) && seconds > 0 ? Math.floor(seconds) : 0;
    return `${Math.floor(value / 60)}:${String(value % 60).padStart(2, '0')}`;
  }

  function updateUi() {
    const duration = Number.isFinite(video.duration) && video.duration > 0 ? video.duration : 0;
    const current = Number.isFinite(video.currentTime) ? video.currentTime : 0;
    $('pcCur').textContent = formatTime(current);
    $('pcDur').textContent = '-' + formatTime(Math.max(0, duration - current));
    if (document.activeElement !== seek) {
      seek.value = duration > 0 ? String(Math.round(current / duration * 1000)) : '0';
    }
    const paused = video.paused || video.ended;
    $('pcPlay').textContent = paused ? '▶' : '❚❚';
    $('pcPlay').setAttribute('aria-label', paused ? 'Воспроизвести' : 'Пауза');
    $('pcMute').textContent = video.muted || video.volume === 0 ? '🔇' : '🔊';
    $('pcVol').value = String(video.muted ? 0 : video.volume);
    $('pcSpeed').textContent = String(video.playbackRate || 1).replace('.', ',') + '×';
  }

  function togglePlay() {
    if (!video.getAttribute('src')) return;
    if (video.paused || video.ended) video.play().catch(() => {});
    else video.pause();
  }

  function load(data) {
    if (!data || typeof data.url !== 'string' || !data.url) return;
    const title = typeof data.title === 'string' && data.title.trim() ? data.title.trim() : 'Видео';
    const brand = typeof data.brand === 'string' && data.brand.trim() ? data.brand.trim() : 'SecureChat';
    titleEl.textContent = title;
    document.title = `${title} — ${brand}`;
    try { video.pause(); } catch { /* ignore */ }
    video.removeAttribute('src');
    video.src = data.url;
    video.load();
    message.textContent = 'Загрузка видео…';
    message.hidden = false;
    const startAt = Number(data.startTime) || 0;
    const applyStart = () => {
      if (startAt > 0 && Number.isFinite(video.duration) && startAt < video.duration) {
        try { video.currentTime = startAt; } catch { /* ignore */ }
      }
    };
    video.addEventListener('loadedmetadata', applyStart, { once: true });
    const autoplay = data.autoplay !== false;
    if (autoplay) {
      video.play().catch(() => {
        message.textContent = 'Нажмите ▶ для воспроизведения';
        message.hidden = false;
      });
    }
    updateUi();
  }

  video.addEventListener('loadedmetadata', updateUi);
  video.addEventListener('loadeddata', () => { message.hidden = true; });
  video.addEventListener('canplay', () => { message.hidden = true; });
  video.addEventListener('durationchange', updateUi);
  video.addEventListener('timeupdate', updateUi);
  video.addEventListener('seeking', updateUi);
  video.addEventListener('seeked', updateUi);
  video.addEventListener('play', updateUi);
  video.addEventListener('pause', updateUi);
  video.addEventListener('ended', updateUi);
  video.addEventListener('volumechange', updateUi);
  video.addEventListener('click', togglePlay);
  video.addEventListener('error', () => {
    message.textContent = 'Не удалось воспроизвести видео.';
    message.hidden = false;
  });

  $('pcPlay').addEventListener('click', togglePlay);
  $('pcMute').addEventListener('click', () => {
    video.muted = !video.muted;
    if (!video.muted && video.volume === 0) video.volume = 0.6;
    updateUi();
  });
  $('pcVol').addEventListener('input', () => {
    video.volume = Math.max(0, Math.min(1, Number($('pcVol').value)));
    if (video.volume > 0) video.muted = false;
    try { localStorage.setItem('scweb.video.volume', String(video.volume)); } catch { /* ignore */ }
    updateUi();
  });
  $('pcSpeed').addEventListener('click', () => {
    const current = Number(video.playbackRate) || 1;
    const index = rates.findIndex((rate) => Math.abs(rate - current) < 0.01);
    video.playbackRate = rates[(index + 1) % rates.length];
    updateUi();
  });
  seek.addEventListener('input', () => {
    const duration = Number.isFinite(video.duration) && video.duration > 0 ? video.duration : 0;
    if (duration > 0) {
      video.currentTime = Number(seek.value) / 1000 * duration;
      updateUi();
    }
  });
  $('pcFull').addEventListener('click', () => {
    if (document.fullscreenElement) {
      document.exitFullscreen().catch(() => {});
    } else if (document.documentElement.requestFullscreen) {
      document.documentElement.requestFullscreen().catch(() => {});
    } else if (video.webkitEnterFullscreen) {
      video.webkitEnterFullscreen();
    }
  });
  if (!document.pictureInPictureEnabled || typeof video.requestPictureInPicture !== 'function') {
    $('pcPip').hidden = true;
  } else {
    $('pcPip').addEventListener('click', () => {
      if (document.pictureInPictureElement) document.exitPictureInPicture().catch(() => {});
      else video.requestPictureInPicture().catch(() => {});
    });
  }
  $('playerClose').addEventListener('click', () => {
    try { video.pause(); } catch { /* ignore */ }
    window.close();
  });

  document.addEventListener('keydown', (event) => {
    if (event.key === 'Escape') {
      event.preventDefault();
      window.close();
    } else if (event.code === 'Space') {
      event.preventDefault();
      togglePlay();
    } else if (event.code === 'ArrowLeft') {
      video.currentTime = Math.max(0, video.currentTime - 5);
    } else if (event.code === 'ArrowRight') {
      const max = Number.isFinite(video.duration) ? video.duration : video.currentTime + 5;
      video.currentTime = Math.min(max, video.currentTime + 5);
    }
  });

  try {
    const saved = Number(localStorage.getItem('scweb.video.volume'));
    if (Number.isFinite(saved) && saved >= 0 && saved <= 1) video.volume = saved;
  } catch { /* ignore */ }

  window.addEventListener('message', (event) => {
    if (event.origin !== window.location.origin) return;
    const data = event.data || {};
    if (data.type === 'sc-player-load') load(data);
    else if (data.type === 'sc-player-ping') notifyReady();
  });

  function notifyReady() {
    if (!window.opener) return;
    try { window.opener.postMessage({ type: 'sc-player-ready' }, window.location.origin); } catch { /* ignore */ }
  }

  notifyReady();
  window.addEventListener('focus', notifyReady);
})();
