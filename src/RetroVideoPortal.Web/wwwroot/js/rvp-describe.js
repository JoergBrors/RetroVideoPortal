/* KI-Beschreibung der Standbilder (window.RVP.ai). Nur auf ausdrücklichen Klick; die Bilder gehen an die
   Portal-API (/api/describe). Ist der Anbieter extern (OpenAI), wird vorher je Aufruf um Zustimmung gefragt.
   Ergebnis ist ein unverifizierter Vorschlag.
   Abhängigkeit: rvp-common.js, rvp-frames.js. */
(() => {
    const RVP = window.RVP;
    const client = RVP.createPortalClient({});

    const toBase64 = blob => new Promise((resolve, reject) => {
        const reader = new FileReader();
        reader.onload = () => resolve(String(reader.result).split(',')[1] || '');
        reader.onerror = () => reject(new Error('Bild konnte nicht gelesen werden.'));
        reader.readAsDataURL(blob);
    });

    /** Liefert { enabled, model, maxImages, localOnly } oder null, wenn die API nicht erreichbar ist. */
    async function status() {
        try {
            const response = await client.request('/api/describe/status', { credentials: 'same-origin' }, false);
            return response.ok ? await RVP.readResponse(response) : null;
        } catch { return null; }
    }

    /** describe(blobs) → { title, description, model, imageCount, source, verified }; wirft Error mit .code und .status. */
    async function describe(blobs, externalConsent = false) {
        const images = await Promise.all(blobs.map(toBase64));
        const response = await client.post('/api/describe', { images, externalConsent }, false);
        const result = await RVP.readResponse(response);
        if (!response.ok) {
            const error = new Error(result.error || result.title || 'Die Beschreibung konnte nicht erzeugt werden.');
            error.status = response.status; error.code = result.code; throw error;
        }
        return result;
    }

    /** Wählt gleichmäßig höchstens `max` Bilder aus (in zeitlicher Reihenfolge). */
    function pick(frames, max) {
        if (frames.length <= max) return frames.map(f => f.blob);
        return Array.from({ length: max }, (_, i) => frames[Math.round(i * (frames.length - 1) / (max - 1 || 1))].blob);
    }

    /** Reiht ein gespeichertes Video in den OpenAI-Batch ein; Ergebnis erscheint in der Videobibliothek. */
    async function queueBatch(videoId, blobs) {
        const images = await Promise.all(blobs.map(toBase64));
        const response = await client.post('/api/describe/batch/' + encodeURIComponent(videoId), { images, externalConsent: true }, false);
        if (!response.ok) throw new Error((await RVP.readResponse(response)).error || 'Batch-Auftrag wurde nicht angenommen.');
    }

    // Wird von upload.js nach erfolgreichem Upload aufgerufen. Bilder werden sofort (synchron) festgehalten.
    async function queueBatchIfChosen(videoId, file) {
        const current = RVP.frames?.current, choice = RVP.$('describeBatch');
        if (!videoId || !choice?.checked || !file || current?.file !== file) return;
        const blobs = pick(current.result.frames, Number(choice.dataset.maxImages) || 6);
        const note = RVP.$('describeStatus');
        try {
            await queueBatch(videoId, blobs);
            note.textContent = 'Batch-Beschreibung angefordert. Das Ergebnis erscheint innerhalb von 24 Stunden in der Videobibliothek.';
        } catch (error) { note.textContent = error.message || 'Batch-Auftrag fehlgeschlagen.'; }
    }

    RVP.ai = { status, describe, pick, queueBatch, queueBatchIfChosen };

    // --- UI (nur wenn das Panel existiert) ---
    const button = RVP.$('describeButton');
    if (!button) return;
    const box = RVP.$('describeResult'), note = RVP.$('describeStatus');
    let info = null, busy = false, suggestion = null;

    const reset = () => { box.hidden = true; suggestion = null; note.textContent = ''; };
    document.addEventListener('rvp:frames-cleared', () => { button.hidden = true; reset(); });
    document.addEventListener('rvp:frames-ready', async () => {
        reset();
        info ??= await status();
        const batchRow = RVP.$('describeBatchRow');
        if (batchRow) {
            batchRow.hidden = !(info?.batchAvailable);
            RVP.$('describeBatch').dataset.maxImages = info?.maxImages ?? 6;
        }
        button.hidden = !(info?.enabled);
        if (info) button.textContent = info.localOnly ? 'Beschreibung vorschlagen (lokale KI)' : 'Beschreibung vorschlagen (OpenAI)';
        if (info && !info.enabled) note.textContent = 'KI-Beschreibung ist nicht aktiviert (Administrator: AiDescription:Enabled).';
    });

    button.addEventListener('click', async () => {
        const current = RVP.frames.current; if (!current || busy) return;
        const external = info?.localOnly === false;
        const blobs = pick(current.result.frames, info?.maxImages ?? 6);
        if (external && !window.confirm(blobs.length + ' Standbilder aus Ihrem Video werden zur Beschreibung an den externen Dienst OpenAI übertragen. Fortfahren?')) return;
        busy = true; button.disabled = true; reset();
        note.textContent = 'Beschreibung wird erzeugt … das kann etwas dauern.';
        try {
            suggestion = await describe(blobs, external);
            RVP.$('describeTitle').textContent = suggestion.title || '(kein Titel erkannt)';
            RVP.$('describeText').textContent = suggestion.description;
            box.hidden = false;
            note.textContent = 'KI-Vorschlag (' + suggestion.model + ', ' + (external ? 'OpenAI' : 'lokal') + ', nicht verifiziert). Bitte prüfen, bevor Sie ihn übernehmen.';
        } catch (error) {
            note.textContent = error.code === 'AI_BUSY' ? 'Es läuft gerade eine andere Beschreibung. Bitte gleich erneut versuchen.'
                : error.code === 'AI_DISABLED' ? 'KI-Beschreibung ist nicht aktiviert.' : (error.message || 'Beschreibung fehlgeschlagen.');
        } finally { busy = false; button.disabled = false; }
    });

    RVP.$('describeApply').addEventListener('click', () => {
        if (!suggestion) return;
        const title = RVP.$('videoTitle'), description = RVP.$('videoDescription');
        if (suggestion.title && !title.value.trim()) title.value = suggestion.title.slice(0, 120);
        description.value = suggestion.description.slice(0, 2000);
        note.textContent = 'Vorschlag übernommen. Titel und Beschreibung bleiben editierbar.';
    });
})();
