// Plaiful SDK: the WebGL player's sign-in, through the Firebase JS SDK (loaded from gstatic on first use).
// The C# side is FirebaseJsAuth. Every call answers once through the registered callback:
// callback(requestId, ok (1|0), utf8 JSON or token) ; the C# side frees the string with PlaifulFirebase_Free.
var PlaifulFirebaseLib = {
  $PF: {
    state: null,
    callback: 0,
    str: function (s) {
      var n = lengthBytesUTF8(s) + 1;
      var p = _malloc(n);
      stringToUTF8(s, p, n);
      return p;
    },
    done: function (id, ok, value) {
      var text = typeof value === 'string' ? value : JSON.stringify(value === undefined ? null : value);
      {{{ makeDynCall('viii', 'PF.callback') }}}(id, ok ? 1 : 0, PF.str(text));
    },
    fail: function (id, e) {
      PF.done(id, false, { code: (e && e.code) || 'auth/unknown', message: (e && e.message) || String(e) });
    },
    user: function (u) {
      if (!u) return null;
      var providers = [];
      (u.providerData || []).forEach(function (p) { if (p && p.providerId) providers.push(p.providerId); });
      return { uid: u.uid, isAnonymous: !!u.isAnonymous, email: u.email || null, emailVerified: !!u.emailVerified, displayName: u.displayName || null, providers: providers };
    },
    ready: function (id) {
      if (PF.state) return true;
      PF.fail(id, { code: 'plaiful/not-initialized', message: 'Firebase JS sign-in was used before it was initialized.' });
      return false;
    },
    provider: function (m, providerId) {
      if (providerId === 'google.com') {
        var g = new m.GoogleAuthProvider();
        g.setCustomParameters({ prompt: 'select_account' });
        return g;
      }
      return new m.OAuthProvider(providerId);
    },
    popup: function (id, start) {
      var ok = function (r) { PF.done(id, true, PF.user(r.user)); };
      start().then(ok).catch(function (e) {
        if (!e || e.code !== 'auth/popup-blocked') { PF.fail(id, e); return; }
        // The browser blocked the popup (it wasn't opened inside a click): open it on the player's next click.
        console.warn('[Plaiful] The sign-in popup was blocked; it opens on your next click.');
        var once = function () {
          document.removeEventListener('pointerup', once, true);
          start().then(ok).catch(function (e2) { PF.fail(id, e2); });
        };
        document.addEventListener('pointerup', once, true);
      });
    }
  },

  PlaifulFirebase_Init: function (configJson, callback, id) {
    PF.callback = callback;
    var cfg = JSON.parse(UTF8ToString(configJson));
    if (PF.state) { PF.done(id, true, PF.user(PF.state.auth.currentUser)); return; }
    // import() through a Function so no build step has to parse it.
    var load = new Function('u', 'return import(u)');
    var base = 'https://www.gstatic.com/firebasejs/' + (cfg.sdkVersion || '10.14.1') + '/';
    Promise.all([load(base + 'firebase-app.js'), load(base + 'firebase-auth.js')]).then(function (mods) {
      var appMod = mods[0];
      var m = mods[1];
      var name = 'plaiful-' + cfg.projectId;
      var app = null;
      appMod.getApps().forEach(function (a) { if (a.name === name) app = a; });
      if (!app) app = appMod.initializeApp({ apiKey: cfg.apiKey, authDomain: cfg.authDomain, projectId: cfg.projectId }, name);
      var auth;
      try {
        auth = m.initializeAuth(app, { persistence: [m.indexedDBLocalPersistence, m.browserLocalPersistence], popupRedirectResolver: m.browserPopupRedirectResolver });
      } catch (e) {
        auth = m.getAuth(app);
      }
      PF.state = { auth: auth, m: m };
      var first = true;
      m.onAuthStateChanged(auth, function (u) {
        if (!first) return;
        first = false;
        PF.done(id, true, PF.user(u));
      }, function (e) { if (first) { first = false; PF.fail(id, e); } });
    }).catch(function (e) { PF.fail(id, e); });
  },

  PlaifulFirebase_GetIdToken: function (force, id) {
    if (!PF.ready(id)) return;
    var u = PF.state.auth.currentUser;
    if (!u) { PF.done(id, true, ''); return; }
    u.getIdToken(!!force).then(function (t) { PF.done(id, true, t); }).catch(function (e) { PF.fail(id, e); });
  },

  PlaifulFirebase_SignInAnonymously: function (id) {
    if (!PF.ready(id)) return;
    PF.state.m.signInAnonymously(PF.state.auth).then(function (r) { PF.done(id, true, PF.user(r.user)); }).catch(function (e) { PF.fail(id, e); });
  },

  PlaifulFirebase_LinkWithPopup: function (providerId, id) {
    if (!PF.ready(id)) return;
    var m = PF.state.m;
    var auth = PF.state.auth;
    var p = PF.provider(m, UTF8ToString(providerId));
    if (!auth.currentUser) { PF.fail(id, { code: 'auth/no-current-user', message: 'Nobody is signed in to link an account to.' }); return; }
    PF.popup(id, function () { return m.linkWithPopup(auth.currentUser, p); });
  },

  PlaifulFirebase_SignInWithPopup: function (providerId, id) {
    if (!PF.ready(id)) return;
    var m = PF.state.m;
    var auth = PF.state.auth;
    var p = PF.provider(m, UTF8ToString(providerId));
    PF.popup(id, function () { return m.signInWithPopup(auth, p); });
  },

  PlaifulFirebase_Credential: function (link, providerId, idToken, accessToken, nonce, id) {
    if (!PF.ready(id)) return;
    var m = PF.state.m;
    var auth = PF.state.auth;
    var pid = UTF8ToString(providerId);
    var it = idToken ? UTF8ToString(idToken) : null;
    var at = accessToken ? UTF8ToString(accessToken) : null;
    var rn = nonce ? UTF8ToString(nonce) : null;
    var cred = pid === 'google.com'
      ? m.GoogleAuthProvider.credential(it, at)
      : new m.OAuthProvider(pid).credential({ idToken: it || undefined, accessToken: at || undefined, rawNonce: rn || undefined });
    var run = link
      ? (auth.currentUser ? m.linkWithCredential(auth.currentUser, cred) : Promise.reject({ code: 'auth/no-current-user', message: 'Nobody is signed in to link an account to.' }))
      : m.signInWithCredential(auth, cred);
    run.then(function (r) { PF.done(id, true, PF.user(r.user)); }).catch(function (e) { PF.fail(id, e); });
  },

  PlaifulFirebase_SignOut: function (id) {
    if (!PF.ready(id)) return;
    PF.state.m.signOut(PF.state.auth).then(function () { PF.done(id, true, null); }).catch(function (e) { PF.fail(id, e); });
  },

  PlaifulFirebase_Free: function (ptr) {
    _free(ptr);
  }
};

autoAddDeps(PlaifulFirebaseLib, '$PF');
mergeInto(LibraryManager.library, PlaifulFirebaseLib);
