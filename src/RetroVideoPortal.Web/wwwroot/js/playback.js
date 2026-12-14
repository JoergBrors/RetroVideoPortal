(() => {
    const video = document.getElementById('sharedVideo');
    if (!video) return;
    const status = document.getElementById('playbackStatus');
    const token = document.querySelector('#playbackAntiforgery input[name="__RequestVerificationToken"]')?.value;
    const heartbeatUrl = video.dataset.heartbeatUrl;
    const renewUrl = video.dataset.renewUrl;
    const heartbeatSeconds = Math.max(5, Number(video.dataset.heartbeatSeconds || 10));
    const renewLeadMs = Math.max(15, Number(video.dataset.renewLeadSeconds || 60)) * 1000;
    let sequence = 0;
    let state = 'Loading';
    let sasExpires = Number(video.dataset.sasExpires);
    let timer = 0;
    let renewalFailures = 0;
    let sending = false;
    let stopped = false;
    let lastPeriodicHeartbeat = 0;
    let hls = null;

    function show(message, error = false) {
        status.textContent = message;
        status.classList.toggle('bad', error);
        status.classList.toggle('ok', !error);
    }
    function ranges(timeRanges) {
        const values = [];
        for (let i = 0; i < timeRanges.length && i < 100; i++) {
            values.push({ start: timeRanges.start(i), end: timeRanges.end(i) });
        }
        return values;
    }
    function heartbeatBody() {
        return JSON.stringify({
            sequenceNumber: ++sequence,
            currentPositionSeconds: Number.isFinite(video.currentTime) ? video.currentTime : 0,
            durationSeconds: Number.isFinite(video.duration) ? video.duration : 0,
            playedRanges: ranges(video.played),
            bufferedRanges: ranges(video.buffered),
            playbackRate: video.playbackRate || 1,
            playerState: state,
            clientReportedTimestamp: new Date().toISOString(),
            reportedBytes: null
        });
    }
    async function sendHeartbeat(keepalive = false) {
        if (sending || stopped || !token) return;
        sending = true;
        try {
            const response = await fetch(heartbeatUrl, {
                method: 'POST', credentials: 'same-origin', keepalive,
                headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': token },
                body: heartbeatBody()
            });
            if (response.status === 401 || response.status === 403 || response.status === 410) {
                stopPlayback('Die Freigabe wurde widerrufen oder ist abgelaufen.');
                return;
            }
            if (!response.ok) return;
            const result = await response.json();
            if (result.revoked) stopPlayback('Die Freigabe wurde widerrufen.');
        } catch { /* Telemetrie darf die Wiedergabe nicht unterbrechen. */ }
        finally { sending = false; }
    }
    function stopPlayback(message) {
        stopped = true;
        clearTimeout(timer);
        video.pause();
        hls?.destroy();
        video.removeAttribute('src');
        video.load();
        show(message, true);
    }
    async function renewSource() {
        if (stopped || renewalFailures >= 2 || !token) return;
        const position = video.currentTime || 0;
        const shouldResume = !video.paused && !video.ended;
        try {
            const response = await fetch(renewUrl, {
                method: 'POST', credentials: 'same-origin',
                headers: { 'X-CSRF-TOKEN': token }
            });
            if (!response.ok) throw new Error('Die Freigabe ist nicht mehr aktiv.');
            const result = await response.json();
            sasExpires = Date.parse(result.expiresUtc);
            renewalFailures = 0;
            video.src = result.sasUrl;
            video.load();
            video.addEventListener('loadedmetadata', async function restore() {
                video.removeEventListener('loadedmetadata', restore);
                if (position > 0 && position < video.duration) video.currentTime = position;
                if (shouldResume) {
                    try { await video.play(); } catch { show('Link erneuert. Bitte Wiedergabe erneut starten.'); }
                }
            });
            scheduleRenewal();
        } catch (error) {
            renewalFailures++;
            if (renewalFailures >= 2) stopPlayback(error.message || 'Der Streaming-Link konnte nicht erneuert werden.');
            else timer = window.setTimeout(renewSource, 5000);
        }
    }
    function scheduleRenewal() {
        clearTimeout(timer);
        const delay = Math.max(1000, sasExpires - Date.now() - renewLeadMs);
        timer = window.setTimeout(renewSource, delay);
    }
    function setState(next, message) {
        state = next;
        show((message || next) + ' · Player-Telemetrie (clientseitig gemeldet)');
        void sendHeartbeat();
    }

    video.addEventListener('loadstart', () => setState('Loading', 'Video wird geladen'));
    video.addEventListener('loadedmetadata', () => setState('Ready', 'Videodaten bereit'));
    video.addEventListener('playing', () => setState('Playing', 'Wiedergabe aktiv'));
    video.addEventListener('pause', () => { if (!video.ended && !stopped) setState('Paused', 'Wiedergabe pausiert'); });
    video.addEventListener('waiting', () => setState('Buffering', 'Video puffert'));
    video.addEventListener('stalled', () => setState('Buffering', 'Netzwerk lädt Video nach'));
    video.addEventListener('seeking', () => setState('Seeking', 'Position wird geändert'));
    video.addEventListener('seeked', () => { if (!video.paused) setState('Playing', 'Wiedergabe aktiv'); });
    video.addEventListener('ended', () => setState('Ended', 'Wiedergabe beendet · kein Downloadabschluss belegt'));
    video.addEventListener('error', () => show('Videowiedergabe fehlgeschlagen. MP4-Codec und Storage-Verbindung prüfen.', true));
    video.addEventListener('timeupdate', () => {
        const now = Date.now();
        if (state === 'Playing' && now - lastPeriodicHeartbeat >= heartbeatSeconds * 1000) {
            lastPeriodicHeartbeat = now;
            void sendHeartbeat();
        }
    });
    window.setInterval(() => {
        if (!document.hidden && !stopped && !video.ended) void sendHeartbeat();
    }, heartbeatSeconds * 1000);
    // INTERRUPTED is derived server-side from missing heartbeats; a client-claimed
    // Interrupted state is rejected (HTTP 400). Send the last real state instead.
    window.addEventListener('pagehide', () => { void sendHeartbeat(true); });
    document.addEventListener('visibilitychange', () => { if (!document.hidden) void sendHeartbeat(); });

    function startProgressive() {
        video.src = video.dataset.source;
        video.load();
        scheduleRenewal();
        show('Direkt-Streaming aktiv · Übertragungs-Bytes: unbekannt');
    }
    // Anzeige, was gerade gestreamt wird, und Mindestpuffer bei schlechter Verbindung.
    const minimumBufferSeconds = 40;
    function bufferedAhead() {
        for (let i = 0; i < video.buffered.length; i++) {
            if (video.buffered.start(i) <= video.currentTime + 0.5 && video.buffered.end(i) > video.currentTime) return video.buffered.end(i) - video.currentTime;
        }
        return 0;
    }
    function watchStream() {
        const info = document.getElementById('streamInfo');
        let holding = false;
        const target = () => Math.max(0, Math.min(minimumBufferSeconds, (video.duration || minimumBufferSeconds) - video.currentTime - 1));
        const kbit = value => Math.round(value / 1000).toLocaleString('de-DE') + ' kbit/s';
        function update() {
            if (stopped || !hls) { info.hidden = true; document.getElementById('playlistInfo').hidden = true; holding = false; return; }
            // Die Stufe an der Abspielposition; die zuletzt geladene kann schon eine andere sein.
            const level = hls.levels[hls.currentLevel >= 0 ? hls.currentLevel : hls.loadLevel];
            const ahead = bufferedAhead();
            if (holding && ahead >= target()) {
                holding = false;
                video.play().catch(() => show('Puffer gefüllt. Bitte Wiedergabe starten.'));
            }
            const parts = [];
            if (level) parts.push('Stufe ' + Math.min(level.width, level.height) + 'p (' + level.width + '×' + level.height + ', bis ' + kbit(level.bitrate) + ')');
            parts.push('Puffer ' + Math.floor(ahead) + ' s');
            if (hls.bandwidthEstimate) parts.push('Leitung geschätzt ' + kbit(hls.bandwidthEstimate));
            info.textContent = parts.join(' · ');
            info.hidden = false;
            // Die Playlist der laufenden Stufe; sie enthält befristete Segment-Links wie der Streaming-Link.
            if (level?.uri) {
                const url = new URL(level.uri, window.location.href);
                const name = url.pathname.split('/').slice(-2).join('/');
                const link = document.getElementById('playlistLink');
                link.href = url.href;
                link.download = name.replace('/', '-');
                link.textContent = 'Playlist ' + name + ' herunterladen';
                document.getElementById('playlistInfo').hidden = false;
            }
            if (holding) show('Langsame Verbindung: Puffer wird gefüllt (' + Math.floor(ahead) + ' von ' + Math.ceil(target()) + ' s). „Abspielen“ startet sofort.');
        }
        video.addEventListener('waiting', () => {
            if (holding || stopped || !hls || video.seeking || video.paused) return;
            const level = hls.levels[hls.loadLevel];
            // Bei reichlich Bandbreite ist der Puffer sofort wieder voll; dann nicht anhalten.
            if (level && hls.bandwidthEstimate > level.bitrate * 2) return;
            holding = true;
            video.pause();
        });
        // Drückt die Person selbst auf Abspielen, wird nicht weiter gewartet.
        video.addEventListener('play', () => { holding = false; });
        window.setInterval(update, 1000);
    }

    // HLS passt die Qualität an die Bandbreite an; bei jedem endgültigen Fehler bleibt die MP4.
    const hlsUrl = video.dataset.hls;
    if (hlsUrl && window.Hls?.isSupported()) {
        // Großer Vorlauf gegen Schwankungen der Leitung; vorsichtiger Start, damit nicht zuerst eine hohe Stufe lädt.
        hls = new window.Hls({
            capLevelToPlayerSize: true,
            maxBufferLength: 90,
            maxMaxBufferLength: 300,
            maxBufferSize: 150 * 1000 * 1000,
            backBufferLength: 30,
            abrEwmaDefaultEstimate: 500000,
            abrBandWidthFactor: 0.8,
            abrBandWidthUpFactor: 0.6
        });
        let recovered = false;
        hls.on(window.Hls.Events.ERROR, (_, data) => {
            if (!data.fatal || stopped) return;
            if (data.type === window.Hls.ErrorTypes.MEDIA_ERROR && !recovered) { recovered = true; hls.recoverMediaError(); return; }
            hls.destroy();
            hls = null;
            startProgressive();
        });
        watchStream();
        hls.loadSource(hlsUrl);
        hls.attachMedia(video);
    } else {
        // Ohne Media Source (z. B. älteres iOS) bleibt die MP4 samt SAS-Erneuerung.
        startProgressive();
    }
})();
