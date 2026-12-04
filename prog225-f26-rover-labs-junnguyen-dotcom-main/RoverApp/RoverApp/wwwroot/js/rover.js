// JS helpers for the GalaxyRVR controller: touch joystick, keyboard driving, and video frames.
window.rover = {
    /** Virtual joystick. Reports x (right +) and y (forward +) in -1..1 to dotnet.OnJoystick. */
    attachJoystick(base, knob, dotnet) {
        let pointerId = null;
        let pending = null;
        let frameRequested = false;

        const report = (x, y) => {
            knob.style.transform = `translate(${x * 50}%, ${-y * 50}%)`;
            pending = [x, y];
            if (frameRequested) return;
            frameRequested = true;
            requestAnimationFrame(() => {
                frameRequested = false;
                dotnet.invokeMethodAsync('OnJoystick', pending[0], pending[1]);
            });
        };

        const move = (e) => {
            const rect = base.getBoundingClientRect();
            const radius = rect.width / 2;
            let x = (e.clientX - rect.left - radius) / radius;
            let y = -(e.clientY - rect.top - radius) / radius;
            const length = Math.hypot(x, y);
            if (length > 1) { x /= length; y /= length; }
            report(x, y);
        };

        const down = (e) => {
            if (pointerId !== null) return;
            pointerId = e.pointerId;
            base.setPointerCapture(pointerId);
            move(e);
        };
        const onMove = (e) => { if (e.pointerId === pointerId) move(e); };
        const up = (e) => {
            if (e.pointerId !== pointerId) return;
            pointerId = null;
            report(0, 0);
        };

        base.addEventListener('pointerdown', down);
        base.addEventListener('pointermove', onMove);
        base.addEventListener('pointerup', up);
        base.addEventListener('pointercancel', up);

        return {
            dispose() {
                base.removeEventListener('pointerdown', down);
                base.removeEventListener('pointermove', onMove);
                base.removeEventListener('pointerup', up);
                base.removeEventListener('pointercancel', up);
            }
        };
    },

    /** WASD / arrow keys drive, Space stops. Reports through the same OnJoystick callback. */
    attachKeyboard(dotnet) {
        const held = new Set();
        const keys = {
            KeyW: 'up', ArrowUp: 'up', KeyS: 'down', ArrowDown: 'down',
            KeyA: 'left', ArrowLeft: 'left', KeyD: 'right', ArrowRight: 'right',
        };
        const isTyping = () => ['INPUT', 'TEXTAREA', 'SELECT'].includes(document.activeElement?.tagName)
            && document.activeElement.type !== 'range';

        const send = () => {
            const x = (held.has('right') ? 1 : 0) - (held.has('left') ? 1 : 0);
            const y = (held.has('up') ? 1 : 0) - (held.has('down') ? 1 : 0);
            dotnet.invokeMethodAsync('OnJoystick', x, y);
        };

        const down = (e) => {
            if (isTyping()) return;
            if (e.code === 'Space') { e.preventDefault(); held.clear(); dotnet.invokeMethodAsync('OnStop'); return; }
            const dir = keys[e.code];
            if (!dir) return;
            e.preventDefault();
            if (held.has(dir)) return; // ignore key repeat
            held.add(dir);
            send();
        };
        const up = (e) => {
            const dir = keys[e.code];
            if (dir && held.delete(dir)) send();
        };
        const blur = () => { if (held.size) { held.clear(); send(); } };

        window.addEventListener('keydown', down);
        window.addEventListener('keyup', up);
        window.addEventListener('blur', blur);

        return {
            dispose() {
                window.removeEventListener('keydown', down);
                window.removeEventListener('keyup', up);
                window.removeEventListener('blur', blur);
            }
        };
    },

    /** Shows a JPEG frame (Uint8Array from .NET) in an <img>. */
    showFrame(img, bytes) {
        const url = URL.createObjectURL(new Blob([bytes], { type: 'image/jpeg' }));
        const previous = img.dataset.blobUrl;
        img.dataset.blobUrl = url;
        img.src = url;
        if (previous) URL.revokeObjectURL(previous);
    },
};
