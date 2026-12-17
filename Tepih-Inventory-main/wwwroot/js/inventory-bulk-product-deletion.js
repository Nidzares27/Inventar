(function () {
    "use strict";

    function parseProductIds(input) {
        return (input?.dataset.productIds || "")
            .split(",")
            .map(function (value) { return Number.parseInt(value, 10); })
            .filter(function (value) { return Number.isInteger(value) && value > 0; });
    }

    function formatMessage(template, value) {
        return String(template || "").replace("{0}", String(value));
    }

    function findTopLayoutRow(tableElement) {
        var wrapper = tableElement.closest(".dt-container, .dataTables_wrapper");
        if (!wrapper) {
            return null;
        }

        return wrapper.querySelector(":scope > .dt-layout-row:first-child") ||
            wrapper.querySelector(":scope > .row:first-child");
    }

    window.InventarBulkProductDeletion = {
        init: function (options) {
            var table = options?.table;
            var tableElement = options?.tableElement;
            var toggle = document.getElementById(options?.toggleId || "");
            var toolbar = document.getElementById(options?.toolbarId || "");
            var checkAllButton = document.getElementById(options?.checkAllId || "");
            var uncheckAllButton = document.getElementById(options?.uncheckAllId || "");
            var deleteButton = document.getElementById(options?.deleteButtonId || "");
            var feedback = document.getElementById(options?.feedbackId || "");
            var checkboxSelector = options?.checkboxSelector || ".inventory-bulk-delete__selector";
            var messages = options?.messages || {};

            if (!table || !tableElement || !toggle || !toolbar || !checkAllButton || !uncheckAllButton || !deleteButton) {
                return;
            }

            var isDeletionMode = false;
            var selectedProductIds = new Set();

            function getCheckboxes(rows) {
                return $(rows || table.rows().nodes()).find(checkboxSelector);
            }

            function setFeedback(message, isError) {
                if (!feedback) {
                    return;
                }

                feedback.textContent = message;
                feedback.classList.toggle("alert-danger", Boolean(isError));
                feedback.classList.toggle("alert-success", !isError);
                feedback.hidden = false;
            }

            function clearFeedback() {
                if (feedback) {
                    feedback.hidden = true;
                    feedback.textContent = "";
                }
            }

            function setMode(enabled) {
                isDeletionMode = enabled;
                tableElement.classList.toggle("inventory-table--deletion-mode", enabled);
                toggle.classList.toggle("inventory-bulk-delete__toggle--active", enabled);
                toggle.setAttribute("aria-checked", String(enabled));
                checkAllButton.hidden = !enabled;
                uncheckAllButton.hidden = !enabled;
                deleteButton.hidden = !enabled;

                if (typeof options.onModeChange === "function") {
                    options.onModeChange(enabled);
                }

                if (!enabled) {
                    selectedProductIds.clear();
                    getCheckboxes().prop("checked", false);
                }

                table.columns.adjust();
                table.draw(false);
            }

            function checkedProductIds() {
                if (selectedProductIds.size > 0) {
                    return Array.from(selectedProductIds);
                }

                var ids = new Set();
                getCheckboxes().filter(":checked").each(function () {
                    parseProductIds(this).forEach(function (id) { ids.add(id); });
                });

                return Array.from(ids);
            }

            function syncSelectedCheckboxes() {
                getCheckboxes().each(function () {
                    var checkbox = this;
                    var ids = parseProductIds(checkbox);
                    checkbox.checked = ids.length > 0 && ids.every(function (id) {
                        return selectedProductIds.has(id);
                    });
                });
            }

            function removeDeletedRows(deletedProductIds) {
                var deletedIds = new Set(deletedProductIds || []);
                var rowsToRemove = [];

                table.rows().every(function () {
                    var checkbox = this.node()?.querySelector(checkboxSelector);
                    var rowProductIds = parseProductIds(checkbox);
                    if (rowProductIds.length > 0 && rowProductIds.every(function (id) { return deletedIds.has(id); })) {
                        rowsToRemove.push(this);
                    }
                });

                rowsToRemove.forEach(function (row) { row.remove(); });
                table.draw(false);
            }

            function positionToolbar() {
                var topRow = findTopLayoutRow(tableElement);
                if (!topRow || toolbar.parentElement === topRow) {
                    return;
                }

                topRow.classList.add("inventory-bulk-delete__datatable-row");
                topRow.appendChild(toolbar);
                toolbar.hidden = false;
            }

            positionToolbar();
            table.on("draw", function () {
                positionToolbar();
                syncSelectedCheckboxes();
            });

            tableElement.addEventListener("change", function (event) {
                var checkbox = event.target;
                if (!(checkbox instanceof HTMLInputElement) || !checkbox.matches(checkboxSelector)) {
                    return;
                }

                parseProductIds(checkbox).forEach(function (id) {
                    if (checkbox.checked) {
                        selectedProductIds.add(id);
                    } else {
                        selectedProductIds.delete(id);
                    }
                });
            });

            toggle.addEventListener("click", function () {
                clearFeedback();
                setMode(!isDeletionMode);
            });

            checkAllButton.addEventListener("click", async function () {
                if (typeof options.loadFilteredProductIds === "function") {
                    var ids = await options.loadFilteredProductIds();
                    selectedProductIds = new Set(ids || []);
                    syncSelectedCheckboxes();
                    return;
                }

                getCheckboxes(table.rows({ search: "applied" }).nodes()).each(function () {
                    parseProductIds(this).forEach(function (id) { selectedProductIds.add(id); });
                    this.checked = true;
                });
            });

            uncheckAllButton.addEventListener("click", function () {
                selectedProductIds.clear();
                getCheckboxes(table.rows({ search: "applied" }).nodes()).prop("checked", false);
            });

            deleteButton.addEventListener("click", async function () {
                var productIds = checkedProductIds();
                if (productIds.length === 0) {
                    setFeedback(messages.noSelection || "Select at least one product.", true);
                    return;
                }

                var confirmationMessage = formatMessage(
                    messages.confirm || "Are you sure you want to delete {0} selected product(s)?",
                    productIds.length);
                if (!window.confirm(confirmationMessage)) {
                    return;
                }

                clearFeedback();
                deleteButton.disabled = true;

                try {
                    var response = await window.fetch(options.deleteUrl, {
                        method: "POST",
                        headers: {
                            "Content-Type": "application/json"
                        },
                        body: JSON.stringify({ productIds: productIds })
                    });
                    var result = await response.json();

                    if (!response.ok || !result?.success) {
                        throw new Error(result?.message || messages.failure || "Unable to delete the selected products.");
                    }

                    (result.deletedProductIds || productIds).forEach(function (id) { selectedProductIds.delete(id); });
                    if (typeof options.reloadAfterDelete === "function") {
                        options.reloadAfterDelete();
                    } else {
                        removeDeletedRows(result.deletedProductIds || productIds);
                    }
                    setFeedback(result.message || formatMessage(messages.success, result.deletedCount || productIds.length), false);
                    setMode(false);
                } catch (error) {
                    setFeedback(error?.message || messages.failure || "Unable to delete the selected products.", true);
                } finally {
                    deleteButton.disabled = false;
                }
            });
        }
    };
})();
