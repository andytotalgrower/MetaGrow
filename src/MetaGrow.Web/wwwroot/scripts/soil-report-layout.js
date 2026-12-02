const _observers = new WeakMap();
const _minimumPadding = .5;
const _maximumPadding = 8;

function fitTable(page, viewportHeight) {
    // Review notes and inline AI rows extend the card without squeezing the saved report.
    const content = page.querySelector('[data-fit-content]') ?? page;
    const rows = content.querySelectorAll('tbody tr:not(.section-row):not(.tissue-sources):not([data-fit-exclude])');
    if (!rows.length) return;
    const style = getComputedStyle(page);
    // Include the card's outer margins, scrollbar rounding and borders in the available space.
    const budget = viewportHeight - parseFloat(style.marginTop) - parseFloat(style.marginBottom) - 4;
    page.style.setProperty('--report-row-padding', `${_minimumPadding}px`);
    // Type sizes come from the report stylesheet, shared with Status Overview. Only
    // padding adapts: a very long table keeps that readable type and scrolls as one table.
    const excludedHeight = Array.from(content.querySelectorAll('tr[data-fit-exclude]'))
        .reduce((height, row) => height + row.getBoundingClientRect().height, 0);
    const fittedHeight = (content === page ? page.getBoundingClientRect().height
        : content.getBoundingClientRect().height + parseFloat(style.paddingTop) + parseFloat(style.paddingBottom)
            + parseFloat(style.borderTopWidth) + parseFloat(style.borderBottomWidth)) - excludedHeight;
    const spare = Math.max(0, budget - fittedHeight);
    const padding = Math.min(_maximumPadding, _minimumPadding + spare / (rows.length * 2));
    // Round down so fractional pixel distribution cannot push the last row below the viewport.
    page.style.setProperty('--report-row-padding', `${Math.floor(padding * 4) / 4}px`);
}

export function observe(root) {
    // Navigation can remove the report while its interop module is still loading.
    if (!root?.isConnected) return;
    if (_observers.has(root)) { _observers.get(root).queue(); return; }
    const viewport = root.closest('.report-scroll');
    const registration = { observer:null, frame:null, queue:null, load:null, width:null };
    registration.queue = () => {
        if (registration.frame !== null) return;
        registration.frame = requestAnimationFrame(() => {
            registration.frame = null;
            if (_observers.get(root) !== registration || !root.isConnected || matchMedia('print').matches) return;
            // The staff workspace already reserves toolbar/footer space in this scroll container.
            // Standalone/shared reports use the visible browser height instead.
            const height = viewport?.clientHeight ?? document.documentElement.clientHeight - 24;
            if (height <= 0) return;
            for (const page of root.querySelectorAll('[data-fit-table]')) fitTable(page, height);
        });
    };
    registration.observer = new ResizeObserver(entries => {
        for (const entry of entries) {
            if (entry.target === viewport) { registration.queue(); continue; }
            // Changing row padding changes document height; only width changes need another fit.
            if (registration.width !== entry.contentRect.width) {
                registration.width = entry.contentRect.width;
                registration.queue();
            }
        }
    });
    registration.load = registration.queue;
    _observers.set(root, registration);
    registration.observer.observe(root);
    if (viewport) registration.observer.observe(viewport);
    root.addEventListener('load', registration.load, true);
    window.addEventListener('resize', registration.queue);
    window.addEventListener('afterprint', registration.queue);
    // Web fonts and brand images can settle after the first report render.
    document.fonts?.ready.then(() => { if (_observers.get(root) === registration) registration.queue(); });
    registration.queue();
}

export function disconnect(root) {
    const registration = _observers.get(root);
    if (!registration) return;
    registration.observer.disconnect();
    cancelAnimationFrame(registration.frame);
    root.removeEventListener('load', registration.load, true);
    window.removeEventListener('resize', registration.queue);
    window.removeEventListener('afterprint', registration.queue);
    _observers.delete(root);
}
