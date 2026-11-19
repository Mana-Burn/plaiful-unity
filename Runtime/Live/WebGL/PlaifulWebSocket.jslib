// Plaiful SDK: the live socket in a WebGL player, over the browser's own WebSocket.
// The C# side is WebGLWebSocketTransport. Every event answers through the one registered callback:
// callback(socketId, kind, utf8 text) with kind 0 = open, 1 = message, 2 = close ("code reason"), 3 = error;
// the C# side frees the string with PlaifulWS_Free.
var PlaifulWebSocketLib = {
  $PWS: {
    sockets: {},
    callback: 0,
    str: function (s) {
      if (s === null || s === undefined) return 0;
      var n = lengthBytesUTF8(s) + 1;
      var p = _malloc(n);
      stringToUTF8(s, p, n);
      return p;
    },
    emit: function (id, kind, text) {
      if (!PWS.callback) return;
      {{{ makeDynCall('viii', 'PWS.callback') }}}(id, kind, PWS.str(text));
    }
  },

  PlaifulWS_SetCallback: function (callback) {
    PWS.callback = callback;
  },

  PlaifulWS_Connect: function (id, url) {
    var u = UTF8ToString(url);
    var ws;
    try {
      ws = new WebSocket(u);
    } catch (e) {
      PWS.emit(id, 3, (e && e.message) || String(e));
      PWS.emit(id, 2, 'not opened');
      return;
    }
    PWS.sockets[id] = ws;
    ws.onopen = function () { PWS.emit(id, 0, null); };
    ws.onmessage = function (ev) {
      if (typeof ev.data === 'string') PWS.emit(id, 1, ev.data);
    };
    ws.onerror = function () { PWS.emit(id, 3, 'WebSocket error'); };
    ws.onclose = function (ev) {
      delete PWS.sockets[id];
      PWS.emit(id, 2, String(ev.code) + (ev.reason ? ' ' + ev.reason : ''));
    };
  },

  PlaifulWS_Send: function (id, text) {
    var ws = PWS.sockets[id];
    if (!ws || ws.readyState !== 1) return 0;
    try {
      ws.send(UTF8ToString(text));
      return 1;
    } catch (e) {
      return 0;
    }
  },

  PlaifulWS_Close: function (id) {
    var ws = PWS.sockets[id];
    if (!ws) return;
    delete PWS.sockets[id];
    ws.onopen = ws.onmessage = ws.onerror = ws.onclose = null;
    try { ws.close(1000, 'client closed'); } catch (e) { }
  },

  PlaifulWS_Free: function (ptr) {
    _free(ptr);
  }
};

autoAddDeps(PlaifulWebSocketLib, '$PWS');
mergeInto(LibraryManager.library, PlaifulWebSocketLib);
