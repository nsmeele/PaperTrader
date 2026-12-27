// Crosshair and tooltip run in the browser, so hovering causes no server round trips.
export function attach(root) {
    const plot = root.querySelector('.plot');
    const cross = root.querySelector('.cross');
    const tip = root.querySelector('.tip');
    let source, data, current = -1;

    const hide = () => { cross.hidden = tip.hidden = true; current = -1; };
    const load = () => { if (source !== root.dataset.chart) data = JSON.parse(source = root.dataset.chart); };

    plot.addEventListener('pointermove', e => {
        load();
        const box = plot.getBoundingClientRect();
        const at = (e.clientX - box.left) / box.width;
        let low = 0, high = data.x.length - 1;
        while (high - low > 1) {
            const mid = (low + high) >> 1;
            if (data.x[mid] < at) low = mid; else high = mid;
        }
        show(at - data.x[low] < data.x[high] - at ? low : high);
    });

    function show(i) {
        current = i;
        const box = plot.getBoundingClientRect();

        const title = document.createElement('strong');
        title.textContent = data.label[i];
        tip.replaceChildren(title, ...data.series.map((s, n) => {
            const row = document.createElement('div');
            const key = document.createElement('i');
            key.className = `key s${n + 1}`;
            row.append(key, `${s.name}: ${s.text[i]}`);
            return row;
        }));
        cross.hidden = tip.hidden = false;
        cross.style.left = `${data.x[i] * 100}%`;
        const x = data.x[i] * box.width;
        tip.style.left = `${x + 12 + tip.offsetWidth > box.width ? Math.max(x - tip.offsetWidth - 12, 0) : x + 12}px`;
    }

    plot.addEventListener('keydown', e => {
        if (e.key === 'Escape') return hide();
        load();
        const last = data.x.length - 1;
        const from = current < 0 ? last : Math.min(current, last);
        // Long histories move in steps of about 2%, or one point at a time with Shift.
        const step = e.shiftKey ? 1 : Math.max(1, Math.round(last / 50));
        const to = { ArrowLeft: from - step, ArrowRight: from + step, Home: 0, End: last }[e.key];
        if (to === undefined) return;
        e.preventDefault();
        show(Math.max(0, Math.min(last, to)));
    });
    plot.addEventListener('blur', hide);
    plot.addEventListener('pointerleave', hide);
}
