/* Bildentnahme im Browser (window.RVP.frames): entnimmt wenige verkleinerte Standbilder und
   Metadaten aus einer lokal gewählten Videodatei. Nichts wird übertragen; die Datei wird
   per Object-URL gestreamt, nicht komplett in den Speicher geladen. Abhängigkeit: rvp-common.js. */
(() => {
    const RVP = window.RVP;
    const SEEK_TIMEOUT_MS = 8000, METADATA_TIMEOUT_MS = 10000;

    const once = (target, type, timeoutMs, signal) => new Promise((resolve, reject) => {
        const timer = setTimeout(() => { cleanup(); reject(new Error('Zeitüberschreitung beim Lesen des Videos.')); }, timeoutMs);
        const onEvent = () => { cleanup(); resolve(); };
        const onError = () => { cleanup(); reject(new Error('Das Video kann im Browser nicht dekodiert werden (Codec oder Format).')); };
        const onAbort = () => { cleanup(); reject(new DOMException('Aborted', 'AbortError')); };
        function cleanup() {
            clearTimeout(timer); target.removeEventListener(type, onEvent); target.removeEventListener('error', onError);
            signal?.removeEventListener('abort', onAbort);
        }
        target.addEventListener(type, onEvent, { once: true });
        target.addEventListener('error', onError, { once: true });
        signal?.addEventListener('abort', onAbort, { once: true });
    });

    const toJpeg = (canvas, quality) => new Promise((resolve, reject) =>
        canvas.toBlob(blob => blob ? resolve(blob) : reject(new Error('Bild konnte nicht erzeugt werden.')), 'image/jpeg', quality));

    /** Kontrast (Varianz der Helligkeit) auf 32×32: schwarze/einfarbige Bilder bekommen kleine Werte. */
    function contrast(video) {
        const probe = document.createElement('canvas'); probe.width = 32; probe.height = 32;
        const ctx = probe.getContext('2d', { willReadFrequently: true });
        ctx.drawImage(video, 0, 0, 32, 32);
        const data = ctx.getImageData(0, 0, 32, 32).data;
        let sum = 0, sumSq = 0; const n = data.length / 4;
        for (let i = 0; i < data.length; i += 4) { const y = 0.299 * data[i] + 0.587 * data[i + 1] + 0.114 * data[i + 2]; sum += y; sumSq += y * y; }
        const mean = sum / n; return sumSq / n - mean * mean;
    }

    /**
     * extract(file, { count = 6, maxWidth = 512, quality = 0.8, signal })
     * → { durationSeconds, width, height, frames: [{ timeSeconds, blob, contrast }], thumbnailIndex }
     * Wirft bei nicht dekodierbaren Dateien (z. B. HEVC ohne Browser-Decoder) einen verständlichen Fehler.
     */
    async function extract(file, options = {}) {
        const count = Math.min(12, Math.max(1, options.count ?? 6));
        const maxWidth = Math.min(1024, Math.max(64, options.maxWidth ?? 512));
        const quality = options.quality ?? 0.8, signal = options.signal;
        const url = URL.createObjectURL(file);
        const video = document.createElement('video');
        video.muted = true; video.playsInline = true; video.preload = 'metadata';
        try {
            video.src = url;
            await once(video, 'loadedmetadata', METADATA_TIMEOUT_MS, signal);
            // Fragmentierte MP4 (z. B. MediaRecorder) melden zunächst Infinity: ans Ende springen erzwingt die Dauer.
            if (!Number.isFinite(video.duration)) {
                video.currentTime = 1e101;
                await once(video, 'durationchange', METADATA_TIMEOUT_MS, signal).catch(() => { });
                video.currentTime = 0;
            }
            const duration = video.duration;
            if (!Number.isFinite(duration) || duration <= 0) throw new Error('Die Videodauer konnte nicht ermittelt werden.');
            const width = video.videoWidth, height = video.videoHeight;
            if (!width || !height) throw new Error('Das Video enthält keine darstellbare Bildspur.');
            const scale = Math.min(1, maxWidth / width);
            const canvas = document.createElement('canvas');
            canvas.width = Math.round(width * scale); canvas.height = Math.round(height * scale);
            const ctx = canvas.getContext('2d');
            const frames = [];
            for (let i = 0; i < count; i++) {
                if (signal?.aborted) throw new DOMException('Aborted', 'AbortError');
                const time = Math.min(duration - 0.05, Math.max(0, duration * (i + 0.5) / count));
                const seeked = once(video, 'seeked', SEEK_TIMEOUT_MS, signal);
                video.currentTime = time;
                await seeked;
                ctx.drawImage(video, 0, 0, canvas.width, canvas.height);
                frames.push({ timeSeconds: time, blob: await toJpeg(canvas, quality), contrast: contrast(video) });
            }
            let thumbnailIndex = 0;
            frames.forEach((frame, index) => { if (frame.contrast > frames[thumbnailIndex].contrast) thumbnailIndex = index; });
            return { durationSeconds: duration, width, height, frames, thumbnailIndex };
        } finally {
            video.removeAttribute('src'); video.load(); URL.revokeObjectURL(url);
        }
    }

    RVP.frames = { extract, current: null };

    // --- UI-Anbindung für die Upload-Seite (nur wenn das Panel existiert) ---
    const panel = RVP.$('framePanel');
    if (!panel) return;
    let controller = null, urls = [];
    const text = RVP.$('frameInfo'), strip = RVP.$('frameStrip');
    const clear = () => { urls.forEach(URL.revokeObjectURL); urls = []; strip.replaceChildren(); RVP.frames.current = null; };

    document.addEventListener('rvp:file-selected', async event => {
        const file = event.detail.file;
        controller?.abort(); controller = new AbortController(); clear();
        document.dispatchEvent(new CustomEvent('rvp:frames-cleared'));
        panel.hidden = false; text.textContent = 'Vorschau wird erzeugt …';
        try {
            const result = await extract(file, { signal: controller.signal });
            RVP.frames.current = { file, result };
            result.frames.forEach((frame, index) => {
                const img = document.createElement('img'); const src = URL.createObjectURL(frame.blob); urls.push(src);
                img.src = src; img.alt = 'Standbild bei ' + RVP.formatDuration(frame.timeSeconds);
                img.title = RVP.formatDuration(frame.timeSeconds); if (index === result.thumbnailIndex) img.className = 'chosen';
                strip.appendChild(img);
            });
            document.dispatchEvent(new CustomEvent('rvp:frames-ready', { detail: { result } }));
            text.textContent = 'Dauer ' + RVP.formatDuration(result.durationSeconds) + ' · ' + result.width + '×' + result.height
                + ' · Vorschaubild markiert. Bilder entstehen lokal; es wird nichts übertragen.';
        } catch (error) {
            if (error?.name === 'AbortError') return;
            text.textContent = 'Keine Vorschau möglich: ' + (error?.message || 'unbekannter Fehler') + ' Der Upload ist trotzdem möglich.';
        }
    });
})();
