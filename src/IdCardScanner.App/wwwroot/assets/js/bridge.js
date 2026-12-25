/* ============================================================
   BRIDGE — the only channel between the UI and the .NET host
   ------------------------------------------------------------
   WebView2 exposes window.chrome.webview.postMessage / message events.
   This file wraps them in a tiny promise-based RPC:

     idBridge.call('job.save', {})            -> Promise<data>
     idBridge.on('scan', progress => { ... }) -> subscribe to host events

   Outbound (UI -> host):  { id, method, params }
   Inbound  (host -> UI):  { id, ok: true,  data }
                           { id, ok: false, error: { code, message } }
                           { event: 'scan', data: ScanProgress }

   The host (Bridge.cs) only accepts an explicit allowlist of methods and
   validates every parameter in C#. Errors reject with an Error whose .code
   carries the machine-readable reason (e.g. NEEDS_CONFIRM, CANCELLED).
   ============================================================ */
(function () {
  'use strict';

  var pending = new Map();      // request id -> { resolve, reject, timer }
  var listeners = new Map();    // event name -> [handler]
  var seq = 0;
  var attached = false;
  var attachWaiters = [];

  function onMessage(ev) {
    var msg = ev && ev.data;
    if (typeof msg === 'string') {
      try { msg = JSON.parse(msg); } catch (e) { return; }
    }
    if (!msg || typeof msg !== 'object') return;

    // Host-pushed event (e.g. scan progress).
    if (msg.event) {
      var list = listeners.get(msg.event) || [];
      for (var i = 0; i < list.length; i++) {
        try { list[i](msg.data); } catch (err) { console.error('event handler failed', err); }
      }
      return;
    }

    // Response to a call().
    if (msg.id && pending.has(msg.id)) {
      var p = pending.get(msg.id);
      pending.delete(msg.id);
      clearTimeout(p.timer);
      if (msg.ok) {
        p.resolve(msg.data);
      } else {
        var info = msg.error || {};
        var error = new Error(info.message || 'The request failed.');
        error.code = info.code || 'ERROR';
        p.reject(error);
      }
    }
  }

  function attach() {
    if (attached) return true;
    if (!window.chrome || !window.chrome.webview) return false;
    window.chrome.webview.addEventListener('message', onMessage);
    attached = true;
    attachWaiters.splice(0).forEach(function (fn) { fn(true); });
    return true;
  }

  // The WebView2 script host is normally present before page scripts run; if it is
  // not (e.g. the page was opened in a normal browser), wait briefly and then fail.
  function whenAttached() {
    return new Promise(function (resolve, reject) {
      if (attach()) return resolve(true);
      var tries = 0;
      var timer = setInterval(function () {
        if (attach()) { clearInterval(timer); return resolve(true); }
        if (++tries > 50) {
          clearInterval(timer);
          var err = new Error('The desktop host is not available. Open Scanify through the installed app, not a web browser.');
          err.code = 'NO_HOST';
          reject(err);
        }
      }, 100);
    });
  }

  attach();

  function call(method, params) {
    return whenAttached().then(function () {
      return new Promise(function (resolve, reject) {
        var id = 'r' + (++seq);
        // Scanning / discovery can take a while on real hardware; most calls answer in milliseconds.
        var timeoutMs = method === 'scan.start' || method === 'print.exportPdf' || method === 'app.bootstrap' || method === 'scanner.status' ? 180000 : 30000;
        var timer = setTimeout(function () {
          if (pending.has(id)) {
            pending.delete(id);
            var err = new Error('The desktop host did not respond in time.');
            err.code = 'TIMEOUT';
            reject(err);
          }
        }, timeoutMs);
        pending.set(id, { resolve: resolve, reject: reject, timer: timer });
        try {
          window.chrome.webview.postMessage({ id: id, method: method, params: params || {} });
        } catch (err) {
          pending.delete(id);
          clearTimeout(timer);
          reject(err);
        }
      });
    });
  }

  function on(name, handler) {
    if (!listeners.has(name)) listeners.set(name, []);
    listeners.get(name).push(handler);
    return function () {
      var list = listeners.get(name) || [];
      var idx = list.indexOf(handler);
      if (idx >= 0) list.splice(idx, 1);
    };
  }

  window.idBridge = { call: call, on: on };
})();
