(() => {
    const $ = id => document.getElementById(id);
    const fileInput = $('videoFile');
    const drop = $('dropArea');
    const formToken = document.querySelector('input[name="__RequestVerificationToken"]')?.value;
    const blockSize = 8 * 1024 * 1024;
    let file = null, uploadId = sessionStorage.getItem('rvp-upload-id'), paused = false, cancelled = false;
    let active = new Set(), completed = new Set(), total = 0, startedAt = 0, sasUrl = '';

    function setStatus(text, error = false) { $('uploadStatus').textContent = text; $('uploadError').textContent = error ? text : ''; }
    function formatBytes(n) { return n >= 1024 ** 3 ? (n / 1024 ** 3).toFixed(2) + ' GiB' : (n / 1024 ** 2).toFixed(1) + ' MiB'; }
    function updateProgress(activeBytes = 0) {
        const bytes = Math.min(file?.size || 0, completed.size * blockSize + activeBytes);
        const percent = file?.size ? Math.min(100, bytes / file.size * 100) : 0;
        $('uploadProgress').value = percent; $('progressText').textContent = percent.toFixed(1) + '%';
        $('sizeText').textContent = 'Dateigröße: ' + (file ? formatBytes(file.size) : '—');
        const seconds = Math.max(.1, (Date.now() - startedAt) / 1000);
        const rate = bytes / seconds;
        $('speedText').textContent = 'Geschwindigkeit: ' + (rate > 0 ? formatBytes(rate) + '/s' : '—');
        $('etaText').textContent = 'Restzeit: ' + (rate > 0 && bytes < (file?.size || 0) ? Math.ceil(((file.size - bytes) / rate)) + ' s' : '—');
    }
    function chooseFile(list) {
        const candidate = list?.[0]; if (!candidate) return;
        if (!candidate.name.toLowerCase().endsWith('.mp4')) { file = null; setStatus('Nur Dateien mit MP4-Endung sind zulässig. MOV/QuickTime wird nicht umgedeutet.', true); return; }
        file = candidate; completed.clear(); $('uploadDone').hidden = true; updateProgress();
        setStatus('Ausgewählt: ' + file.name + ' · ' + formatBytes(file.size));
    }
    fileInput.addEventListener('change', () => chooseFile(fileInput.files));
    $('galleryButton').addEventListener('click', () => { fileInput.removeAttribute('capture'); fileInput.click(); });
    $('cloudButton').addEventListener('click', () => fileInput.click());
    $('cameraButton').addEventListener('click', () => { fileInput.setAttribute('capture', 'environment'); fileInput.click(); });
    drop.addEventListener('dragover', e => { e.preventDefault(); drop.classList.add('dragover'); });
    drop.addEventListener('dragleave', () => drop.classList.remove('dragover'));
    drop.addEventListener('drop', e => { e.preventDefault(); drop.classList.remove('dragover'); chooseFile(e.dataTransfer.files); });
    drop.addEventListener('keydown', e => { if (e.target === drop && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); fileInput.click(); } });

    async function startSession() {
        const title = $('videoTitle').value.trim();
        if (!file || !title) throw new Error('Bitte MP4-Datei und Videotitel angeben.');
        const response = await fetch('/api/uploads/start', {
            method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': formToken },
            body: JSON.stringify({ fileName: file.name, sizeBytes: file.size, title, description: $('videoDescription').value, existingUploadId: uploadId })
        });
        const result = await response.json();
        if (!response.ok) {
            if (uploadId && response.status === 400) { uploadId = null; sessionStorage.removeItem('rvp-upload-id'); return startSession(); }
            throw new Error(result.error || 'Upload-Sitzung konnte nicht angelegt werden.');
        }
        uploadId = result.uploadId; sasUrl = result.sasUrl; sessionStorage.setItem('rvp-upload-id', uploadId);
        for (const id of result.uploadedBlockIds || []) completed.add(id);
        return result;
    }
    function blockId(index) { return btoa('block-' + String(index).padStart(8, '0')); }
    function putBlock(url, blob, index) {
        return new Promise((resolve, reject) => {
            const xhr = new XMLHttpRequest(); active.add(xhr);
            const target = new URL(url); target.searchParams.set('comp', 'block'); target.searchParams.set('blockid', blockId(index));
            xhr.open('PUT', target); xhr.setRequestHeader('x-ms-version', '2022-11-02'); xhr.setRequestHeader('Content-Type', 'application/octet-stream');
            xhr.upload.onprogress = e => { if (e.lengthComputable) updateProgress(e.loaded); };
            xhr.onload = () => { active.delete(xhr); xhr.status >= 200 && xhr.status < 300 ? resolve() : reject(new Error('Storage-Fehler beim Block (' + xhr.status + ').')); };
            xhr.onerror = () => { active.delete(xhr); reject(new Error('Netzwerkfehler beim Upload-Block. Fortsetzen versucht bestätigte Blöcke beizubehalten.')); };
            xhr.onabort = () => { active.delete(xhr); reject(new Error('Upload unterbrochen.')); };
            xhr.send(blob);
        });
    }
    function commitBlocks(url) {
        return new Promise((resolve, reject) => {
            const xhr = new XMLHttpRequest(); const target = new URL(url);
            target.searchParams.set('comp', 'blocklist'); target.searchParams.delete('blockid');
            xhr.open('PUT', target); xhr.setRequestHeader('x-ms-version', '2022-11-02'); xhr.setRequestHeader('Content-Type', 'application/xml');
            xhr.onload = () => xhr.status >= 200 && xhr.status < 300 ? resolve() : reject(new Error('Storage konnte die MP4-Blöcke nicht finalisieren (' + xhr.status + ').'));
            xhr.onerror = () => reject(new Error('Netzwerkfehler beim Finalisieren der Blöcke.'));
            const blocks = Array.from({ length: total }, (_, i) => '<Latest>' + blockId(i) + '</Latest>').join('');
            xhr.send('<?xml version="1.0" encoding="utf-8"?><BlockList>' + blocks + '</BlockList>');
        });
    }
    async function uploadBlocks(settings) {
        total = Math.ceil(file.size / settings.blockSizeBytes); startedAt = Date.now(); paused = false; cancelled = false;
        const queue = Array.from({ length: total }, (_, i) => i).filter(i => !completed.has(blockId(i)));
        let next = 0; let firstError = null;
        async function worker() {
            while (!paused && !cancelled && next < queue.length) {
                const index = queue[next++];
                try { await putBlock(sasUrl, file.slice(index * settings.blockSizeBytes, Math.min(file.size, (index + 1) * settings.blockSizeBytes)), index); completed.add(blockId(index)); updateProgress(); }
                catch (error) { if (!paused && !cancelled) firstError ||= error; }
            }
        }
        await Promise.all(Array.from({ length: settings.parallelism }, worker));
        if (cancelled) throw new Error('Upload wurde abgebrochen.');
        if (paused) { setStatus('Pausiert. Fortsetzen kann bestätigte Blöcke wiederverwenden.'); return false; }
        if (firstError) throw firstError;
        if (completed.size !== total) throw new Error('Nicht alle Blöcke wurden bestätigt. Fortsetzen, um erneut zu versuchen.');
        await commitBlocks(sasUrl);
        const response = await fetch('/api/uploads/' + encodeURIComponent(uploadId) + '/complete', {
            method: 'POST', credentials: 'same-origin', headers: { 'X-CSRF-TOKEN': formToken }
        });
        const result = await response.json();
        if (!response.ok) throw new Error(result.error || 'Serverprüfung ist fehlgeschlagen.');
        sessionStorage.removeItem('rvp-upload-id'); uploadId = null;
        $('uploadProgress').value = 100; $('progressText').textContent = '100%'; $('uploadDone').hidden = false;
        setStatus('MP4 geprüft und Version gespeichert.'); return true;
    }
    $('startButton').addEventListener('click', async () => {
        $('uploadError').textContent = '';
        try { const settings = await startSession(); await uploadBlocks(settings); }
        catch (error) { setStatus(error.message, true); }
    });
    $('pauseButton').addEventListener('click', () => { paused = true; for (const xhr of active) xhr.abort(); setStatus('Upload wird pausiert …'); });
    $('resumeButton').addEventListener('click', async () => {
        try { const settings = await startSession(); await uploadBlocks(settings); }
        catch (error) { setStatus(error.message, true); }
    });
    $('cancelButton').addEventListener('click', async () => {
        cancelled = true; paused = true; for (const xhr of active) xhr.abort();
        if (uploadId) {
            try { await fetch('/api/uploads/' + encodeURIComponent(uploadId), { method: 'DELETE', headers: { 'X-CSRF-TOKEN': formToken }, credentials: 'same-origin' }); }
            catch { /* Session expiry cleanup removes the temporary blob if offline. */ }
        }
        sessionStorage.removeItem('rvp-upload-id'); uploadId = null; completed.clear(); $('uploadProgress').value = 0; setStatus('Upload abgebrochen. Temporäre Daten werden entfernt.');
    });
    $('startButton').addEventListener('click', () => { $('pauseButton').disabled = false; $('resumeButton').disabled = false; $('cancelButton').disabled = false; });
    $('resumeButton').addEventListener('click', () => { $('pauseButton').disabled = false; $('cancelButton').disabled = false; });
    $('cancelButton').addEventListener('click', () => { $('pauseButton').disabled = true; $('resumeButton').disabled = true; $('cancelButton').disabled = true; });
})();
