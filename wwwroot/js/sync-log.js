(() => {
    const status = document.getElementById('diagnostic-copy-status');
    const fallback = document.getElementById('diagnostic-copy-fallback');
    for (const button of document.querySelectorAll('[data-diagnostic]')) {
        button.addEventListener('click', async () => {
            const diagnostic = button.dataset.diagnostic;
            fallback.hidden = true;
            status.textContent = '';
            try {
                await navigator.clipboard.writeText(diagnostic);
                status.textContent = '诊断记录已复制。';
                return;
            } catch {
                fallback.value = diagnostic;
                fallback.hidden = false;
                fallback.focus();
                fallback.select();
            }

            let copied = false;
            try {
                copied = document.execCommand('copy');
            } catch {
                // Leave the selected text available for manual copy.
            }
            if (copied) {
                fallback.hidden = true;
                button.focus();
            }
            status.textContent = copied ? '诊断记录已复制。' : '自动复制失败，诊断文本已选中。';
        });
    }
})();
