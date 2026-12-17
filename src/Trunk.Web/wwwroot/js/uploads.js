// Chunked uploads for the "My files" page. Each file is sent in chunks (5 MB by default, set by the server)
// so every request stays well under Cloudflare's body limit. No inline script: loaded via the Scripts section.
(function () {
    'use strict';

    const dropZone = document.getElementById('dropZone');
    const fileInput = document.getElementById('fileInput');
    const queue = document.getElementById('uploadQueue');
    const list = document.getElementById('uploadList');
    if (!dropZone || !fileInput || !queue || !list) return;

    const FILE_PARALLELISM = 2;
    const CHUNK_PARALLELISM = 3;
    const MAX_RETRIES = 3;
    const FINALISE_POLL_MS = 3000;
    const FINALISE_TIMEOUT_MS = 2 * 60 * 60 * 1000;
    const maxBytes = Number(dropZone.dataset.maxBytes) || 0;
    const { formatSize, csrfToken } = window.trunk;

    const pending = [];
    let active = 0;
    let succeeded = 0;
    let reloadTimer = null;

    // Drag and drop
    ['dragenter', 'dragover', 'dragleave', 'drop'].forEach((name) => {
        dropZone.addEventListener(name, prevent);
        document.body.addEventListener(name, prevent);
    });
    ['dragenter', 'dragover'].forEach((name) => dropZone.addEventListener(name, () => dropZone.classList.add('drag-over')));
    ['dragleave', 'drop'].forEach((name) => dropZone.addEventListener(name, () => dropZone.classList.remove('drag-over')));
    dropZone.addEventListener('drop', (e) => addFiles(e.dataTransfer.files));

    // Click / tap / keyboard
    dropZone.addEventListener('click', (e) => { if (e.target !== fileInput) fileInput.click(); });
    dropZone.addEventListener('keydown', (e) => {
        if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); fileInput.click(); }
    });
    fileInput.addEventListener('change', () => { addFiles(fileInput.files); fileInput.value = ''; });

    window.addEventListener('beforeunload', (e) => {
        if (active > 0 || pending.length > 0) { e.preventDefault(); e.returnValue = ''; }
    });

    function prevent(e) { e.preventDefault(); e.stopPropagation(); }

    function addFiles(files) {
        if (!files || files.length === 0) return;
        queue.classList.remove('hidden');
        clearTimeout(reloadTimer);

        Array.from(files).forEach((file) => {
            const ui = createItem(file);
            const problem = validate(file);
            if (problem) {
                fail(ui, problem);
                return;
            }
            pending.push({ file, ui });
        });
        pump();
    }

    function validate(file) {
        if (file.size === 0) return 'The file is empty.';
        if (maxBytes > 0 && file.size > maxBytes) return 'Too large (max ' + formatSize(maxBytes) + ').';
        return null;
    }

    function pump() {
        while (active < FILE_PARALLELISM && pending.length > 0) {
            const job = pending.shift();
            active++;
            upload(job.file, job.ui)
                .then(() => { succeeded++; complete(job.ui); })
                .catch((err) => fail(job.ui, err.message || 'Upload failed.'))
                .finally(() => { active--; pump(); maybeReload(); });
        }
    }

    function maybeReload() {
        if (active === 0 && pending.length === 0 && succeeded > 0) {
            reloadTimer = setTimeout(() => location.reload(), 1200);
        }
    }

    async function upload(file, ui) {
        status(ui, 'Starting…');
        const start = await api('POST', '/api/uploads', JSON.stringify({ fileName: file.name, sizeBytes: file.size }), 'application/json');
        const { uploadId, chunkSize, totalChunks } = start;
        let done = 0;
        let next = 0;

        try {
            const worker = async () => {
                while (next < totalChunks) {
                    const index = next++;
                    const blob = file.slice(index * chunkSize, Math.min((index + 1) * chunkSize, file.size));
                    await withRetry(() => api('PUT', '/api/uploads/' + uploadId + '/chunks/' + index, blob, 'application/octet-stream'));
                    done++;
                    const percent = (done / totalChunks) * 100;
                    progress(ui, percent);
                    status(ui, 'Uploading… ' + Math.round(percent) + '%' + (totalChunks > 1 ? ' (chunk ' + done + '/' + totalChunks + ')' : ''));
                }
            };
            await Promise.all(Array.from({ length: Math.min(CHUNK_PARALLELISM, totalChunks) }, worker));
        } catch (err) {
            next = totalChunks; // stop remaining workers
            api('DELETE', '/api/uploads/' + uploadId, null, null).catch(() => { });
            throw err;
        }

        // Never abort here: the server may still be assembling the file after a timeout.
        status(ui, 'Finalising…');
        try {
            await finalise(uploadId, ui);
        } catch (err) {
            // The server refuses to abort an upload that is still being assembled, so this only frees a dead session.
            api('DELETE', '/api/uploads/' + uploadId, null, null).catch(() => { });
            throw err;
        }
    }

    // Big files can take longer to assemble than the CDN allows for one request (524). The server keeps going,
    // so on a timeout or network error we poll the upload's status instead of failing.
    async function finalise(uploadId, ui) {
        let result = null;
        try {
            result = await api('POST', '/api/uploads/' + uploadId + '/complete', null, null);
        } catch (err) {
            if (!err.retryable) throw err;
        }
        if (result && result.state === 'complete') return;

        const started = Date.now();
        let completeAttempts = 1;
        while (Date.now() - started < FINALISE_TIMEOUT_MS) {
            await new Promise((r) => setTimeout(r, FINALISE_POLL_MS));
            let state;
            try {
                state = (await api('GET', '/api/uploads/' + uploadId, null, null)).state;
            } catch (err) {
                if (!err.retryable) throw err;
                continue;
            }
            if (state === 'complete') return;
            if (state === 'finalising') {
                status(ui, 'Finalising… (large file, ' + Math.round((Date.now() - started) / 1000) + 's)');
                continue;
            }
            // 'uploading': assembly stopped without finishing (e.g. server restart), so ask again.
            if (completeAttempts++ >= MAX_RETRIES) throw new Error('The server could not finish this upload. Try again.');
            try {
                result = await api('POST', '/api/uploads/' + uploadId + '/complete', null, null);
                if (result && result.state === 'complete') return;
            } catch (err) {
                if (!err.retryable) throw err;
            }
        }
        throw new Error('Finalising is taking unusually long. Refresh the page later to check your files.');
    }

    async function withRetry(action) {
        for (let attempt = 0; ; attempt++) {
            try {
                return await action();
            } catch (err) {
                if (!err.retryable || attempt >= MAX_RETRIES) throw err;
                await new Promise((r) => setTimeout(r, 500 * Math.pow(2, attempt)));
            }
        }
    }

    async function api(method, url, body, contentType) {
        const headers = { 'X-CSRF-TOKEN': csrfToken(), 'Accept': 'application/json' };
        if (contentType) headers['Content-Type'] = contentType;

        let response;
        try {
            response = await fetch(url, { method, headers, body, credentials: 'same-origin' });
        } catch {
            throw Object.assign(new Error('Network error. Check your connection.'), { retryable: true });
        }

        if (response.ok) {
            return response.status === 204 ? null : response.json().catch(() => null);
        }

        const problem = await response.json().catch(() => null);
        const message = response.status === 401 ? 'Your session has expired. Sign in again.'
            : (problem && problem.detail) || 'Upload failed (' + response.status + ').';
        const retryable = response.status >= 500 && response.status !== 507;
        throw Object.assign(new Error(message), { retryable });
    }

    // UI helpers: DOM APIs only (no innerHTML) so file names can't inject markup.
    function createItem(file) {
        const item = document.createElement('div');
        item.className = 'upload-item';

        const info = document.createElement('div');
        info.className = 'upload-item-info';
        const name = document.createElement('span');
        name.className = 'upload-item-name';
        name.textContent = file.name;
        name.title = file.name;
        const size = document.createElement('span');
        size.className = 'upload-item-size';
        size.textContent = formatSize(file.size);
        info.append(name, size);

        const bar = document.createElement('div');
        bar.className = 'upload-progress';
        const fill = document.createElement('div');
        fill.className = 'progress-bar';
        fill.style.width = '0%';
        bar.appendChild(fill);

        const state = document.createElement('div');
        state.className = 'upload-status';
        state.textContent = 'Queued';

        item.append(info, bar, state);
        list.appendChild(item);
        return { item, fill, state };
    }

    function progress(ui, percent) { ui.fill.style.width = Math.min(100, percent) + '%'; }

    function status(ui, text) { ui.state.textContent = text; }

    function complete(ui) {
        progress(ui, 100);
        ui.item.classList.add('upload-complete');
        status(ui, 'Complete');
    }

    function fail(ui, message) {
        ui.item.classList.add('upload-error');
        status(ui, 'Failed: ' + message);
    }
})();
