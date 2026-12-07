// Shared POST action helper for 1-click buttons (replaces repetitive inline <form> blocks)
// Usage: <button type="button" data-post="@Url.Action("DeleteBook")" data-fields='{"bookId": 101}' data-confirm="Delete?">Delete</button>
document.addEventListener("click", function (e) {
    const btn = e.target.closest("[data-post]");
    if (!btn) return;

    const confirmMsg = btn.dataset.confirm;
    if (confirmMsg && !window.confirm(confirmMsg)) return;

    const form = document.createElement("form");
    form.method = "post";
    form.action = btn.dataset.post;

    const tokenInput = document.querySelector('#jy-csrf-token input[name="__RequestVerificationToken"]')
        || document.querySelector('input[name="__RequestVerificationToken"]');
    if (tokenInput) {
        const csrf = document.createElement("input");
        csrf.type = "hidden";
        csrf.name = "__RequestVerificationToken";
        csrf.value = tokenInput.value;
        form.appendChild(csrf);
    }

    if (btn.dataset.fields) {
        const fields = JSON.parse(btn.dataset.fields);
        for (const [name, value] of Object.entries(fields)) {
            if (value === null || value === undefined) continue;
            const input = document.createElement("input");
            input.type = "hidden";
            input.name = name;
            input.value = String(value);
            form.appendChild(input);
        }
    }

    document.body.appendChild(form);
    form.submit();
});
