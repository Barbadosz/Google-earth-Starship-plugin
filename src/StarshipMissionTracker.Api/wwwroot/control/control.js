// Local simulation control page (N-34). Vanilla JS, no dependencies, offline.
(function () {
  'use strict';

  var PRESETS = [0.1, 0.25, 0.5, 1, 2, 5, 10, 20, 50, 100];
  var POLL_MS = 1000;
  var LIVE_REFRESH_S = 0.5; // Google Earth live KML refresh interval (default NetworkLinks:LiveRefreshSeconds)
  var API = '/api/simulation';
  var MISSIONS_API = '/api/missions';

  function $(id) { return document.getElementById(id); }
  var el = {
    status: $('status-line'), state: $('f-state'), mission: $('f-mission'),
    t: $('f-t'), utc: $('f-utc'), speedFact: $('f-speed'), badge: $('badge-paused'),
    slider: $('speed'), label: $('speed-label'), hint: $('jump-hint'),
    pause: $('btn-pause'), start: $('btn-start'), stop: $('btn-stop'),
    mission_in: $('in-mission'), countdown: $('in-countdown'), error: $('error-line')
  };

  var lastState = null;
  var lastAnnounced = '';
  var lastStatus = null;
  var busy = false; // a mission switch is in progress
  var generation = 0; // bumped around every mission switch: older poll responses are stale
  var missions = null; // last successfully loaded list (null = never loaded)
  var selectedCode = ''; // mission the server has selected
  var listedKey = null; // what the drop-down currently lists
  var missionsError = ''; // list error shown in the error line

  function fmtSpeed(v) { return String(v); }

  function speedText(v) {
    return v === 1 ? '1× = real time' : fmtSpeed(v) + '×';
  }

  function updateSpeedLabel(v) {
    el.label.textContent = speedText(v);
    el.slider.setAttribute('aria-valuetext', fmtSpeed(v) + ' times real time');
    el.hint.textContent = 'At ' + fmtSpeed(v) + '× the vehicle moves about ' +
      fmtSpeed(Math.round(v * LIVE_REFRESH_S * 100) / 100) + ' s of flight per ' +
      LIVE_REFRESH_S + ' s refresh.';
  }

  function nearestPreset(v) {
    var best = 0;
    for (var i = 1; i < PRESETS.length; i++) {
      if (Math.abs(PRESETS[i] - v) < Math.abs(PRESETS[best] - v)) best = i;
    }
    return best;
  }

  function fmtOffset(sec) {
    if (typeof sec !== 'number' || !isFinite(sec)) return '-';
    var sign = sec < 0 ? 'T-' : 'T+';
    var s = Math.floor(Math.abs(sec));
    var p = function (n) { return (n < 10 ? '0' : '') + n; };
    return sign + p(Math.floor(s / 3600)) + ':' + p(Math.floor(s / 60) % 60) + ':' + p(s % 60);
  }

  function showError(msg) { el.error.textContent = msg || ''; }

  function announce(text) {
    if (text !== lastAnnounced) { el.status.textContent = text; lastAnnounced = text; }
  }

  // Date of the real plan; the demo placeholder (year 2099 and later) has none.
  function missionLabel(m) {
    var date = String(m.plannedLaunchTimeUtc || '').slice(0, 10);
    if (!date || parseInt(date, 10) >= 2099) date = 'no date';
    return date + ' – ' + (m.name || m.missionCode);
  }

  function addOption(value, text) {
    var option = document.createElement('option');
    option.value = value;
    option.textContent = text;
    el.mission_in.appendChild(option);
  }

  function stateOf(st) { return String((st && st.state) || '').toLowerCase(); }

  // A run (or a completed one) decides the current mission, else the server's selection.
  function currentMission() {
    var state = stateOf(lastStatus);
    return state && state !== 'idle' && lastStatus.mission ? lastStatus.mission : selectedCode;
  }

  function updateMissionControls() {
    var state = stateOf(lastStatus);
    el.mission_in.disabled = busy || !missions || missions.length === 0;
    el.start.disabled = busy || state === 'running' || state === 'countdown' || !el.mission_in.value;
  }

  // Never touches a focused drop-down: an open list or keyboard browsing must not be disturbed.
  function syncMissions() {
    if (!missions || (document.activeElement === el.mission_in && !el.mission_in.disabled)) return;
    var key = JSON.stringify(missions.map(function (m) { return [m.missionCode, missionLabel(m)]; }));
    if (key !== listedKey) {
      listedKey = key;
      el.mission_in.textContent = '';
      if (missions.length === 0) addOption('', 'No missions');
      missions.forEach(function (m) { addOption(m.missionCode, missionLabel(m)); });
    }
    var current = currentMission();
    if (current) el.mission_in.value = current;
  }

  function render(st) {
    lastStatus = st;
    var state = String(st.state || '').toLowerCase();
    var running = state === 'running', countdown = state === 'countdown';
    var active = running || countdown;

    el.state.textContent = st.state || '-';
    el.mission.textContent = st.mission || '-';
    el.t.textContent = active || state === 'completed' ? fmtOffset(st.missionOffsetSeconds) : '-';
    el.utc.textContent = st.launchTimeUtc && typeof st.missionOffsetSeconds === 'number'
      ? new Date(Date.parse(st.launchTimeUtc) + st.missionOffsetSeconds * 1000).toISOString().slice(0, 19) + 'Z'
      : '-';
    el.speedFact.textContent = typeof st.speed === 'number' ? speedText(st.speed) : '-';
    el.badge.hidden = !st.paused;

    el.slider.disabled = !active;
    el.pause.disabled = !(running || st.paused);
    el.pause.textContent = st.paused ? 'Resume' : 'Pause';
    el.stop.disabled = !active;
    syncMissions();
    updateMissionControls();

    if (typeof st.speed === 'number' && document.activeElement !== el.slider) {
      el.slider.value = nearestPreset(st.speed);
      updateSpeedLabel(PRESETS[el.slider.value]);
    }

    var text;
    if (countdown) text = 'Countdown: ' + fmtOffset(st.missionOffsetSeconds);
    else if (running) text = st.paused ? 'Paused' : 'Running';
    else if (state === 'completed') text = 'Flight complete – Start to replay';
    else text = 'No simulation running – Start' + (st.reason ? ' (' + st.reason + ')' : '');
    // Announce only state changes, not the per-second T+ updates.
    var key = state + '|' + !!st.paused;
    if (key !== lastState) { lastState = key; announce(text); }
  }

  function readError(resp) {
    return resp.text().then(function (body) {
      var detail = '';
      try {
        var j = JSON.parse(body);
        detail = j.reason || j.detail || j.title || j.error || '';
      } catch (e) { detail = body.slice(0, 200); }
      var base = {
        400: 'Invalid request',
        403: 'Only allowed from this computer',
        404: 'Not found',
        409: 'Not possible in the current state',
        415: 'Unsupported content type'
      }[resp.status] || ('Server error ' + resp.status);
      return base + (detail ? ': ' + detail : '') + ' (HTTP ' + resp.status + ')';
    });
  }

  function request(method, url, body) {
    var opts = { method: method, headers: { 'Accept': 'application/json' } };
    if (method !== 'GET') opts.headers['Content-Type'] = 'application/json';
    if (body !== undefined) opts.body = JSON.stringify(body);
    return fetch(url, opts).then(function (resp) {
      if (!resp.ok) return readError(resp).then(function (m) { throw new Error(m); });
      return resp.json();
    });
  }

  function call(method, path, body) { return request(method, API + path, body); }

  function act(promise) {
    var g = generation;
    // An answer that arrives around a mission switch is stale; its errors are still shown.
    return promise.then(function (st) { if (g === generation) { showError(''); render(st); } })
      .catch(function (e) { showError(e.message || 'Request failed'); });
  }

  function loadMissions() {
    var g = generation;
    request('GET', MISSIONS_API).then(function (list) {
      // Without missions there is no selection to ask for (the server answers 404).
      var selected = list.length ? request('GET', MISSIONS_API + '/selected') : Promise.resolve(null);
      return selected.then(function (mission) {
        if (g !== generation) return;
        missions = list;
        selectedCode = mission ? mission.missionCode : '';
        if (missionsError && el.error.textContent === missionsError) showError('');
        missionsError = '';
        syncMissions();
        updateMissionControls();
      });
    }).catch(function (e) {
      if (g !== generation) return;
      // Server down: the status line already says so.
      if (e.message === 'Failed to fetch') return;
      // Keep the last list; the next poll retries.
      var message = 'Could not load missions: ' + (e.message || 'request failed');
      if (message !== missionsError) console.warn(message);
      missionsError = message;
      showError(message);
    });
  }

  function pollStatus() {
    var g = generation;
    request('GET', API)
      .then(function (st) { if (g === generation) render(st); })
      .catch(function (e) {
        if (g !== generation) return;
        lastState = null;
        announce('Server not reachable – retrying');
        if (e.message !== 'Failed to fetch') showError(e.message);
      });
  }

  function poll() {
    if (document.hidden || busy) return;
    pollStatus();
    loadMissions();
  }

  // Switching the mission stops any run on the server; the user presses Start afterwards (no confirm dialog).
  function selectMission() {
    var code = el.mission_in.value;
    var previous = currentMission();
    var hadFocus = document.activeElement === el.mission_in;
    busy = true;
    generation++;
    showError('');
    updateMissionControls();
    el.stop.disabled = el.pause.disabled = el.slider.disabled = true;
    lastAnnounced = '';
    announce('Switching mission…');

    function done() {
      busy = false;
      generation++;
      if (lastStatus) render(lastStatus);
      updateMissionControls();
      // Disabling dropped the focus; give it back to a keyboard user who has not moved elsewhere.
      if (hadFocus && document.activeElement === document.body) el.mission_in.focus();
    }

    request('PUT', MISSIONS_API + '/selected', { mission: code })
      .then(function (mission) {
        selectedCode = mission.missionCode;
        console.info('Mission changed: ' + previous + ' -> ' + selectedCode);
        return request('GET', API).then(function (st) { lastStatus = st; }, function (e) {
          console.warn('Status after mission change not available: ' + e.message);
          lastStatus = null; // the next poll brings it
        });
      })
      .then(function () {
        done();
        el.mission_in.value = selectedCode;
        updateMissionControls();
        lastState = 'idle|false'; // keeps the next idle status from overwriting this message
        announce('Mission changed – press Start');
      }, function (e) {
        el.mission_in.value = previous;
        done();
        lastState = null;
        announce('Mission not changed');
        showError(e.message || 'Request failed');
        console.warn('Mission change to ' + code + ' failed: ' + e.message);
        poll();
      });
  }

  el.slider.addEventListener('input', function () { updateSpeedLabel(PRESETS[el.slider.value]); });
  el.slider.addEventListener('change', function () {
    act(call('PUT', '/speed', { speed: PRESETS[el.slider.value] }));
  });
  el.pause.addEventListener('click', function () {
    act(call('POST', el.badge.hidden ? '/pause' : '/resume', {}));
  });
  el.start.addEventListener('click', function () {
    var cd = parseInt(el.countdown.value, 10);
    act(call('POST', '/start', {
      mission: el.mission_in.value,
      speed: PRESETS[el.slider.value],
      countdownSeconds: isNaN(cd) ? 10 : cd
    }));
  });
  el.stop.addEventListener('click', function () { act(call('POST', '/stop', {})); });
  el.mission_in.addEventListener('change', selectMission);

  updateSpeedLabel(PRESETS[el.slider.value]);
  poll();
  setInterval(poll, POLL_MS);
  document.addEventListener('visibilitychange', poll);
})();
