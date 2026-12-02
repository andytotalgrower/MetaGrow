const _registrations = new WeakMap();

export function focusCell(root, row, column) {
    const input = root.querySelector(`[data-rate-row="${row}"][data-rate-column="${column}"] input`);
    if (!input || input.disabled) return false;
    input.focus({ preventScroll: true });
    input.select();
    input.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    return true;
}

export function connect(root, receiver) {
    if (!root?.isConnected) return;
    disconnect(root);
    const document = root.ownerDocument;
    let selectionInput = null;
    const stopSelecting = () => { selectionInput = null; };
    const selectFocusedText = () => {
        const input = selectionInput;
        if (!input) return;
        if (!input.isConnected || document.activeElement !== input) { stopSelecting(); return; }
        // Formatting and Blazor updates can reset the caret after focus. Keep the full value
        // selected until the user's next edit/click, including when its formatted length changes.
        if (input.selectionStart !== 0 || input.selectionEnd !== input.value.length) input.select();
    };
    // Capture before the numeric editor consumes arrows: these keys navigate the matrix instead of stepping rates.
    const keydown = event => {
        stopSelecting();
        const cell = event.target.closest('[data-rate-row]');
        if (!cell || event.target.tagName !== 'INPUT' || event.ctrlKey || event.metaKey || event.altKey) return;
        let row = Number(cell.dataset.rateRow), column = Number(cell.dataset.rateColumn);
        const columns = root.querySelectorAll('[data-rate-row="0"]').length;
        switch (event.key) {
            case 'Enter': row += event.shiftKey ? -1 : 1; break;
            case 'ArrowUp': row--; break;
            case 'ArrowDown': row++; break;
            case 'ArrowLeft': column--; break;
            case 'ArrowRight': column++; break;
            case 'Tab':
                column += event.shiftKey ? -1 : 1;
                if (column >= columns) { row++; column = 0; }
                if (column < 0) { row--; column = columns - 1; }
                break;
            default: return;
        }
        // Let Tab leave at either boundary; never trap keyboard users inside the table.
        if (focusCell(root, row, column) || event.key !== 'Tab') {
            event.preventDefault(); event.stopImmediatePropagation();
        }
    };
    const focus = event => {
        const input = event.target;
        selectionInput = input.matches('[data-rate-row] input') ? input : null;
        selectFocusedText();
    };
    const paste = event => {
        stopSelecting();
        const cell = event.target.closest('[data-rate-row]');
        const text = event.clipboardData?.getData('text/plain');
        if (!cell || !text || !/[\t\n\r]/.test(text)) return;
        event.preventDefault();
        receiver.invokeMethodAsync('PasteRates', Number(cell.dataset.rateRow), Number(cell.dataset.rateColumn), text);
    };
    root.addEventListener('keydown', keydown, true);
    root.addEventListener('focusin', focus);
    root.addEventListener('paste', paste, true);
    root.addEventListener('pointerdown', stopSelecting, true);
    root.addEventListener('beforeinput', stopSelecting, true);
    document.addEventListener('selectionchange', selectFocusedText);
    _registrations.set(root, { keydown, focus, paste, stopSelecting, selectFocusedText, document });
}

export function disconnect(root) {
    const registration = _registrations.get(root);
    if (!registration) return;
    root.removeEventListener('keydown', registration.keydown, true);
    root.removeEventListener('focusin', registration.focus);
    root.removeEventListener('paste', registration.paste, true);
    root.removeEventListener('pointerdown', registration.stopSelecting, true);
    root.removeEventListener('beforeinput', registration.stopSelecting, true);
    registration.document.removeEventListener('selectionchange', registration.selectFocusedText);
    _registrations.delete(root);
}
