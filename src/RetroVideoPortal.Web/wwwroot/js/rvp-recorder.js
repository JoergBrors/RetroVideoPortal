/* Allgemeiner Browser-Videorecorder (window.RVP.recorder).
   Nimmt Kamera/Mikrofon oder Bildschirm lokal auf und liefert eine MP4-File. Es wird ausschließlich
   MP4 aufgenommen (der Server akzeptiert nur MP4); kein Fallback auf WebM. Nichts wird übertragen,
   bis der Benutzer den Upload startet. Abhängigkeit: rvp-common.js. */
(() => {
    const RVP = window.RVP;
    const MIME_CANDIDATES = [
        'video/mp4;codecs=avc1.640028,mp4a.40.2', 'video/mp4;codecs=avc1.42E01E,mp4a.40.2',
        'video/mp4;codecs=avc1,mp4a.40.2', 'video/mp4;codecs=avc1,opus', 'video/mp4'
    ];

    function pickMimeType() {
        if (typeof MediaRecorder === 'undefined' || !MediaRecorder.isTypeSupported) return null;
        return MIME_CANDIDATES.find(type => MediaRecorder.isTypeSupported(type)) || null;
    }
    const stamp = date => date.getFullYear() + String(date.getMonth() + 1).padStart(2, '0') + String(date.getDate()).padStart(2, '0')
        + '-' + String(date.getHours()).padStart(2, '0') + String(date.getMinutes()).padStart(2, '0') + String(date.getSeconds()).padStart(2, '0');

    /** Gründe, warum keine Aufnahme möglich ist, oder null. */
    function unsupportedReason(source = 'camera') {
        if (!window.isSecureContext) return 'Aufnahmen erfordern HTTPS oder localhost.';
        if (!pickMimeType()) return 'Dieser Browser kann keine MP4-Aufnahmen erzeugen (benötigt z. B. Chrome/Edge 126+ oder Safari). Alternativ eine fertige MP4-Datei auswählen.';
        if (source === 'screen' && !navigator.mediaDevices?.getDisplayMedia) return 'Bildschirmaufnahme wird von diesem Browser nicht unterstützt.';
        if (source !== 'screen' && !navigator.mediaDevices?.getUserMedia) return 'Kamerazugriff wird von diesem Browser nicht unterstützt.';
        return null;
    }

    /**
     * options: source 'camera' | 'screen', audio (true), facingMode ('user'), maxSeconds (3600),
     *          videoBitsPerSecond, onState(state), onTick(seconds), onStream(stream), onEnded() (Freigabe im Browser beendet)
     * state: 'idle' | 'recording' | 'paused' | 'stopped'
     */
    async function create(options = {}) {
        const source = options.source === 'screen' ? 'screen' : 'camera';
        const reason = unsupportedReason(source);
        if (reason) throw new Error(reason);
        const mimeType = pickMimeType();
        const maxSeconds = Math.max(1, options.maxSeconds ?? 3600);
        const stream = source === 'screen'
            ? await navigator.mediaDevices.getDisplayMedia({ video: true, audio: options.audio !== false })
            : await navigator.mediaDevices.getUserMedia({ video: { facingMode: options.facingMode || 'user' }, audio: options.audio !== false });
        options.onStream?.(stream);
        const recorder = new MediaRecorder(stream, { mimeType, ...(options.videoBitsPerSecond ? { videoBitsPerSecond: options.videoBitsPerSecond } : {}) });
        const chunks = [];
        let state = 'idle', elapsedMs = 0, segmentStart = 0, ticker = 0, finished = null;
        const setState = next => { state = next; options.onState?.(next); };
        const elapsed = () => (elapsedMs + (state === 'recording' ? Date.now() - segmentStart : 0)) / 1000;
        const releaseTracks = () => stream.getTracks().forEach(track => track.stop());
        recorder.ondataavailable = event => { if (event.data?.size) chunks.push(event.data); };
        const stopped = new Promise(resolve => { recorder.onstop = resolve; });
        // Beendet der Benutzer die Bildschirmfreigabe im Browser, wird die Aufnahme sauber abgeschlossen.
        stream.getVideoTracks()[0]?.addEventListener('ended', () => { if (state === 'recording' || state === 'paused') { if (options.onEnded) options.onEnded(); else void api.stop(); } });

        const api = {
            get state() { return state; },
            get elapsedSeconds() { return elapsed(); },
            get mimeType() { return recorder.mimeType || mimeType; },
            stream,
            start() {
                if (state !== 'idle') return;
                recorder.start(1000);
                segmentStart = Date.now(); setState('recording');
                ticker = window.setInterval(() => {
                    options.onTick?.(elapsed());
                    if (elapsed() >= maxSeconds) void api.stop();
                }, 250);
            },
            pause() { if (state !== 'recording') return; recorder.pause(); elapsedMs += Date.now() - segmentStart; setState('paused'); },
            resume() { if (state !== 'paused') return; recorder.resume(); segmentStart = Date.now(); setState('recording'); },
            /** Beendet die Aufnahme und liefert eine MP4-File (mehrfaches Aufrufen liefert dasselbe Ergebnis). */
            stop() {
                if (finished) return finished;
                finished = (async () => {
                    window.clearInterval(ticker);
                    if (state === 'recording') elapsedMs += Date.now() - segmentStart;
                    if (recorder.state !== 'inactive') recorder.stop();
                    await stopped;
                    releaseTracks();
                    setState('stopped');
                    const blob = new Blob(chunks, { type: 'video/mp4' });
                    if (blob.size < 16) throw new Error('Die Aufnahme ist leer.');
                    return new File([blob], 'aufnahme-' + stamp(new Date()) + '.mp4', { type: 'video/mp4', lastModified: Date.now() });
                })();
                return finished;
            },
            /** Verwirft die Aufnahme ohne Ergebnis. */
            cancel() {
                window.clearInterval(ticker); chunks.length = 0;
                if (recorder.state !== 'inactive') { recorder.onstop = null; recorder.stop(); }
                releaseTracks(); setState('stopped');
            }
        };
        return api;
    }

    RVP.recorder = { create, pickMimeType, unsupportedReason };

    // --- Optionale UI-Anbindung für die Upload-Seite (nur wenn das Panel existiert) ---
    const panel = RVP.$('recordPanel');
    if (!panel) return;
    const el = id => RVP.$(id);
    let active = null, localUrl = null;
    const status = (text, bad = false) => { el('recordStatus').textContent = text; el('recordStatus').classList.toggle('bad', bad); };
    const buttons = recording => {
        el('recordCameraButton').disabled = recording; el('recordScreenButton').disabled = recording;
        el('recordPauseButton').disabled = !recording; el('recordStopButton').disabled = !recording;
    };
    const cameraReason = unsupportedReason('camera');
    panel.hidden = false;
    if (cameraReason) { status(cameraReason, true); el('recordCameraButton').disabled = true; }
    if (unsupportedReason('screen')) el('recordScreenButton').hidden = true;

    async function begin(source) {
        if (active) return;
        if (localUrl) { URL.revokeObjectURL(localUrl); localUrl = null; el('recordSaveLink').hidden = true; }
        try {
            active = await create({
                source,
                onEnded: () => void finish(),
                onStream: stream => { const preview = el('recordPreview'); preview.srcObject = stream; preview.hidden = false; void preview.play().catch(() => { }); },
                onTick: seconds => status('Aufnahme läuft · ' + RVP.formatDuration(seconds)),
                onState: state => { if (state === 'paused') status('Aufnahme pausiert · ' + RVP.formatDuration(active?.elapsedSeconds || 0)); }
            });
            active.start(); buttons(true); el('recordPauseButton').textContent = 'Pause';
            status('Aufnahme läuft · 00:00');
        } catch (error) {
            active = null; buttons(false); el('recordPreview').hidden = true;
            status(error?.name === 'NotAllowedError' ? 'Zugriff auf Kamera/Mikrofon bzw. Bildschirm wurde nicht erlaubt.'
                : error?.name === 'NotFoundError' ? 'Keine Kamera oder kein Mikrofon gefunden.' : (error?.message || 'Aufnahme konnte nicht gestartet werden.'), true);
        }
    }
    async function finish() {
        const recording = active; if (!recording) return;
        try {
            const file = await recording.stop();
            active = null; buttons(false);
            const preview = el('recordPreview'); preview.srcObject = null; preview.hidden = true;
            localUrl = URL.createObjectURL(file);
            const link = el('recordSaveLink'); link.href = localUrl; link.download = file.name; link.hidden = false;
            status('Aufnahme bereit: ' + file.name + ' · ' + RVP.formatBytes(file.size) + ' · ' + RVP.formatDuration(recording.elapsedSeconds) + '. Titel prüfen und „Upload starten“ wählen.');
            document.dispatchEvent(new CustomEvent('rvp:file-recorded', { detail: { file } }));
        } catch (error) { active = null; buttons(false); status(error?.message || 'Aufnahme fehlgeschlagen.', true); }
    }
    el('recordCameraButton').addEventListener('click', () => begin('camera'));
    el('recordScreenButton').addEventListener('click', () => begin('screen'));
    el('recordPauseButton').addEventListener('click', () => {
        if (!active) return;
        if (active.state === 'recording') { active.pause(); el('recordPauseButton').textContent = 'Fortsetzen'; }
        else { active.resume(); el('recordPauseButton').textContent = 'Pause'; }
    });
    el('recordStopButton').addEventListener('click', finish);
    window.addEventListener('pagehide', () => { active?.cancel(); active = null; });
})();
