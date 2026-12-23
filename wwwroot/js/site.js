// 重新載入頁面；以鍵盤操作時記下焦點，載入後還原，不必從頁首重新移動
const FOCUS_KEY = 'focusAfterReload';

function reloadKeepingFocus(elementId) {
    if (document.activeElement?.matches(':focus-visible')) {
        sessionStorage.setItem(FOCUS_KEY, elementId);
    }
    window.location.reload();
}

document.addEventListener('DOMContentLoaded', () => {
    const elementId = sessionStorage.getItem(FOCUS_KEY);
    if (!elementId) return;
    sessionStorage.removeItem(FOCUS_KEY);
    document.getElementById(elementId)?.focus();
});

// 站內提示，取代瀏覽器內建的 alert
function showToast(message, isError) {
    const toast = document.createElement('div');
    toast.className = `toast border-0 text-white ${isError ? 'bg-danger' : 'bg-success'}`;
    toast.setAttribute('role', isError ? 'alert' : 'status');
    toast.innerHTML = '<div class="d-flex"><div class="toast-body"></div>' +
        '<button type="button" class="btn-close btn-close-white me-2 m-auto" data-bs-dismiss="toast" aria-label="關閉"></button></div>';
    toast.querySelector('.toast-body').textContent = message;
    toast.addEventListener('hidden.bs.toast', () => toast.remove());
    document.getElementById('toasts').append(toast);
    // 錯誤訊息保留到使用者關閉
    new bootstrap.Toast(toast, { autohide: !isError, delay: 3000 }).show();
}

function showError(message) {
    showToast(message, true);
}

// 站內確認視窗，取代瀏覽器內建的 confirm；按下確定時傳回 true
function askConfirm(message, isDanger) {
    const dialog = document.getElementById('confirmDialog');
    const ok = document.getElementById('confirmOk');
    const cancel = dialog.querySelector('[data-bs-dismiss]');
    const modal = bootstrap.Modal.getOrCreateInstance(dialog);
    const previousFocus = document.activeElement;
    document.getElementById('confirmText').textContent = message;
    ok.className = `btn rounded-pill px-4 ${isDanger ? 'btn-danger' : 'btn-primary'}`;

    return new Promise(resolve => {
        let confirmed = false;
        ok.onclick = () => {
            confirmed = true;
            modal.hide();
        };
        dialog.addEventListener('shown.bs.modal', () => (isDanger ? cancel : ok).focus(), { once: true });
        dialog.addEventListener('hidden.bs.modal', () => {
            previousFocus?.focus();
            resolve(confirmed);
        }, { once: true });
        modal.show();
    });
}

// 表單加上 data-confirm 時，先詢問再送出
document.addEventListener('submit', async event => {
    const form = event.target;
    if (event.defaultPrevented || !form.dataset.confirm || form.dataset.confirmed) return;

    event.preventDefault();
    const submitter = event.submitter;
    if (!await askConfirm(form.dataset.confirm, 'confirmDanger' in form.dataset)) return;

    form.dataset.confirmed = 'true';
    form.requestSubmit(submitter);
    delete form.dataset.confirmed;
});

// 剪貼簿 API 只在 HTTPS 可用且可能被拒絕，失敗時改用舊方法
async function copyText(text) {
    try {
        return await navigator.clipboard.writeText(text);
    } catch {
        // 繼續使用下方的舊方法
    }

    const input = document.createElement('textarea');
    input.value = text;
    input.style.position = 'fixed';
    document.body.append(input);
    input.select();
    const copied = document.execCommand('copy');
    input.remove();
    if (!copied) throw new Error('copy failed');
}

document.addEventListener('click', async event => {
    const button = event.target.closest('[data-copy]');
    if (!button) return;
    try {
        await copyText(button.dataset.copy);
        showToast(button.dataset.copied);
    } catch {
        showError('無法自動複製，請手動選取文字複製。');
    }
    button.focus();
});
