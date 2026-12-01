const _observers = new Map();

export function observe(key, element, reference) {
    disconnect(key);
    let previousWidth;
    const registration = { observer:null, timer:null, frame:null };
    registration.observer = new ResizeObserver(entries => {
        const width = entries[0]?.contentRect.width ?? 0;
        if (previousWidth === undefined) { previousWidth = width; return; }
        // Ignore height-only changes caused by the grid's own layout pass.
        if (Math.abs(width - previousWidth) < 1) return;
        const expanded = width > 0 && width > previousWidth;
        previousWidth = width;
        clearTimeout(registration.timer);
        cancelAnimationFrame(registration.frame);
        if (!expanded) return;
        // Let responsive styles and the native grid resize settle, then measure content once.
        registration.timer = setTimeout(() => {
            registration.frame = requestAnimationFrame(() => {
                if (_observers.get(key) !== registration || !element.isConnected) return;
                reference.invokeMethodAsync("HandleExpanded").catch(() => {
                    // Navigation can dispose the component while a resize callback is in transit.
                });
            });
        }, 150);
    });
    _observers.set(key, registration);
    registration.observer.observe(element);
}

export function disconnect(key) {
    const registration = _observers.get(key);
    if (!registration) return;
    registration.observer.disconnect();
    clearTimeout(registration.timer);
    cancelAnimationFrame(registration.frame);
    _observers.delete(key);
}
