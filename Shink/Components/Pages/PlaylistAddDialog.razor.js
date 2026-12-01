export function open(dialog) {
    dialog.addEventListener("cancel", event => {
        event.preventDefault();
        dialog.querySelector("[data-dismiss]").click();
    });
    dialog.showModal();
}
export function close(dialog) {
    dialog.close();
}
