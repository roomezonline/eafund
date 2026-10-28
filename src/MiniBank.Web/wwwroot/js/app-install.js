// PWA install helper.
// Captures the browser install event and exposes helpers used by the banner and
// the install dialog. prompt() must run inside the real click handler, otherwise
// the browser drops the user gesture and nothing happens.
(function () {
    let deferredPrompt = null;
    const bridges = { banner: null, dialog: null };

    function notify(owner, method, arg) {
        const ref = bridges[owner];
        if (!ref) return;
        try {
            const pending = ref.invokeMethodAsync(method, arg === undefined ? null : arg);
            if (pending && typeof pending.catch === 'function') pending.catch(function () { });
        } catch (e) { }
    }

    function notifyAll(method, arg) {
        notify('banner', method, arg);
        notify('dialog', method, arg);
    }

    function isStandalone() {
        return window.matchMedia('(display-mode: standalone)').matches ||
            window.matchMedia('(display-mode: minimal-ui)').matches ||
            window.navigator.standalone === true ||
            document.referrer.includes('android-app://');
    }

    function isIOS() {
        const ua = navigator.userAgent || '';
        return /iPad|iPhone|iPod/i.test(ua) || (/Macintosh/i.test(ua) && 'ontouchend' in document);
    }

    function isAndroid() {
        return /Android/i.test(navigator.userAgent || '');
    }

    function isWebView() {
        const ua = navigator.userAgent || '';
        return /(^|[\s;])wv([\s;)]|$)|WebView|FBAN|FBAV|Instagram|Line\/|Bale/i.test(ua);
    }

    function isHttps() {
        return location.protocol === 'https:' ||
            location.hostname === 'localhost' ||
            location.hostname === '127.0.0.1';
    }

    function clickHidden(id) {
        if (!id) return false;
        const el = document.getElementById(id);
        if (!el) return false;
        el.click();
        return true;
    }

    window.addEventListener('beforeinstallprompt', function (e) {
        e.preventDefault();
        deferredPrompt = e;
        notify('dialog', 'OnBeforeInstallPrompt');
    });

    window.addEventListener('appinstalled', function () {
        deferredPrompt = null;
        try { localStorage.setItem('pwa-installed', 'true'); } catch (e) { }
        notifyAll('OnAppInstalled');
    });

    window.appInstall = {
        isStandalone: isStandalone,
        isIOS: isIOS,
        isAndroid: isAndroid,
        isWebView: isWebView,
        isHttps: isHttps,
        canInstall: function () { return !!deferredPrompt; },
        setBridge: function (owner, ref) {
            if (owner in bridges) bridges[owner] = ref;
        },
        // Direct-gesture prompt. Returns 'prompted' when the browser dialog opened.
        prompt: function (owner) {
            if (!deferredPrompt) return 'unavailable';

            const event = deferredPrompt;
            deferredPrompt = null;
            try {
                const promptResult = event.prompt();
                if (promptResult && typeof promptResult.catch === 'function') {
                    promptResult.catch(function (err) {
                        console.warn('Install prompt rejected', err);
                        notify(owner || 'dialog', 'OnInstallOutcome', 'failed');
                    });
                }
            } catch (err) {
                console.warn('Install prompt failed', err);
                return 'failed';
            }

            event.userChoice.then(function (choice) {
                const outcome = choice && choice.outcome === 'accepted' ? 'accepted' : 'dismissed';
                if (outcome === 'accepted') {
                    try { localStorage.setItem('pwa-installed', 'true'); } catch (e) { }
                }
                notify(owner || 'dialog', 'OnInstallOutcome', outcome);
            }, function () {
                notify(owner || 'dialog', 'OnInstallOutcome', 'dismissed');
            });

            return 'prompted';
        },
        // Used by the dashboard banner: prompt right away, otherwise open the guide.
        installOrGuide: function (guideButtonId) {
            if (deferredPrompt && this.prompt('banner') === 'prompted') return;
            clickHidden(guideButtonId);
        },
        // Used by the dialog: prompt right away, otherwise let Blazor explain.
        installFromDialog: function (fallbackButtonId) {
            if (deferredPrompt && this.prompt('dialog') === 'prompted') return;
            clickHidden(fallbackButtonId);
        }
    };
})();
