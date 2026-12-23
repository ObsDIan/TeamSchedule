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
