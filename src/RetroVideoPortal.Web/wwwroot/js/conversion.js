(() => {
    // Aktualisiert den Konvertierungsstatus, solange noch Videos in Arbeit sind.
    const cells = () => [...document.querySelectorAll('[data-conversion][data-final="false"]')];
    async function refresh() {
        if (!cells().length) return;
        if (!document.hidden) {
            try {
                const response = await fetch('/api/videos/conversion', { credentials: 'same-origin' });
                if (response.ok) {
                    const states = new Map((await response.json()).map(x => [x.id, x]));
                    for (const cell of cells()) {
                        const state = states.get(cell.dataset.conversion);
                        if (!state) continue;
                        cell.querySelector('span').textContent = state.text;
                        const bar = cell.querySelector('progress');
                        if (bar) bar.hidden = state.final;
                        // Ohne value-Attribut zeigt der Browser einen laufenden, unbestimmten Balken.
                        if (bar && state.percent === null) bar.removeAttribute("value");
                        else if (bar) bar.value = state.percent;
                        cell.dataset.final = String(state.final);
                    }
                }
            } catch { /* nächster Versuch */ }
        }
        window.setTimeout(refresh, 10000);
    }
    window.setTimeout(refresh, 10000);
})();
