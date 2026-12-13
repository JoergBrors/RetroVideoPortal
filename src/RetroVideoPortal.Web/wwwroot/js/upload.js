(() => {
    const $ = id => document.getElementById(id);
    const fileInput = $('videoFile');
    const drop = $('dropArea');
    const formToken = document.querySelector('input[name="__RequestVerificationToken"]')?.value;
    if ($('uploadOrigin')) $('uploadOrigin').textContent = window.location.origin;
    let file = null, uploadId = sessionStorage.getItem('rvp-upload-id'), paused = false, cancelled = false, operationRunning = false, sasRefreshPromise = null;
    let active = new Map(), completed = new Set(), total = 0, currentBlockSize = 0, startedAt = 0, sasUrl = '', settings = null;
    let lastProgressSentAt = 0, progressTimer = 0, reportedBytes = 0, lastProgressValue = -1;
    let progressInFlight = false, progressDirty = false, progressFlight = null, pollingController = null, pageActive = true, blobCommitted = false;
    const portalRetryNotBefore = new Map(), storageRetryNotBefore = new Map();
    $('startButton').disabled = true;
    if (uploadId) $('cancelButton').disabled = true;
    if (uploadId) {
        $('cancelButton').disabled = false;
        $('resumeButton').disabled = false;
        setStatus('Gespeicherte Upload-Sitzung wird geprüft …');
    } else {
        try {
            const previousSuccess = JSON.parse(sessionStorage.getItem('rvp-upload-success') || 'null');
            if (previousSuccess) {
                $('uploadProgress').value = 100;
                $('progressText').textContent = 'Übertragung: 100%';
                $('sizeText').textContent = 'Dateigröße: ' + formatBytes(previousSuccess.size);
                $('uploadDone').hidden = false;
                setStatus('Upload erfolgreich abgeschlossen.');
            }
        } catch { sessionStorage.removeItem('rvp-upload-success'); }
    }

    function setStatus(text, error = false) { $('uploadStatus').textContent = text; $('uploadError').textContent = error ? text : ''; }
    async function readResponse(response) { try { return await response.json(); } catch { return {}; } }
    function parseRetryAfterValue(value, milliseconds = false) {
        if (!value) return null;
        if (milliseconds) { const ms = Number(value); return Number.isFinite(ms) ? Math.max(0, ms) : null; }
        const seconds = Number(value);
        if (Number.isFinite(seconds)) return Math.max(0, seconds * 1000);
        const date = Date.parse(value);
        return Number.isFinite(date) ? Math.max(0, date - Date.now()) : null;
    }
    function retryAfterMs(response) {
        const value = response.headers.get('Retry-After');
        return parseRetryAfterValue(value);
    }
    function backoffMs(attempt) {
        const base = settings?.retryBackoffMs || 1000;
        const max = settings?.retryMaxDelayMs || 30000;
        return Math.min(max, base * (2 ** attempt)) + Math.random() * Math.min(500, base / 4);
    }
    function delay(ms, signal) {
        return new Promise((resolve, reject) => {
            if (signal?.aborted) { reject(new DOMException('Aborted', 'AbortError')); return; }
            const timer = setTimeout(done, ms);
            function done() { signal?.removeEventListener('abort', abort); resolve(); }
            function abort() { clearTimeout(timer); signal?.removeEventListener('abort', abort); reject(new DOMException('Aborted', 'AbortError')); }
            signal?.addEventListener('abort', abort, { once: true });
        });
    }
    async function portalRequest(url, options = {}, retryable = true) {
        const attempts = settings?.maxRetries ?? 5;
        let lastResponse = null, lastError = null;
        const deferredUntil = portalRetryNotBefore.get(url) || 0;
        if (deferredUntil > Date.now()) await delay(deferredUntil - Date.now(), options.signal);
        for (let attempt = 0; attempt <= attempts; attempt++) {
            try {
                const response = await fetch(url, options);
                const rateLimited = response.status === 429 && (response.headers.has('X-RateLimit-Policy') || response.headers.has('X-RateLimit-Component'));
                const retryableServerError = retryable && response.status >= 500 && response.status < 600;
                const waitMs = retryAfterMs(response) ?? backoffMs(attempt);
                if (rateLimited) portalRetryNotBefore.set(url, Math.max(portalRetryNotBefore.get(url) || 0, Date.now() + waitMs));
                if (attempt < attempts && (rateLimited || retryableServerError)) {
                    lastResponse = response;
                    $('portalConnectionStatus').textContent = 'Portalverbindung: vorübergehend begrenzt · nächste Anfrage in ' + Math.ceil(waitMs / 1000) + ' s';
                    setStatus('Der Upload ist nicht fehlgeschlagen. Die Portalstatusmeldung wird kontrolliert wiederholt.');
                    await delay(waitMs, options.signal);
                    continue;
                }
                if (response.ok) portalRetryNotBefore.delete(url);
                return response;
            } catch (error) {
                if (error?.name === 'AbortError') throw error;
                lastError = error;
                if (!retryable || attempt >= attempts) throw error;
                const waitMs = backoffMs(attempt);
                $('portalConnectionStatus').textContent = 'Portalverbindung: Wiederverbindung in ' + Math.ceil(waitMs / 1000) + ' s';
                await delay(waitMs, options.signal);
            }
        }
        if (lastResponse) return lastResponse;
        throw lastError || new Error('Portalverbindung nicht verfügbar.');
    }
    function markPortalConnected() { $('portalConnectionStatus').textContent = 'Portalstatus: verbunden · Prüfung wird separat bestätigt'; }
    function formatBytes(n) { return n >= 1024 ** 3 ? (n / 1024 ** 3).toFixed(2) + ' GiB' : (n / 1024 ** 2).toFixed(1) + ' MiB'; }
    function confirmedBytes() {
        let bytes = 0;
        for (let i = 0; i < total; i++) if (completed.has(blockId(i))) bytes += Math.min(currentBlockSize, file.size - i * currentBlockSize);
        return bytes;
    }
    function updateProgress() {
        let activeBytes = 0;
        for (const [index, loaded] of active.values()) activeBytes += Math.min(loaded, Math.min(currentBlockSize, file.size - index * currentBlockSize));
        const bytes = Math.min(file?.size || 0, confirmedBytes() + activeBytes);
        const percent = file?.size ? Math.min(100, bytes / file.size * 100) : 0;
        $('uploadProgress').value = percent; $('progressText').textContent = 'Übertragen: ' + formatBytes(bytes) + ' / ' + formatBytes(file?.size || 0) + ' · ' + percent.toFixed(1) + '%';
        $('sizeText').textContent = 'Dateigröße: ' + (file ? formatBytes(file.size) : '—');
        const seconds = Math.max(.1, (Date.now() - startedAt) / 1000);
        const rate = bytes / seconds;
        $('speedText').textContent = 'Geschwindigkeit: ' + (rate > 0 ? formatBytes(rate) + '/s' : '—');
        $('etaText').textContent = 'Restzeit: ' + (rate > 0 && bytes < (file?.size || 0) ? Math.ceil(((file.size - bytes) / rate)) + ' s' : '—');
        $('parallelText').textContent = 'Parallele Uploads: ' + (settings?.parallelism || '—');
        scheduleProgressReport(bytes);
    }
    function scheduleProgressReport(bytes) {
        if (!uploadId || !file || !settings) return;
        reportedBytes = Math.max(reportedBytes, Math.min(file.size, bytes));
        if (reportedBytes === lastProgressValue) return;
        progressDirty = true;
        queueProgressReport();
    }
    function queueProgressReport() {
        if (!progressDirty || progressInFlight || progressTimer || !uploadId || !file || !settings) return;
        const interval = Math.max(1000, settings.progressIntervalMs || 3000);
        const waitMs = Math.max(0, interval - (Date.now() - lastProgressSentAt));
        progressTimer = window.setTimeout(() => { progressTimer = 0; flushProgressReport(); }, waitMs);
    }
    async function flushProgressReport() {
        if (!progressDirty || progressInFlight || !uploadId || !file || !settings) return;
        const bytesToReport = reportedBytes;
        progressDirty = false;
        progressInFlight = true;
        lastProgressSentAt = Date.now();
        progressFlight = (async () => {
            try {
                const response = await portalRequest('/api/uploads/' + encodeURIComponent(uploadId) + '/progress', {
                    method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': formToken },
                    body: JSON.stringify({ bytesTransferred: bytesToReport, totalBytes: file.size, status: 'UPLOADING' })
                });
                if (response.ok) { lastProgressValue = bytesToReport; markPortalConnected(); }
                else if (response.status === 429) $('portalConnectionStatus').textContent = 'Portalverbindung: vorübergehend begrenzt';
            } catch {
                $('portalConnectionStatus').textContent = 'Portalverbindung: Fortschritt wird später erneut gemeldet';
                // This channel is best effort and must never stop Blob block transfer.
            }
        })();
        try { await progressFlight; }
        finally {
            progressFlight = null;
            progressInFlight = false;
            if (progressDirty) queueProgressReport();
        }
    }
    function chooseFile(list, fromDrop = false) {
        const candidate = list?.[0]; if (!candidate) return;
        if (!candidate.name.toLowerCase().endsWith('.mp4')) {
            file = null;
            if (fromDrop) fileInput.value = '';
            setStatus('Nur Dateien mit MP4-Endung sind zulässig. MOV/QuickTime wird nicht umgedeutet.', true);
            return;
        }
        if (fromDrop) {
            try {
                const transfer = new DataTransfer();
                transfer.items.add(candidate);
                fileInput.files = transfer.files;
            } catch { /* The selected File remains available to the uploader even if the browser blocks input assignment. */ }
        }
        file = candidate; completed.clear(); reportedBytes = 0; lastProgressValue = -1; progressDirty = false; lastProgressSentAt = 0; sessionStorage.removeItem('rvp-upload-success'); $('uploadDone').hidden = true; updateProgress();
        $('startButton').disabled = false;
        $('resumeButton').disabled = !uploadId;
        $('cancelButton').disabled = !uploadId || blobCommitted;
        $('pauseButton').disabled = true;
        setStatus(uploadId ? 'Ausgewählt: ' + file.name + ' · ' + formatBytes(file.size) + '. Fortsetzen verwendet bestätigte Blöcke.' : 'Ausgewählt: ' + file.name + ' · ' + formatBytes(file.size));
    }
    fileInput.addEventListener('change', () => chooseFile(fileInput.files));
    $('galleryButton').addEventListener('click', () => { fileInput.removeAttribute('capture'); fileInput.click(); });
    $('cloudButton').addEventListener('click', () => fileInput.click());
    $('cameraButton').addEventListener('click', () => { fileInput.setAttribute('capture', 'environment'); fileInput.click(); });
    drop.addEventListener('dragover', e => { e.preventDefault(); drop.classList.add('dragover'); });
    drop.addEventListener('dragleave', () => drop.classList.remove('dragover'));
    drop.addEventListener('drop', e => { e.preventDefault(); drop.classList.remove('dragover'); chooseFile(e.dataTransfer.files, true); });
    drop.addEventListener('keydown', e => { if (e.target === drop && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); fileInput.click(); } });

    async function startSession() {
        const title = $('videoTitle').value.trim();
        if (!file) { fileInput.focus(); throw new Error('Bitte zuerst eine MP4-Datei auswählen oder in das Dateifeld ziehen.'); }
        if (!title) { $('videoTitle').focus(); throw new Error('Bitte einen Videotitel eingeben.'); }
        const response = await portalRequest('/api/uploads/start', {
            method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': formToken },
            body: JSON.stringify({ fileName: file.name, sizeBytes: file.size, title, description: $('videoDescription').value, existingUploadId: uploadId })
        }, false);
        const result = await readResponse(response);
        if (!response.ok) {
            const error = new Error(result.error || result.title || 'Upload-Sitzung konnte nicht angelegt werden.');
            error.status = response.status;
            throw error;
        }
        uploadId = result.uploadId; sasUrl = result.sasUrl; settings = result; sessionStorage.setItem('rvp-upload-id', uploadId);
        if (['Uploading', 'Authorized', 'Created'].includes(result.status)) {
            const sasResponse = await portalRequest('/api/uploads/' + encodeURIComponent(uploadId) + '/sas', {
                method: 'POST', credentials: 'same-origin', headers: { 'X-CSRF-TOKEN': formToken }
            }, true);
            const sasResult = await readResponse(sasResponse);
            if (!sasResponse.ok) throw new Error(sasResult.error || sasResult.title || 'Uploadzugriff konnte nicht vorbereitet werden.');
            sasUrl = sasResult.sasUrl;
            result.uploadedBlockIds = sasResult.uploadedBlockIds;
            markPortalConnected();
        }
        for (const id of result.uploadedBlockIds || []) completed.add(id);
        return result;
    }
    async function refreshUploadSas() {
        if (sasRefreshPromise) return sasRefreshPromise;
        sasRefreshPromise = (async () => {
            const response = await portalRequest('/api/uploads/' + encodeURIComponent(uploadId) + '/sas', {
                method: 'POST', credentials: 'same-origin', headers: { 'X-CSRF-TOKEN': formToken }
            }, true);
            const result = await readResponse(response);
            if (!response.ok) throw new Error(result.error || result.title || 'Die zeitlich begrenzte Upload-Berechtigung konnte nicht erneuert werden.');
            sasUrl = result.sasUrl;
            markPortalConnected();
            return sasUrl;
        })();
        try { return await sasRefreshPromise; }
        finally { sasRefreshPromise = null; }
    }
    function blockId(index) { return btoa('block-' + String(index).padStart(8, '0')); }
    function putBlock(url, blob, index) {
        return new Promise((resolve, reject) => {
            const xhr = new XMLHttpRequest(); active.set(xhr, [index, 0]);
            const target = new URL(url); target.searchParams.set('comp', 'block'); target.searchParams.set('blockid', blockId(index));
            xhr.open('PUT', target); xhr.timeout = settings.uploadTimeoutMs || 120000; xhr.setRequestHeader('x-ms-version', '2022-11-02'); xhr.setRequestHeader('Content-Type', 'application/octet-stream');
            xhr.upload.onprogress = e => { if (e.lengthComputable) { active.set(xhr, [index, e.loaded]); updateProgress(); } };
            xhr.onload = () => {
                active.delete(xhr); updateProgress();
                if (xhr.status >= 200 && xhr.status < 300) resolve();
                else {
                    const error = new Error('Storage-Fehler beim Block (' + xhr.status + ').'); error.status = xhr.status;
                    error.retryAfterMs = parseRetryAfterValue(xhr.getResponseHeader('Retry-After')) ?? parseRetryAfterValue(xhr.getResponseHeader('x-ms-retry-after-ms'), true);
                    reject(error);
                }
            };
            xhr.onerror = () => {
                active.delete(xhr); updateProgress();
                const error = new Error('Der Browser erreicht den Blob Storage nicht. Bei Azure bitte Blob-CORS für exakt ' + window.location.origin + ' erlauben (PUT, OPTIONS sowie content-type und x-ms-version). localhost und 127.0.0.1 sind verschiedene Origins.');
                error.networkError = true; reject(error);
            };
            xhr.ontimeout = () => { active.delete(xhr); updateProgress(); reject(new Error('Zeitlimit beim Upload-Block überschritten. Fortsetzen versucht bestätigte Blöcke beizubehalten.')); };
            xhr.onabort = () => { active.delete(xhr); updateProgress(); reject(new Error('Upload unterbrochen.')); };
            xhr.send(blob);
        });
    }
    async function putBlockWithRetry(index) {
        const block = file.slice(index * currentBlockSize, Math.min(file.size, (index + 1) * currentBlockSize));
        const retryKey = 'block:' + blockId(index);
        let lastError, sasRefreshed = false;
        const maxRetries = settings?.maxRetries ?? 5;
        for (let attempt = 0; attempt <= maxRetries; attempt++) {
            if (cancelled || paused) throw new Error('Upload unterbrochen.');
            const deferredUntil = storageRetryNotBefore.get(retryKey) || 0;
            if (deferredUntil > Date.now()) await delay(deferredUntil - Date.now());
            try { await putBlock(sasUrl, block, index); storageRetryNotBefore.delete(retryKey); return; }
            catch (error) {
                lastError = error;
                if (error.networkError) throw error;
                if (error.status === 429 && error.retryAfterMs !== undefined)
                    storageRetryNotBefore.set(retryKey, Math.max(storageRetryNotBefore.get(retryKey) || 0, Date.now() + error.retryAfterMs));
                // An expired upload SAS can surface on any attempt (long uploads, earlier 5xx);
                // renew it once per block instead of only on the first attempt.
                if (error.status === 403 && !sasRefreshed) {
                    sasRefreshed = true;
                    await refreshUploadSas();
                    continue;
                }
                if (error.status && error.status < 500 && error.status !== 408 && error.status !== 429) throw error;
                if (attempt < maxRetries) await delay(error.retryAfterMs ?? backoffMs(attempt));
            }
        }
        throw lastError || new Error('Upload-Block konnte nicht übertragen werden.');
    }
    function commitBlocks(url) {
        return new Promise((resolve, reject) => {
            const xhr = new XMLHttpRequest(); const target = new URL(url);
            target.searchParams.set('comp', 'blocklist'); target.searchParams.delete('blockid');
            xhr.open('PUT', target); xhr.timeout = settings.uploadTimeoutMs || 120000; xhr.setRequestHeader('x-ms-version', '2022-11-02'); xhr.setRequestHeader('Content-Type', 'application/xml'); xhr.setRequestHeader('x-ms-blob-content-type', 'video/mp4');
            xhr.onload = () => {
                if (xhr.status >= 200 && xhr.status < 300) resolve();
                else {
                    const error = new Error('Storage konnte die MP4-Blöcke nicht finalisieren (' + xhr.status + ').'); error.status = xhr.status;
                    error.retryAfterMs = parseRetryAfterValue(xhr.getResponseHeader('Retry-After')) ?? parseRetryAfterValue(xhr.getResponseHeader('x-ms-retry-after-ms'), true);
                    reject(error);
                }
            };
            xhr.onerror = () => reject(Object.assign(new Error('Der Browser erreicht den Blob Storage beim Finalisieren nicht. Bitte Blob-CORS für exakt ' + window.location.origin + ' einschließlich PUT und OPTIONS prüfen.'), { networkError: true }));
            xhr.ontimeout = () => reject(new Error('Zeitlimit beim Finalisieren der Upload-Blöcke überschritten.'));
            const blocks = Array.from({ length: total }, (_, i) => '<Latest>' + blockId(i) + '</Latest>').join('');
            xhr.send('<?xml version="1.0" encoding="utf-8"?><BlockList>' + blocks + '</BlockList>');
        });
    }
    async function commitBlocksWithRetry() {
        const retryKey = 'blocklist';
        const maxRetries = settings?.maxRetries ?? 5;
        let lastError, sasRefreshed = false;
        for (let attempt = 0; attempt <= maxRetries; attempt++) {
            const deferredUntil = storageRetryNotBefore.get(retryKey) || 0;
            if (deferredUntil > Date.now()) await delay(deferredUntil - Date.now());
            try { await commitBlocks(sasUrl); storageRetryNotBefore.delete(retryKey); return; }
            catch (error) {
                lastError = error;
                if (error.networkError) throw error;
                if (error.status === 429 && error.retryAfterMs !== undefined)
                    storageRetryNotBefore.set(retryKey, Math.max(storageRetryNotBefore.get(retryKey) || 0, Date.now() + error.retryAfterMs));
                if (error.status === 403 && !sasRefreshed) { sasRefreshed = true; await refreshUploadSas(); continue; }
                if (error.status && error.status < 500 && error.status !== 408 && error.status !== 429) throw error;
                if (attempt < maxRetries) await delay(error.retryAfterMs ?? backoffMs(attempt));
            }
        }
        throw lastError || new Error('Storage konnte die Upload-Blöcke nicht finalisieren.');
    }
    function markUploadCompleted(expectedSize = file?.size || 0) {
        if (progressTimer) { window.clearTimeout(progressTimer); progressTimer = 0; }
        pollingController?.abort(); pollingController = null;
        const wasSize = file?.size || expectedSize;
        forgetBlockSize(uploadId);
        sessionStorage.removeItem('rvp-upload-id'); uploadId = null;
        sessionStorage.setItem('rvp-upload-success', JSON.stringify({ fileName: file?.name || 'Video', size: wasSize }));
        $('uploadProgress').value = 100; $('progressText').textContent = 'Übertragung: 100%'; $('uploadDone').hidden = false;
        $('progressText').textContent = 'Upload und Prüfung: abgeschlossen';
        $('portalConnectionStatus').textContent = 'Portalstatus: verbunden · Blobprüfung erfolgreich · Datenbankstatus COMPLETED';
        setStatus('MP4 geprüft und Version gespeichert.');
        $('startButton').disabled = true; $('pauseButton').disabled = true; $('resumeButton').disabled = true; $('cancelButton').disabled = true;
    }
    async function waitUntilVisible(signal) {
        if (!document.hidden) return;
        await new Promise((resolve, reject) => {
            const visible = () => { if (!document.hidden) { cleanup(); resolve(); } };
            const abort = () => { cleanup(); reject(new DOMException('Aborted', 'AbortError')); };
            const cleanup = () => { document.removeEventListener('visibilitychange', visible); signal?.removeEventListener('abort', abort); };
            document.addEventListener('visibilitychange', visible);
            signal?.addEventListener('abort', abort, { once: true });
            visible();
        });
    }
    async function pollUploadStatus() {
        pollingController?.abort();
        const controller = new AbortController(); pollingController = controller;
        const signal = controller.signal;
        const delays = [settings?.verificationPollIntervalMs || 2000, 3000, 5000, 8000, settings?.maxPollIntervalMs || 15000];
        let pollIndex = 0, lastRecoveryRequestAt = 0, nextPollDelayMs = 0;
        $('portalConnectionStatus').textContent = 'Portalstatus: verbunden · Blob-Verifizierung läuft';
        try {
            while (pageActive && uploadId && !signal.aborted) {
                const waitMs = nextPollDelayMs || delays[Math.min(pollIndex, delays.length - 1)];
                nextPollDelayMs = 0;
                await delay(waitMs, signal);
                await waitUntilVisible(signal);
                const response = await portalRequest('/api/uploads/' + encodeURIComponent(uploadId) + '/status',
                    { credentials: 'same-origin', signal }, true);
                if (!response.ok) {
                    if (response.status === 429) {
                        const waitSeconds = Math.ceil((retryAfterMs(response) ?? waitMs) / 1000);
                        $('portalConnectionStatus').textContent = 'Portalverbindung: vorübergehend begrenzt · nächste Statusprüfung in ' + waitSeconds + ' s';
                        nextPollDelayMs = retryAfterMs(response) ?? waitMs;
                        pollIndex = Math.min(pollIndex + 1, delays.length - 1); continue;
                    }
                    if (response.status >= 500) {
                        $('portalConnectionStatus').textContent = 'Portalverbindung: vorübergehender Serverfehler · erneuter Versuch folgt';
                        pollIndex = Math.min(pollIndex + 1, delays.length - 1); continue;
                    }
                    throw new Error('Uploadstatus ist nicht verfügbar (' + response.status + ').');
                }
                const state = await readResponse(response);
                markPortalConnected();
                if (state.status === 'Completed' || state.status === 'Finalized') { markUploadCompleted(state.expectedBytes); return true; }
                if (state.status === 'Failed') throw Object.assign(new Error(state.message || 'Die serverseitige Prüfung ist fehlgeschlagen. Fortsetzen versucht die Finalisierung erneut.'), { phase: 'verification' });
                if (state.status === 'Cancelled' || state.status === 'Expired') throw Object.assign(new Error(state.message || 'Die Upload-Sitzung wurde geschlossen.'), { phase: 'verification' });
                if (state.status === 'TransferCompleted') {
                    await finalizeUpload();
                    return true;
                }
                $('progressText').textContent = 'Übertragung: 100% · Blob-Verifizierung: läuft';
                if (state.status === 'Finalizing') {
                    $('progressText').textContent = 'Übertragung: 100% · Blob-Verifizierung: erfolgreich · Videoversion: wird finalisiert';
                    $('portalConnectionStatus').textContent = 'Portalstatus: storage-interne Kopie läuft · Datenbankstatus: FINALIZING';
                    setStatus(state.message || 'Die geprüfte Videoversion wird im Storage finalisiert.');
                } else {
                    $('portalConnectionStatus').textContent = 'Portalstatus: verbunden · Blob-Verifizierung läuft · Datenbankstatus: VERIFYING';
                    setStatus(state.message || 'Storage und MP4-Datei werden überprüft.');
                }
                const verificationStarted = Date.parse(state.verificationStartedUtc || '');
                const recoveryAfter = (settings?.verificationRecoverySeconds || 900) * 1000;
                if (Number.isFinite(verificationStarted) && Date.now() - verificationStarted >= recoveryAfter && Date.now() - lastRecoveryRequestAt >= 60000) {
                    lastRecoveryRequestAt = Date.now();
                    const recovery = await portalRequest('/api/uploads/' + encodeURIComponent(uploadId) + '/complete', {
                        method: 'POST', credentials: 'same-origin', headers: { 'X-CSRF-TOKEN': formToken }, signal
                    }, true);
                    if (recovery.ok && recovery.status !== 202) { markUploadCompleted(); return true; }
                }
                pollIndex = Math.min(pollIndex + 1, delays.length - 1);
            }
            return false;
        } finally {
            if (pollingController === controller) pollingController = null;
        }
    }
    async function finalizeUpload() {
        if (!uploadId) throw new Error('Upload-Sitzung fehlt.');
        if (progressTimer) { window.clearTimeout(progressTimer); progressTimer = 0; }
        progressDirty = false;
        $('progressText').textContent = 'Übertragung: 100% · Blob-Verifizierung: läuft';
        $('portalConnectionStatus').textContent = 'Portalstatus: Finalisierung angefordert · Datenbankstatus wird geprüft';
        $('pauseButton').disabled = true; $('resumeButton').disabled = true; $('cancelButton').disabled = true;
        const response = await portalRequest('/api/uploads/' + encodeURIComponent(uploadId) + '/complete', {
            method: 'POST', credentials: 'same-origin', headers: { 'X-CSRF-TOKEN': formToken }
        }, true);
        if (response.ok && response.status !== 202) { markUploadCompleted(); return true; }
        if (response.status === 202) { await pollUploadStatus(); return true; }
        const result = await readResponse(response);
        const error = new Error(result.error || result.detail || result.title || 'Die Finalisierung konnte noch nicht bestätigt werden.');
        error.status = response.status;
        // Only a definitive MP4/size check failure discards the session. Other 400 answers
        // (parallel change, state conflict, storage consistency) keep it resumable.
        error.validationFailure = response.status === 400 && result.code === 'VALIDATION_FAILED';
        error.phase = response.status === 400 || response.status === 502 ? 'verification' : 'portal-communication';
        throw error;
    }
    function blockSizeKey(id) { return 'rvp-upload-block-size:' + id; }
    function forgetBlockSize(id) { if (id) sessionStorage.removeItem(blockSizeKey(id)); }
    async function uploadBlocks(settings) {
        // Block IDs encode only the block index. If an administrator changes the block size
        // between start and resume, already staged blocks would cover other byte ranges.
        // Keep the block size that was used when this session started.
        const storedBlockSize = Number(sessionStorage.getItem(blockSizeKey(uploadId)));
        currentBlockSize = Number.isInteger(storedBlockSize) && storedBlockSize > 0 ? storedBlockSize : settings.blockSizeBytes;
        sessionStorage.setItem(blockSizeKey(uploadId), String(currentBlockSize));
        total = Math.ceil(file.size / currentBlockSize); startedAt = Date.now(); paused = false; cancelled = false;
        const queue = Array.from({ length: total }, (_, i) => i).filter(i => !completed.has(blockId(i)));
        let next = 0; let firstError = null;
        async function worker() {
            while (!paused && !cancelled && next < queue.length) {
                const index = queue[next++];
                try { await putBlockWithRetry(index); completed.add(blockId(index)); updateProgress(); }
                catch (error) { if (!paused && !cancelled) firstError ||= error; }
            }
        }
        await Promise.all(Array.from({ length: settings.parallelism }, worker));
        if (cancelled) throw new Error('Upload wurde abgebrochen.');
        if (paused) { setStatus('Pausiert. Fortsetzen kann bestätigte Blöcke wiederverwenden.'); return false; }
        if (firstError) throw firstError;
        if (completed.size !== total) throw new Error('Nicht alle Blöcke wurden bestätigt. Fortsetzen, um erneut zu versuchen.');
        await commitBlocksWithRetry();
        blobCommitted = true;
        setStatus('Übertragung beendet. Storage und MP4-Datei werden überprüft …');
        $('speedText').textContent = 'Geschwindigkeit: —'; $('etaText').textContent = 'Restzeit: —';
        return finalizeUpload();
    }
    async function runUpload() {
        if (operationRunning) return;
        operationRunning = true;
        $('startButton').disabled = true; $('resumeButton').disabled = true;
        $('pauseButton').disabled = !file || blobCommitted; $('cancelButton').disabled = blobCommitted;
        $('uploadError').textContent = '';
        try {
            if (!file && uploadId) {
                const statusResponse = await portalRequest('/api/uploads/' + encodeURIComponent(uploadId) + '/status', { credentials: 'same-origin' }, true);
                const state = await readResponse(statusResponse);
                if (!statusResponse.ok) throw new Error(state.error || state.title || 'Gespeicherter Uploadstatus ist nicht verfügbar.');
                settings = {
                    maxRetries: state.maxRetryAttempts, retryBackoffMs: state.retryBaseDelayMs,
                    retryMaxDelayMs: state.retryMaxDelayMs, progressIntervalMs: state.progressIntervalMs,
                    statusPollIntervalMs: state.statusPollIntervalMs, verificationPollIntervalMs: state.verificationPollIntervalMs,
                    maxPollIntervalMs: state.maxPollIntervalMs, verificationRecoverySeconds: state.verificationRecoverySeconds
                };
                if (state.status === 'Completed' || state.status === 'Finalized') { blobCommitted = true; markUploadCompleted(state.expectedBytes); }
                else if (['TransferCompleted', 'Verifying', 'Finalizing', 'Failed', 'Uploaded'].includes(state.status)) {
                    blobCommitted = true; $('uploadProgress').value = 100;
                    $('sizeText').textContent = 'Dateigröße: ' + formatBytes(state.expectedBytes);
                    $('progressText').textContent = state.status === 'Finalizing'
                        ? 'Übertragung: 100% · Blob-Verifizierung: erfolgreich · Videoversion: wird finalisiert'
                        : 'Übertragung: 100% · Blob-Verifizierung: läuft';
                    await finalizeUpload();
                } else throw new Error('Bitte dieselbe MP4-Datei auswählen, um die Blockübertragung fortzusetzen.');
            } else {
            const session = await startSession();
            if (session.status === 'Completed' || session.status === 'Finalized') { blobCommitted = true; markUploadCompleted(file?.size || 0); }
            else if (['TransferCompleted', 'Verifying', 'Finalizing', 'Failed', 'Uploaded'].includes(session.status)) {
                blobCommitted = true;
                $('uploadProgress').value = 100;
                $('progressText').textContent = session.status === 'Finalizing'
                    ? 'Übertragung: 100% · Blob-Verifizierung: erfolgreich · Videoversion: wird finalisiert'
                    : 'Übertragung: 100% · Blob-Verifizierung: läuft';
                await finalizeUpload();
            } else {
                blobCommitted = false;
                await uploadBlocks(session);
            }
            }
        }
        catch (error) {
            if (error.validationFailure) {
                const failedName = file?.name || 'Datei';
                if (uploadId) {
                    try { await fetch('/api/uploads/' + encodeURIComponent(uploadId), { method: 'DELETE', headers: { 'X-CSRF-TOKEN': formToken }, credentials: 'same-origin' }); }
                    catch { /* Expired sessions are removed by cleanup. */ }
                }
                forgetBlockSize(uploadId);
                uploadId = null;
                sessionStorage.removeItem('rvp-upload-id');
                file = null;
                fileInput.value = '';
                $('progressText').textContent = 'Übertragung: 100% · Prüfung: fehlgeschlagen';
                setStatus(error.message + ' Bitte eine gültige MP4-Datei auswählen.', true);
                $('sizeText').textContent = 'Datei: ' + failedName;
            } else {
                if (error.phase === 'verification') {
                    $('progressText').textContent = 'Übertragung: 100% · Blob-Verifizierung: fehlgeschlagen';
                    $('portalConnectionStatus').textContent = 'Portalstatus: verbunden · Prüfung fehlgeschlagen';
                    setStatus(error.message, true);
                } else if (error.phase === 'portal-communication' || (blobCommitted && error.status === 429)) {
                    $('progressText').textContent = 'Übertragung: 100% · Blob-Verifizierung: ausstehend';
                    $('portalConnectionStatus').textContent = 'Portalverbindung: vorübergehend eingeschränkt · Upload bleibt gespeichert';
                    setStatus(error.message + ' Der Blob-Upload wird nicht erneut gestartet. „Fortsetzen“ wiederholt nur die Finalisierung.');
                } else setStatus(error.message, true);
            }
        }
        finally {
            operationRunning = false;
            $('startButton').disabled = !file || !$('uploadDone').hidden;
            // A committed blob can be finalized again without re-selecting the file.
            $('resumeButton').disabled = !uploadId || (!file && !blobCommitted);
            $('pauseButton').disabled = true;
            $('cancelButton').disabled = !uploadId || blobCommitted;
        }
    }
    $('startButton').addEventListener('click', runUpload);
    $('clearUploadCacheForm')?.addEventListener('submit', () => {
        cancelled = true; paused = true;
        for (const xhr of active.keys()) xhr.abort();
        pollingController?.abort();
        forgetBlockSize(uploadId);
        sessionStorage.removeItem('rvp-upload-id');
        sessionStorage.removeItem('rvp-upload-success');
    });
    $('pauseButton').addEventListener('click', () => { paused = true; for (const xhr of active.keys()) xhr.abort(); setStatus('Upload wird pausiert …'); });
    $('resumeButton').addEventListener('click', runUpload);
    $('cancelButton').addEventListener('click', async () => {
        if (progressTimer) { window.clearTimeout(progressTimer); progressTimer = 0; }
        pollingController?.abort();
        cancelled = true; paused = true; for (const xhr of active.keys()) xhr.abort();
        if (uploadId) {
            try { await fetch('/api/uploads/' + encodeURIComponent(uploadId), { method: 'DELETE', headers: { 'X-CSRF-TOKEN': formToken }, credentials: 'same-origin' }); }
            catch { /* Session expiry cleanup removes the temporary blob if offline. */ }
        }
    forgetBlockSize(uploadId); sessionStorage.removeItem('rvp-upload-id'); uploadId = null; completed.clear(); $('uploadProgress').value = 0; setStatus('Upload abgebrochen. Temporäre Daten werden nach Ablauf der SAS-Berechtigung und der Aufbewahrungsfrist bereinigt.');
    });
    $('cancelButton').addEventListener('click', () => { $('pauseButton').disabled = true; $('resumeButton').disabled = true; $('cancelButton').disabled = true; });
    window.addEventListener('pagehide', () => { pageActive = false; pollingController?.abort(); });
    window.addEventListener('pageshow', () => { pageActive = true; });
    if (uploadId) {
        (async () => {
            try {
                const response = await portalRequest('/api/uploads/' + encodeURIComponent(uploadId) + '/status', { credentials: 'same-origin' }, true);
                const state = await readResponse(response);
                if (!response.ok) { setStatus('Gespeicherte Sitzung nicht abrufbar. Erneut fortsetzen, sobald das Portal verfügbar ist.', true); return; }
                settings = {
                    maxRetries: state.maxRetryAttempts, retryBackoffMs: state.retryBaseDelayMs,
                    retryMaxDelayMs: state.retryMaxDelayMs, progressIntervalMs: state.progressIntervalMs,
                    statusPollIntervalMs: state.statusPollIntervalMs, verificationPollIntervalMs: state.verificationPollIntervalMs,
                    maxPollIntervalMs: state.maxPollIntervalMs, verificationRecoverySeconds: state.verificationRecoverySeconds
                };
                if (state.status === 'Completed' || state.status === 'Finalized') { blobCommitted = true; markUploadCompleted(state.expectedBytes); return; }
                if (['TransferCompleted', 'Verifying', 'Finalizing', 'Failed', 'Uploaded'].includes(state.status)) {
                    blobCommitted = true; $('uploadProgress').value = 100;
                    $('sizeText').textContent = 'Dateigröße: ' + formatBytes(state.expectedBytes);
                    $('progressText').textContent = state.status === 'Finalizing'
                        ? 'Übertragung: 100% · Blob-Verifizierung: erfolgreich · Videoversion: wird finalisiert'
                        : 'Übertragung: 100% · Blob-Verifizierung: ' + (state.status === 'Verifying' ? 'läuft' : 'ausstehend');
                    $('cancelButton').disabled = true; $('resumeButton').disabled = false;
                    setStatus('Gespeicherter Upload kann ohne erneute Dateiauswahl finalisiert werden. „Fortsetzen“ wählen.');
                } else {
                    blobCommitted = false; $('cancelButton').disabled = false;
                    setStatus('Gespeicherte Sitzung gefunden. Dieselbe MP4-Datei auswählen, um bestätigte Blöcke fortzusetzen.');
                }
            } catch { setStatus('Gespeicherter Uploadstatus ist momentan nicht erreichbar. Erneut fortsetzen, sobald das Portal verfügbar ist.'); }
        })();
    }
})();
