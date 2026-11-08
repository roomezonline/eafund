// PWA install helper.
// The install button must call prompt() from inside the real click handler,
// otherwise the browser drops the user gesture and nothing happens.
(function () {
    let deferredPrompt = null;
    let bridge = null;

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

    function notify(method, arg) {
        if (!bridge) return;
        try {
            const pending = arg === undefined
                ? bridge.invokeMethodAsync(method)
                : bridge.invokeMethodAsync(method, arg);
            if (pending && typeof pending.catch === 'function') pending.catch(function () { });
        } catch (e) { }
    }

    function getCard(id) {
        return document.getElementById(id || 'mb-install-card');
    }

    function setGuide(card, open) {
        if (!card) return;
        card.classList.toggle('is-guide-open', !!open);
        const button = card.querySelector('.install-banner-btn');
        if (button) button.setAttribute('aria-expanded', open ? 'true' : 'false');
    }

    function setStatus(text, kind) {
        const el = document.getElementById('mb-install-status');
        if (!el) return;
        el.textContent = text;
        el.className = 'install-guide-status' + (kind ? ' ' + kind : '');
    }

    function setSteps(steps) {
        const el = document.getElementById('mb-install-steps');
        if (!el) return;
        el.innerHTML = (steps || []).map(function (step) {
            return '<li>' + step + '</li>';
        }).join('');
    }

    function setRetry(visible) {
        const el = document.getElementById('mb-install-retry');
        if (el) el.hidden = !visible;
    }

    function hideCard() {
        const card = getCard();
        if (card) card.classList.add('is-installed');
    }

    function showReady() {
        setStatus('نصب آماده است؛ دکمه «نصب» را دوباره بزنید.', 'ok');
        setSteps([]);
        setRetry(false);
    }

    async function diagnose() {
        const diag = {
            https: isHttps(),
            secure: !!window.isSecureContext,
            standalone: isStandalone(),
            ios: isIOS(),
            android: isAndroid(),
            webview: isWebView(),
            swSupported: 'serviceWorker' in navigator,
            swActive: false,
            manifestOk: false,
            manifestIssue: '',
            canInstall: !!deferredPrompt
        };

        if (diag.standalone) return diag;

        try {
            if (diag.swSupported) {
                const reg = await navigator.serviceWorker.getRegistration();
                diag.swActive = !!(reg && reg.active);
            }
        } catch (e) { }

        try {
            const link = document.querySelector('link[rel="manifest"]');
            if (!link) {
                diag.manifestIssue = 'لینک مانیفست در صفحه نیست.';
            } else {
                const res = await fetch(link.href, { cache: 'no-store' });
                if (!res.ok) {
                    diag.manifestIssue = 'مانیفست دریافت نشد (کد ' + res.status + ').';
                } else {
                    const manifest = await res.json();
                    const icons = Array.isArray(manifest.icons) ? manifest.icons : [];
                    const has192 = icons.some(function (i) { return /(^|\s)192x192(\s|$)/.test(i.sizes || ''); });
                    const has512 = icons.some(function (i) { return /(^|\s)512x512(\s|$)/.test(i.sizes || ''); });

                    if (!manifest.name && !manifest.short_name) {
                        diag.manifestIssue = 'نام اپ در مانیفست نیست.';
                    } else if (!manifest.start_url) {
                        diag.manifestIssue = 'start_url در مانیفست نیست.';
                    } else if (['standalone', 'minimal-ui', 'fullscreen'].indexOf(manifest.display) < 0) {
                        diag.manifestIssue = 'حالت نمایش مستقل (standalone) نیست.';
                    } else if (!has192 || !has512) {
                        diag.manifestIssue = 'آیکون‌های ۱۹۲ و ۵۱۲ کامل نیست.';
                    } else {
                        diag.manifestOk = true;
                    }
                }
            }
        } catch (e) {
            diag.manifestIssue = 'مانیفست خوانده نشد.';
        }

        return diag;
    }

    function guidance(diag) {
        if (!diag.https) {
            return {
                kind: 'bad', canRetry: false,
                status: 'نصب فقط روی آدرس امن (HTTPS) ممکن است؛ سایت روی HTTP باز شده.',
                steps: []
            };
        }
        if (diag.webview) {
            return {
                kind: 'bad', canRetry: false,
                status: 'این صفحه داخل مرورگر یک اپ دیگر باز شده است.',
                steps: ['لینک سایت را در Chrome یا Safari باز کنید.', 'از منوی مرورگر «Install app» یا «Add to Home Screen» را بزنید.']
            };
        }
        if (!diag.swSupported) {
            return {
                kind: 'bad', canRetry: false,
                status: 'این مرورگر از نصب اپلیکیشن پشتیبانی نمی‌کند.',
                steps: ['از Chrome، Edge یا Safari استفاده کنید.']
            };
        }
        if (!diag.manifestOk) {
            return {
                kind: 'bad', canRetry: true,
                status: 'تنظیمات نصب کامل نیست: ' + diag.manifestIssue,
                steps: []
            };
        }
        if (diag.ios) {
            return {
                kind: '', canRetry: false,
                status: 'در iPhone و iPad نصب فقط از Safari انجام می‌شود.',
                steps: ['Safari را باز کنید (Chrome در iOS اپ نصب نمی‌کند).', 'دکمه اشتراک‌گذاری (مربع با فلش رو به بالا) را بزنید.', '«Add to Home Screen» و سپس «Add» را بزنید.']
            };
        }
        if (!diag.swActive) {
            return {
                kind: 'info', canRetry: true,
                status: 'سرویس‌ورکر هنوز فعال نشده است؛ یک بار صفحه را بازخوانی کنید.',
                steps: []
            };
        }
        if (diag.android) {
            return {
                kind: 'info', canRetry: true,
                status: 'از منوی Chrome گزینه «Install app» را بزنید.',
                steps: ['منوی سه‌نقطه (⋮) مرورگر را باز کنید.', '«Install app» یا «Add to Home screen» را انتخاب کنید.', 'روی «Install» بزنید.']
            };
        }
        return {
            kind: 'info', canRetry: true,
            status: 'از آیکون نصب در نوار آدرس یا منوی مرورگر استفاده کنید.',
            steps: ['آیکون نصب را در نوار آدرس بزنید.', 'یا منوی سه‌نقطه → «Install app» را انتخاب کنید.', 'روی «Install» بزنید.']
        };
    }

    async function openGuide(card) {
        if (!card) return;
        setGuide(card, true);
        setStatus('در حال بررسی وضعیت نصب…', '');
        setSteps([]);
        setRetry(false);

        const diag = await diagnose();
        if (deferredPrompt) {
            showReady();
            return;
        }

        const info = guidance(diag);
        setStatus(info.status, info.kind);
        setSteps(info.steps);
        setRetry(info.canRetry);
    }

    window.addEventListener('beforeinstallprompt', function (e) {
        e.preventDefault();
        deferredPrompt = e;
        const card = getCard();
        if (card && card.classList.contains('is-guide-open')) showReady();
    });

    window.addEventListener('appinstalled', function () {
        deferredPrompt = null;
        try { localStorage.setItem('pwa-installed', '1'); } catch (e) { }
        hideCard();
        notify('OnAppInstalled');
    });

    window.appInstall = {
        isStandalone: isStandalone,
        isIOS: isIOS,
        isAndroid: isAndroid,
        isWebView: isWebView,
        isHttps: isHttps,
        canInstall: function () { return !!deferredPrompt; },
        setBridge: function (ref) { bridge = ref; },

        // Called straight from the banner click so the user gesture is preserved.
        installNow: function (cardId) {
            const card = getCard(cardId);
            if (deferredPrompt) {
                setGuide(card, false);
                if (this.prompt() === 'failed') openGuide(card);
                return true;
            }
            openGuide(card);
            return false;
        },

        closeGuide: function (cardId) {
            setGuide(getCard(cardId), false);
        },

        prompt: function () {
            if (!deferredPrompt) return 'unavailable';

            const event = deferredPrompt;
            deferredPrompt = null;

            const fallback = function (err) {
                console.warn('Install prompt failed', err);
                notify('OnInstallOutcome', 'failed');
                openGuide(getCard());
            };

            try {
                const result = event.prompt();
                if (result && typeof result.catch === 'function') result.catch(fallback);
            } catch (err) {
                fallback(err);
                return 'failed';
            }

            event.userChoice.then(function (choice) {
                const outcome = choice && choice.outcome === 'accepted' ? 'accepted' : 'dismissed';
                if (outcome === 'accepted') {
                    try { localStorage.setItem('pwa-installed', '1'); } catch (e) { }
                    hideCard();
                }
                notify('OnInstallOutcome', outcome);
            }, function () {
                notify('OnInstallOutcome', 'dismissed');
            });

            return 'prompted';
        }
    };
})();
