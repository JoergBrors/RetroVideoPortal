/* Gemeinsame Client-API (window.RVP): von Upload, Recorder und weiteren Seiten genutzt.
   Kein Seiten-DOM außer über übergebene Callbacks; keine SAS-URLs oder Tokens in Logs. */
(() => {
    const RVP = window.RVP = window.RVP || {};
    RVP.$ = id => document.getElementById(id);

    RVP.csrfToken = () => document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
    RVP.readResponse = async response => { try { return await response.json(); } catch { return {}; } };

    RVP.formatBytes = n => n >= 1024 ** 3 ? (n / 1024 ** 3).toFixed(2) + ' GiB' : (n / 1024 ** 2).toFixed(1) + ' MiB';
    RVP.formatDuration = seconds => {
        const s = Math.max(0, Math.floor(seconds));
        return String(Math.floor(s / 60)).padStart(2, '0') + ':' + String(s % 60).padStart(2, '0');
    };

    /** Retry-After als Sekunden oder HTTP-Datum; `milliseconds` für x-ms-retry-after-ms. Ergebnis in ms oder null. */
    RVP.parseRetryAfterValue = (value, milliseconds = false) => {
        if (!value) return null;
        if (milliseconds) { const ms = Number(value); return Number.isFinite(ms) ? Math.max(0, ms) : null; }
        const seconds = Number(value);
        if (Number.isFinite(seconds)) return Math.max(0, seconds * 1000);
        const date = Date.parse(value);
        return Number.isFinite(date) ? Math.max(0, date - Date.now()) : null;
    };
    RVP.retryAfterMs = response => RVP.parseRetryAfterValue(response.headers.get('Retry-After'));

    /** Exponentielles Backoff mit Jitter; settings: { retryBackoffMs, retryMaxDelayMs }. */
    RVP.backoffMs = (attempt, settings) => {
        const base = settings?.retryBackoffMs || 1000;
        const max = settings?.retryMaxDelayMs || 30000;
        return Math.min(max, base * (2 ** attempt)) + Math.random() * Math.min(500, base / 4);
    };

    RVP.delay = (ms, signal) => new Promise((resolve, reject) => {
        if (signal?.aborted) { reject(new DOMException('Aborted', 'AbortError')); return; }
        const timer = setTimeout(done, ms);
        function done() { signal?.removeEventListener('abort', abort); resolve(); }
        function abort() { clearTimeout(timer); signal?.removeEventListener('abort', abort); reject(new DOMException('Aborted', 'AbortError')); }
        signal?.addEventListener('abort', abort, { once: true });
    });

    /**
     * Portal-Client mit Retry-After-Beachtung. Nur Antworten mit Portal-Rate-Limit-Headern
     * (X-RateLimit-Policy/-Component) und 5xx werden wiederholt; ein Portal-429 löst nie
     * einen Blob-Upload erneut aus.
     * options: getSettings() -> { maxRetries, retryBackoffMs, retryMaxDelayMs }, onConnection(text), onNotice(text)
     */
    RVP.createPortalClient = (options = {}) => {
        const notBefore = new Map();
        const connection = text => options.onConnection?.(text);
        async function request(url, init = {}, retryable = true) {
            const settings = options.getSettings?.() || null;
            const attempts = settings?.maxRetries ?? 5;
            let lastResponse = null, lastError = null;
            const deferredUntil = notBefore.get(url) || 0;
            if (deferredUntil > Date.now()) await RVP.delay(deferredUntil - Date.now(), init.signal);
            for (let attempt = 0; attempt <= attempts; attempt++) {
                try {
                    const response = await fetch(url, init);
                    const rateLimited = response.status === 429 && (response.headers.has('X-RateLimit-Policy') || response.headers.has('X-RateLimit-Component'));
                    const retryableServerError = retryable && response.status >= 500 && response.status < 600;
                    const waitMs = RVP.retryAfterMs(response) ?? RVP.backoffMs(attempt, settings);
                    if (rateLimited) notBefore.set(url, Math.max(notBefore.get(url) || 0, Date.now() + waitMs));
                    if (attempt < attempts && (rateLimited || retryableServerError)) {
                        lastResponse = response;
                        connection('Portalverbindung: vorübergehend begrenzt · nächste Anfrage in ' + Math.ceil(waitMs / 1000) + ' s');
                        options.onNotice?.('Der Upload ist nicht fehlgeschlagen. Die Portalstatusmeldung wird kontrolliert wiederholt.');
                        await RVP.delay(waitMs, init.signal);
                        continue;
                    }
                    if (response.ok) notBefore.delete(url);
                    return response;
                } catch (error) {
                    if (error?.name === 'AbortError') throw error;
                    lastError = error;
                    if (!retryable || attempt >= attempts) throw error;
                    const waitMs = RVP.backoffMs(attempt, settings);
                    connection('Portalverbindung: Wiederverbindung in ' + Math.ceil(waitMs / 1000) + ' s');
                    await RVP.delay(waitMs, init.signal);
                }
            }
            if (lastResponse) return lastResponse;
            throw lastError || new Error('Portalverbindung nicht verfügbar.');
        }
        /** POST mit CSRF-Header; body optional (JSON). */
        const post = (url, body, retryable = true, extra = {}) => request(url, {
            method: 'POST', credentials: 'same-origin', ...extra,
            headers: { ...(body === undefined ? {} : { 'Content-Type': 'application/json' }), 'X-CSRF-TOKEN': RVP.csrfToken(), ...(extra.headers || {}) },
            body: body === undefined ? undefined : JSON.stringify(body)
        }, retryable);
        return { request, post };
    };
})();
