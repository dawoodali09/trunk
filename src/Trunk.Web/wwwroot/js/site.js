// Shared helpers. No inline scripts are used anywhere so the Content-Security-Policy can stay strict.
(function () {
    'use strict';

    const meta = document.querySelector('meta[name="csrf-token"]');

    window.trunk = {
        csrfToken: () => (meta ? meta.content : ''),

        formatSize(bytes) {
            if (bytes < 1024) return bytes + ' B';
            if (bytes < 1024 * 1024) return (bytes / 1024).toFixed(1) + ' KB';
            if (bytes < 1024 * 1024 * 1024) return (bytes / (1024 * 1024)).toFixed(1) + ' MB';
            return (bytes / (1024 * 1024 * 1024)).toFixed(2) + ' GB';
        },

        escapeHtml(text) {
            const div = document.createElement('div');
            div.textContent = text;
            return div.innerHTML;
        },
    };

    // Confirmation for destructive forms: <form data-confirm="Are you sure?">
    document.addEventListener('submit', (e) => {
        const form = e.target;
        if (form instanceof HTMLFormElement && form.dataset.confirm && !window.confirm(form.dataset.confirm)) {
            e.preventDefault();
        }
    });

    // Width for meters and progress bars without inline style attributes: <span data-width="42">
    document.querySelectorAll('[data-width]').forEach((el) => {
        el.style.width = Math.min(100, Math.max(0, Number(el.dataset.width) || 0)) + '%';
    });

    // Show an element only while a radio group has a given value: <div data-show-when="QuotaMode=Custom">
    document.querySelectorAll('[data-show-when]').forEach((el) => {
        const [name, value] = el.dataset.showWhen.split('=');
        const form = el.closest('form') || document;
        const radios = form.querySelectorAll('input[type="radio"][name="' + name + '"]');
        const update = () => {
            const checked = form.querySelector('input[type="radio"][name="' + name + '"]:checked');
            el.classList.toggle('is-hidden', !checked || checked.value !== value);
        };
        radios.forEach((r) => r.addEventListener('change', update));
        update();
    });

    // GET filter forms: <form data-autosubmit> applies dropdown changes immediately and leaves empty fields out of the URL.
    document.querySelectorAll('form[data-autosubmit]').forEach((form) => {
        form.querySelectorAll('select').forEach((select) => {
            select.addEventListener('change', () => form.requestSubmit());
        });
        form.addEventListener('submit', () => {
            form.querySelectorAll('input[name], select[name]').forEach((field) => {
                if (field.value === '') field.disabled = true;
            });
        });
    });

    // Re-enable fields disabled above when the page is restored from the back/forward cache.
    window.addEventListener('pageshow', () => {
        document.querySelectorAll('form[data-autosubmit] [disabled]').forEach((field) => { field.disabled = false; });
    });
})();
