// Please see documentation at https://docs.microsoft.com/aspnet/core/client-side/bundling-and-minification
// for details on configuring this project to bundle and minify static web assets.

// Table filters retain their existing handlers; suggestions are built only when opened.
(function () {
    var activeInput = null;
    var activeOptions = [];
    var menu = null;
    var highlighted = -1;
    var choosing = false;
    var tableConstraints = new WeakMap();
    var tableOptionRows = new WeakMap();

    function targetFor(input) {
        if (!(input instanceof HTMLInputElement) || input.disabled) return null;
        if (input.id === 'generalPriceRabatsCustomerFilter') return { modal: true };
        if (input.id === 'webCustomerNameFilter') return { table: input.closest('table'), column: 1 };
        var table = input.closest('table');
        var cell = input.closest('thead tr.filters th');
        if (!table || !cell) return null;
        var columnAttribute = input.dataset.columnIndex ?? cell.getAttribute('data-dt-column');
        var column = columnAttribute !== null && columnAttribute !== undefined && /^\d+$/.test(columnAttribute)
            ? Number(columnAttribute)
            : Array.prototype.indexOf.call(cell.parentElement.children, cell);
        var controller = document.body.dataset.controller;
        var action = document.body.dataset.action;
        var allowed = [];
        switch (table.id) {
            case 'TepisiTable': allowed = controller === 'storefrontcatalog' ? [2, 3, 4, 5] : [2, 3, 5, 6]; break;
            case 'GroupedQRCodesTable': allowed = [1, 2, 3, 4]; break;
            case 'DzakTable': allowed = [0, 1, 2, 3]; break;
            // AllSales can hide Id and conditionally show the discounted-price column,
            // so its Customer Full Name filter supplies its actual data-column index.
            case 'SalesTable': allowed = action === 'index' ? [2] : [2, 3, 4, 5, 6, 14, 15]; break;
            case 'DetailsTable': allowed = [1, 2, 3, 4]; break;
            case 'PerProductsTable': allowed = table.querySelectorAll('thead tr.filters th').length === 8 ? [1, 2] : [2, 3, 4, 5]; break;
            case 'detailsGroupedTable': allowed = [3, 4]; break;
            case 'detailsUngroupedTable': allowed = []; break;
            case 'PerDayTable': allowed = [1]; break;
            case 'StorefrontOrdersTable': allowed = [2]; break;
            case 'ClientsListTable': allowed = [0]; break;
            case 'GeneralPricesTable': allowed = [0, 1]; break;
        }
        if ((table.id === 'detailsGroupedTable' || table.id === 'detailsUngroupedTable') && input.placeholder === 'Customer') return { table: table, column: column };
        if (table.id === 'detailsGroupedTable' && (input.placeholder === 'Model' || input.placeholder === 'Color')) return { table: table, column: column };
        if (table.id === 'detailsGroupedTable' || table.id === 'detailsUngroupedTable') return null;
        return allowed.indexOf(column) >= 0 ? { table: table, column: column } : null;
    }

    function normalize(value) {
        return (value || '').replace(/\s+/g, ' ').trim().toLocaleUpperCase();
    }

    function cellValue(cell) {
        if (!cell) return '';
        if (cell.dataset.filterValue !== undefined) return cell.dataset.filterValue;
        if (!cell.querySelector('.small')) return cell.textContent;
        var copy = cell.cloneNode(true);
        copy.querySelectorAll('.small').forEach(function (label) { label.remove(); });
        return copy.textContent;
    }

    function refreshConstraints(table) {
        if (!table) return;
        var constraints = [];
        table.querySelectorAll('thead input[data-exact-filter-value]').forEach(function (input) {
            var target = targetFor(input);
            if (target && input.dataset.exactFilterValue) {
                constraints.push({ input: input, column: target.column, value: normalize(input.dataset.exactFilterValue) });
            }
        });
        tableConstraints.set(table, constraints);
    }

    function matchesConstraints(cells, constraints, excludedInput) {
        return constraints.every(function (constraint) {
            return constraint.input === excludedInput
                || normalize(constraint.input.value) !== constraint.value
                || normalize(cellValue(cells[constraint.column])) === constraint.value;
        });
    }

    function optionRowValue(row, column) {
        if (!row) return '';
        var value = Array.isArray(row) ? row[column] : row[column] ?? row[String(column)];
        return value === null || value === undefined ? '' : String(value);
    }

    function matchesOptionConstraints(row, constraints, excludedInput) {
        return constraints.every(function (constraint) {
            return constraint.input === excludedInput
                || normalize(constraint.input.value) !== constraint.value
                || normalize(optionRowValue(row, constraint.column)) === constraint.value;
        });
    }

    function valuesFor(target) {
        var values = new Map();
        function add(value) {
            value = (value || '').replace(/\s+/g, ' ').trim();
            if (value && !values.has(value.toLocaleUpperCase())) values.set(value.toLocaleUpperCase(), value);
        }
        if (target.modal) {
            document.querySelectorAll('#generalPriceRabatsTableBody tr[data-customer-full-name]').forEach(function (row) { add(row.dataset.customerFullName); });
        } else if (target.table.id === 'webCustomerTable') {
            target.table.querySelectorAll('tbody tr[data-customer-name]').forEach(function (row) { add(row.dataset.customerName); });
        } else if (window.jQuery && $.fn.dataTable && $.fn.dataTable.isDataTable(target.table)) {
            var settings = $(target.table).DataTable().settings()[0];
            var constraints = tableConstraints.get(target.table) || [];
            if (tableOptionRows.has(target.table)) {
                tableOptionRows.get(target.table).forEach(function (row) {
                    if (matchesOptionConstraints(row, constraints, activeInput)) add(optionRowValue(row, target.column));
                });
            } else {
                settings.aoData.forEach(function (row) {
                    if (row && row.anCells && matchesConstraints(row.anCells, constraints, activeInput)) add(cellValue(row.anCells[target.column]));
                });
            }
        } else {
            target.table.querySelectorAll('tbody tr').forEach(function (row) { if (row.cells[target.column]) add(cellValue(row.cells[target.column])); });
        }
        return Array.from(values.values()).sort(function (a, b) { return a.localeCompare(b, undefined, { numeric: true, sensitivity: 'base' }); });
    }

    function close() {
        if (menu) menu.hidden = true;
        if (activeInput) activeInput.setAttribute('aria-expanded', 'false');
        activeInput = null;
        highlighted = -1;
    }

    function choose(value) {
        var input = activeInput;
        if (!input) return;
        var target = targetFor(input);
        input.value = value;
        if (value) input.dataset.exactFilterValue = value;
        else delete input.dataset.exactFilterValue;
        if (target?.table) refreshConstraints(target.table);
        close();
        choosing = true;
        input.dispatchEvent(new Event('input', { bubbles: true }));
        input.dispatchEvent(new Event('change', { bubbles: true }));
        choosing = false;
        if (target?.table && window.jQuery && $.fn.dataTable?.isDataTable(target.table)) {
            $(target.table).DataTable().draw();
        }
        input.focus();
        close();
    }

    function render() {
        if (!activeInput) return;
        var query = activeInput.value.trim().toLocaleUpperCase();
        var matches = activeOptions.filter(function (value) { return value.toLocaleUpperCase().includes(query); }).slice(0, 100);
        menu.replaceChildren();
        var clear = document.createElement('button');
        clear.type = 'button';
        clear.className = 'inventar-filter-combobox__option inventar-filter-combobox__option--clear';
        clear.textContent = '\u2014';
        clear.addEventListener('click', function () { choose(''); });
        menu.appendChild(clear);
        matches.forEach(function (value) {
            var button = document.createElement('button');
            button.type = 'button';
            button.className = 'inventar-filter-combobox__option';
            button.textContent = value;
            button.addEventListener('click', function () { choose(value); });
            menu.appendChild(button);
        });
        var rect = activeInput.getBoundingClientRect();
        var width = Math.min(Math.max(rect.width, 160), window.innerWidth - 8);
        menu.style.left = Math.max(4, Math.min(rect.left, window.innerWidth - width - 4)) + 'px';
        menu.style.top = Math.min(rect.bottom, window.innerHeight - 120) + 'px';
        menu.style.width = width + 'px';
        menu.hidden = false;
        activeInput.setAttribute('aria-expanded', 'true');
    }

    function openForEvent(event) {
        var target = targetFor(event.target);
        if (!target) { if (!menu || !menu.contains(event.target)) close(); return; }
        activeInput = event.target;
        activeOptions = valuesFor(target);
        if (!menu) {
            menu = document.createElement('div');
            menu.className = 'inventar-table-filter-menu';
            menu.setAttribute('role', 'listbox');
            menu.addEventListener('pointerdown', function (e) { e.preventDefault(); });
            document.body.appendChild(menu);
        }
        activeInput.setAttribute('aria-expanded', 'true');
        activeInput.setAttribute('aria-autocomplete', 'list');
        render();
    }
    document.addEventListener('focusin', openForEvent);
    document.addEventListener('click', function (event) {
        if (event.target !== activeInput && event.target === document.activeElement) openForEvent(event);
    });
    document.addEventListener('input', function (event) {
        if (!choosing && event.target instanceof HTMLInputElement && event.target.dataset.exactFilterValue) {
            delete event.target.dataset.exactFilterValue;
            var target = targetFor(event.target);
            if (target?.table) refreshConstraints(target.table);
        }
        if (event.target === activeInput) { highlighted = -1; render(); }
    }, true);
    document.addEventListener('keydown', function (event) {
        if (event.target !== activeInput || !menu || menu.hidden) return;
        var buttons = menu.querySelectorAll('button');
        if (event.key === 'Escape') { event.preventDefault(); close(); }
        else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
            event.preventDefault();
            highlighted = Math.max(0, Math.min(buttons.length - 1, highlighted + (event.key === 'ArrowDown' ? 1 : -1)));
            buttons.forEach(function (button, index) { button.classList.toggle('is-active', index === highlighted); });
            buttons[highlighted]?.scrollIntoView({ block: 'nearest' });
        } else if (event.key === 'Enter' && highlighted >= 0) { event.preventDefault(); buttons[highlighted]?.click(); }
    });
    document.addEventListener('pointerdown', function (event) { if (activeInput && event.target !== activeInput && !menu?.contains(event.target)) close(); });
    window.addEventListener('scroll', function (event) { if (activeInput && event.target !== menu && !menu?.contains(event.target)) close(); }, true);
    window.addEventListener('resize', close);

    function markFilters(root) {
        root.querySelectorAll('thead input, #generalPriceRabatsCustomerFilter').forEach(function (input) {
            if (targetFor(input)) {
                input.classList.add('inventar-table-filter-search');
                input.setAttribute('aria-haspopup', 'listbox');
                input.setAttribute('aria-expanded', 'false');
            }
        });
    }
    document.addEventListener('DOMContentLoaded', function () {
        markFilters(document);
        if (window.jQuery) {
            if ($.fn.dataTable?.ext?.search) {
                $.fn.dataTable.ext.search.push(function (settings, data, dataIndex) {
                    var constraints = tableConstraints.get(settings.nTable);
                    var row = settings.aoData[dataIndex];
                    return !constraints?.length || !row?.anCells || matchesConstraints(row.anCells, constraints, null);
                });
            }
            $(document).on('init.dt', function (event, settings) {
                if (settings && settings.nTable) markFilters(settings.nTable);
            });
        }
    });

    window.InventarTableFilterOptions = {
        set: function (table, rows) {
            if (table) {
                tableOptionRows.set(table, Array.isArray(rows) ? rows : []);
            }
        },
        refresh: function (table) {
            refreshConstraints(table);
        }
    };
})();
(function () {
    function onNextFrame(callback) {
        if (typeof window.requestAnimationFrame !== 'function') {
            window.setTimeout(callback, 0);
            return;
        }

        window.requestAnimationFrame(function () {
            window.requestAnimationFrame(callback);
        });
    }

    var pendingTasks = new Set();
    var taskMessages = new Map();
    var loaderInitialized = false;
    var bootOverlayReleased = false;
    var defaultLoaderMessage = '';
    var navigationStorageKey = 'inventar-navigation-pending';

    function isLocalPageNavigation(anchor, event) {
        if (!(anchor instanceof HTMLAnchorElement)
            || event.defaultPrevented
            || event.button !== 0
            || event.metaKey
            || event.ctrlKey
            || event.shiftKey
            || event.altKey
            || anchor.target
            || anchor.hasAttribute('download')
            || anchor.matches('[data-bs-toggle], [data-bs-target], [data-toggle], [data-target], [data-no-loading]')) {
            return false;
        }

        var href = anchor.getAttribute('href');
        if (!href || href === '#' || href.startsWith('javascript:')) {
            return false;
        }

        var destination;
        try {
            destination = new URL(anchor.href, window.location.href);
        } catch {
            return false;
        }

        if (destination.origin !== window.location.origin) {
            return false;
        }

        // In-page anchors do not replace the page and therefore do not need the overlay.
        return destination.pathname !== window.location.pathname
            || destination.search !== window.location.search;
    }

    function getBody() {
        return document.body instanceof HTMLElement ? document.body : null;
    }

    function markNavigationPending() {
        try {
            window.sessionStorage.setItem(navigationStorageKey, '1');
        } catch {
            // The outgoing-document overlay remains available when storage is blocked.
        }
    }

    function consumeNavigationPending() {
        var isPending = document.documentElement.classList.contains('inventar-navigation-pending');
        document.documentElement.classList.remove('inventar-navigation-pending');

        try {
            window.sessionStorage.removeItem(navigationStorageKey);
        } catch {
            // Nothing else is required when storage is unavailable.
        }

        return isPending;
    }

    function getLoaderMessageElement() {
        return document.getElementById('global-loading-spinner-text');
    }

    function getScreenReaderMessageElement() {
        return document.getElementById('loadingText');
    }

    function captureDefaultLoaderMessage() {
        var messageElement = getLoaderMessageElement();
        if (!messageElement) {
            return;
        }

        defaultLoaderMessage = messageElement.dataset.defaultText
            || messageElement.textContent?.trim()
            || defaultLoaderMessage
            || 'Loading...';
    }

    function getLatestTaskMessage() {
        var latestMessage = '';

        taskMessages.forEach(function (message) {
            if (message) {
                latestMessage = message;
            }
        });

        return latestMessage;
    }

    function updateLoaderMessage() {
        var messageElement = getLoaderMessageElement();
        var screenReaderElement = getScreenReaderMessageElement();
        var nextMessage = getLatestTaskMessage() || defaultLoaderMessage || 'Loading...';

        if (messageElement) {
            messageElement.textContent = nextMessage;
        }

        if (screenReaderElement) {
            screenReaderElement.textContent = nextMessage;
        }
    }

    function syncBodyState() {
        var body = getBody();
        if (!body) {
            return;
        }

        var hasPendingTasks = pendingTasks.size > 0;
        body.classList.toggle('inventar-page-loading', hasPendingTasks);
        body.classList.toggle('inventar-page-ready', !hasPendingTasks);

        if (!hasPendingTasks && !bootOverlayReleased) {
            bootOverlayReleased = true;
            body.classList.remove('inventar-navigation-loading');
        }
    }

    function beginTask(taskName, options) {
        if (!taskName) {
            return null;
        }

        if (options && options.message) {
            taskMessages.set(taskName, options.message);
        }

        pendingTasks.add(taskName);
        syncBodyState();
        updateLoaderMessage();
        return taskName;
    }

    function finishTask(taskName) {
        if (!taskName || !pendingTasks.has(taskName)) {
            return;
        }

        onNextFrame(function () {
            pendingTasks.delete(taskName);
            taskMessages.delete(taskName);
            syncBodyState();
            updateLoaderMessage();
        });
    }

    function normalizeExportType(exportType) {
        if (typeof exportType !== 'string') {
            return 'file';
        }

        if (/excel/i.test(exportType)) {
            return 'excel';
        }

        if (/pdf/i.test(exportType)) {
            return 'pdf';
        }

        return 'file';
    }

    function resolveExportMessage(exportType) {
        var normalizedType = normalizeExportType(exportType);
        var configuredMessages = window.InventarExportMessages || {};

        if (normalizedType === 'excel' && configuredMessages.excel) {
            return configuredMessages.excel;
        }

        if (normalizedType === 'pdf' && configuredMessages.pdf) {
            return configuredMessages.pdf;
        }

        return configuredMessages.file || defaultLoaderMessage || 'Loading...';
    }

    function beginExport(exportType) {
        var normalizedType = normalizeExportType(exportType);
        var taskName = 'export:' + normalizedType + ':' + Date.now() + ':' + Math.random().toString(36).slice(2);
        return beginTask(taskName, { message: resolveExportMessage(normalizedType) });
    }

    function waitForStablePageLayout(onStable) {
        var quietPeriodMs = 900;
        var maximumWaitMs = 10000;
        var startedAt = performance.now();
        var lastActivityAt = startedAt;
        var lastSignature = '';
        var completed = false;
        var mutationObserver = null;
        var resizeObserver = null;
        var dataTableActivityNamespace = '.inventarLayoutStability';

        function noteActivity() {
            lastActivityAt = performance.now();
        }

        function getLayoutSignature() {
            var elements = [document.body, document.querySelector('main')];
            var layoutSensitiveElements = document.querySelectorAll('table, .dt-container, .dataTables_wrapper');

            for (var index = 0; index < layoutSensitiveElements.length && index < 12; index += 1) {
                elements.push(layoutSensitiveElements[index]);
            }

            return elements
                .filter(function (element) { return element instanceof HTMLElement; })
                .map(function (element) {
                    var bounds = element.getBoundingClientRect();
                    return [
                        Math.round(bounds.left),
                        Math.round(bounds.top),
                        Math.round(bounds.width),
                        Math.round(bounds.height),
                        element.scrollWidth,
                        element.scrollHeight
                    ].join(',');
                })
                .concat([window.innerWidth, window.innerHeight, document.documentElement.scrollHeight])
                .join('|');
        }

        function complete() {
            if (completed) {
                return;
            }

            completed = true;
            mutationObserver?.disconnect();
            resizeObserver?.disconnect();
            window.removeEventListener('resize', noteActivity);

            if (window.jQuery) {
                window.jQuery(document).off(dataTableActivityNamespace);
            }

            onStable();
        }

        function checkForStability() {
            var signature = getLayoutSignature();
            if (signature !== lastSignature) {
                lastSignature = signature;
                noteActivity();
            }

            var now = performance.now();
            if (now - lastActivityAt >= quietPeriodMs || now - startedAt >= maximumWaitMs) {
                complete();
                return;
            }

            window.requestAnimationFrame(checkForStability);
        }

        mutationObserver = new MutationObserver(noteActivity);
        mutationObserver.observe(document.body, {
            childList: true,
            subtree: true,
            attributes: true
        });

        if (typeof ResizeObserver === 'function') {
            resizeObserver = new ResizeObserver(noteActivity);
            resizeObserver.observe(document.documentElement);
            resizeObserver.observe(document.body);
        }

        window.addEventListener('resize', noteActivity);
        document.fonts?.ready?.then(noteActivity, noteActivity);

        // DataTables can redraw after the window load event while it restores
        // saved filters or applies responsive column widths. Treat each redraw
        // as layout activity so the page stays hidden until it has settled.
        if (window.jQuery) {
            window.jQuery(document).on(
                'init.dt' + dataTableActivityNamespace
                + ' draw.dt' + dataTableActivityNamespace
                + ' column-sizing.dt' + dataTableActivityNamespace
                + ' responsive-resize.dt' + dataTableActivityNamespace,
                noteActivity);
        }

        window.requestAnimationFrame(checkForStability);
    }

    function initializeLoader() {
        if (loaderInitialized) {
            return;
        }

        loaderInitialized = true;
        window.addEventListener('pageshow', function (event) {
            if (event.persisted) {
                pendingTasks.delete('navigation');
                taskMessages.delete('navigation');
                pendingTasks.delete('navigation-arrival');
                taskMessages.delete('navigation-arrival');
                getBody()?.classList.remove('inventar-navigation-loading');
                consumeNavigationPending();
                updateLoaderMessage();

                // Browser Back/Forward can restore a cached scanner or cart.
                // Keep the same overlay in place while that restored view
                // re-applies its responsive layout and client-side widgets.
                var historyArrivalTask = beginTask('history-arrival');
                waitForStablePageLayout(function () {
                    finishTask(historyArrivalTask);
                });
            }
        });
        captureDefaultLoaderMessage();
        updateLoaderMessage();
        var navigationArrivalTask = consumeNavigationPending()
            ? beginTask('navigation-arrival')
            : null;

        if (!navigationArrivalTask) {
            syncBodyState();
            return;
        }

        // Keep the outgoing overlay until the destination's responsive layout,
        // fonts, and DataTables geometry stop changing.
        var releaseNavigationArrival = function () {
            waitForStablePageLayout(function () {
                finishTask(navigationArrivalTask);
            });
        };

        if (document.readyState === 'complete') {
            releaseNavigationArrival();
        } else {
            window.addEventListener('load', releaseNavigationArrival, { once: true });
        }
    }

    function showForNavigation() {
        var body = getBody();
        if (!body) {
            return;
        }

        bootOverlayReleased = false;
        markNavigationPending();
        body.classList.add('inventar-navigation-loading');
        beginTask('navigation');
    }

    window.InventarPageLoader = {
        initialize: initializeLoader,
        beginTask: beginTask,
        finishTask: finishTask,
        showForNavigation: showForNavigation,
        beginExport: beginExport,
        finishExport: finishTask
    };

    // Back-to-list links are ordinary local anchors in many views. Start the
    // common overlay for every genuine in-app navigation instead of relying on
    // individual views to remember data-loading="true".
    document.addEventListener('click', function (event) {
        var anchor = event.target instanceof Element
            ? event.target.closest('a[href]')
            : null;

        if (isLocalPageNavigation(anchor, event)) {
            showForNavigation();
        }
    }, true);

    // Some switches navigate with window.location.assign rather than an
    // anchor. Recording the transition here lets the destination show the
    // overlay from its first paint even when a view-specific handler omitted it.
    window.addEventListener('beforeunload', markNavigationPending);
})();

(function () {
    function shouldUppercaseTextInput(input) {
        if (!(input instanceof HTMLInputElement) || document.body?.dataset.controller === 'home') {
            return false;
        }

        return input.type === 'text' || input.type === 'search';
    }

    document.addEventListener('input', function (event) {
        const input = event.target;
        if (!shouldUppercaseTextInput(input)) {
            return;
        }

        const uppercaseValue = input.value.toUpperCase();
        if (input.value === uppercaseValue) {
            return;
        }

        const selectionStart = input.selectionStart;
        const selectionEnd = input.selectionEnd;
        input.value = uppercaseValue;

        if (selectionStart !== null && selectionEnd !== null) {
            input.setSelectionRange(selectionStart, selectionEnd);
        }
    });
})();

(function () {
    function normalizeValue(value) {
        return (value || '').trim().toLocaleUpperCase();
    }

    function getRowValue(row, key) {
        if (!row || !key) {
            return '';
        }

        if (Object.prototype.hasOwnProperty.call(row, key)) {
            return typeof row[key] === 'string' ? row[key].trim() : '';
        }

        var pascalKey = key.charAt(0).toUpperCase() + key.slice(1);
        if (Object.prototype.hasOwnProperty.call(row, pascalKey)) {
            return typeof row[pascalKey] === 'string' ? row[pascalKey].trim() : '';
        }

        var matchingKey = Object.keys(row).find(function (candidate) {
            return candidate.toLocaleUpperCase() === key.toLocaleUpperCase();
        });

        if (!matchingKey) {
            return '';
        }

        return typeof row[matchingKey] === 'string' ? row[matchingKey].trim() : '';
    }

    function sortValues(values) {
        return values.sort(function (left, right) {
            return left.localeCompare(right, undefined, { sensitivity: 'base' });
        });
    }

    function createOptionButton(value, label, extraClassName) {
        var button = document.createElement('button');
        button.type = 'button';
        button.className = 'inventar-filter-combobox__option' + (extraClassName ? ' ' + extraClassName : '');
        button.dataset.value = value;
        button.textContent = label;
        return button;
    }

    function resolveAvailableOptions(rows, states, targetKey, searchText) {
        var normalizedSearch = normalizeValue(searchText);
        var targetState = states.find(function (state) {
            return state.key === targetKey;
        });
        var uniqueValues = new Map();
        var exactMatches = [];
        var partialMatches = [];

        rows.forEach(function (row) {
            var matchesOtherSelections = states.every(function (state) {
                if (state.key === targetKey) {
                    return true;
                }

                var selectedValue = state.hiddenInput.value;
                if (!selectedValue) {
                    return true;
                }

                return normalizeValue(getRowValue(row, state.key)) === normalizeValue(selectedValue);
            });

            if (!matchesOtherSelections) {
                return;
            }

            var candidate = getRowValue(row, targetKey);
            if (!candidate) {
                return;
            }

            var normalizedCandidate = normalizeValue(candidate);

            if (normalizedSearch && !normalizedCandidate.includes(normalizedSearch)) {
                return;
            }

            if (!uniqueValues.has(normalizedCandidate)) {
                uniqueValues.set(normalizedCandidate, candidate);

                if (normalizedSearch && normalizedCandidate === normalizedSearch) {
                    exactMatches.push(candidate);
                } else {
                    partialMatches.push(candidate);
                }
            }
        });

        if (exactMatches.length > 0 && (!targetState || targetState.preferExactMatch !== false)) {
            return sortValues(exactMatches);
        }

        if (normalizedSearch) {
            if (targetState && targetState.preferExactMatch === false) {
                return sortValues(exactMatches.concat(partialMatches));
            }

            return sortValues(partialMatches);
        }

        return sortValues(Array.from(uniqueValues.values()));
    }

    function closeDropdown(state, revertText) {
        if (!state) {
            return;
        }

        state.wrapper.classList.remove('is-open');
        state.menu.hidden = true;
        state.highlightedIndex = -1;

        if (revertText) {
            state.textInput.value = state.hiddenInput.value;
        }
    }

    function updateHighlightedOption(state) {
        var buttons = state.optionsContainer.querySelectorAll('.inventar-filter-combobox__option');
        buttons.forEach(function (button, index) {
            button.classList.toggle('is-active', index === state.highlightedIndex);
        });
    }

    function renderOptions(state, rows, states, searchText, emptyText) {
        var options = resolveAvailableOptions(rows, states, state.key, searchText);
        state.availableOptions = options.slice();
        state.optionsContainer.innerHTML = '';

        var clearButton = createOptionButton('', '—', 'inventar-filter-combobox__option--clear');
        state.optionsContainer.appendChild(clearButton);

        if (options.length === 0) {
            var emptyButton = createOptionButton('', emptyText || '—', 'inventar-filter-combobox__option--empty');
            emptyButton.disabled = true;
            emptyButton.tabIndex = -1;
            state.optionsContainer.appendChild(emptyButton);
        } else {
            options.forEach(function (option) {
                state.optionsContainer.appendChild(createOptionButton(option, option));
            });
        }

        state.highlightedIndex = options.length > 0 ? 1 : 0;
        updateHighlightedOption(state);
    }

    function clearInvalidSelections(changedKey, rows, states) {
        states.forEach(function (state) {
            if (state.key === changedKey || !state.hiddenInput.value) {
                return;
            }

            var allowedOptions = resolveAvailableOptions(rows, states, state.key, '');
            var isStillValid = allowedOptions.some(function (option) {
                return normalizeValue(option) === normalizeValue(state.hiddenInput.value);
            });

            if (!isStillValid) {
                state.hiddenInput.value = '';
                state.textInput.value = '';
                state.hiddenInput.dispatchEvent(new Event('inventar-dropdown-selection', { bubbles: true }));
            }
        });
    }

    function commitSelection(state, value, rows, states) {
        state.hiddenInput.value = value;
        state.textInput.value = value;
        clearInvalidSelections(state.key, rows, states);
        state.hiddenInput.dispatchEvent(new Event('inventar-dropdown-selection', { bubbles: true }));
    }

    function tryCommitUniqueSearch(state, rows, states) {
        var searchText = (state.textInput.value || '').trim();
        if (!searchText) {
            state.hiddenInput.value = '';
            state.textInput.value = '';
            state.hiddenInput.dispatchEvent(new Event('inventar-dropdown-selection', { bubbles: true }));
            return true;
        }

        var options = resolveAvailableOptions(rows, states, state.key, searchText);
        var exactMatch = options.find(function (option) {
            return normalizeValue(option) === normalizeValue(searchText);
        });

        if (exactMatch) {
            commitSelection(state, exactMatch, rows, states);
            return true;
        }

        if (options.length === 1) {
            commitSelection(state, options[0], rows, states);
            return true;
        }

        return false;
    }

    function initializeDependentDropdownGroup(config) {
        if (!config || !Array.isArray(config.rows) || !Array.isArray(config.fields)) {
            return;
        }

        var rows = config.rows
            .map(function (row) {
                var normalizedRow = {};
                config.fields.forEach(function (field) {
                    normalizedRow[field.key] = getRowValue(row, field.key);
                });

                return normalizedRow;
            })
            .filter(function (row) {
                return config.fields.some(function (field) {
                    return !!row[field.key];
                });
            });

        var states = config.fields
            .map(function (field) {
                var wrapper = document.querySelector(field.wrapperSelector);
                var textInput = document.getElementById(field.inputId);
                if (!wrapper || !textInput) {
                    return null;
                }

                var hiddenInput = wrapper.querySelector('input[type="hidden"]');
                var menu = wrapper.querySelector('[data-combobox-menu]');
                var optionsContainer = wrapper.querySelector('[data-combobox-options]');
                if (!hiddenInput || !menu || !optionsContainer) {
                    return null;
                }

                textInput.value = hiddenInput.value;

                return {
                    key: field.key,
                    wrapper: wrapper,
                    textInput: textInput,
                    hiddenInput: hiddenInput,
                    menu: menu,
                    optionsContainer: optionsContainer,
                    preferExactMatch: field.preferExactMatch !== false,
                    availableOptions: [],
                    highlightedIndex: -1
                };
            })
            .filter(function (state) {
                return state !== null;
            });

        if (states.length === 0) {
            return;
        }

        var activeState = null;
        var emptyText = config.emptyText || '—';

        function openDropdown(state, searchText) {
            if (activeState && activeState !== state) {
                closeDropdown(activeState, true);
                activeState = null;
            }

            renderOptions(state, rows, states, searchText, emptyText);
            state.menu.hidden = false;
            state.wrapper.classList.add('is-open');
            activeState = state;
        }

        function selectHighlightedOption(state) {
            var optionButtons = state.optionsContainer.querySelectorAll('.inventar-filter-combobox__option:not(.inventar-filter-combobox__option--empty)');
            if (optionButtons.length === 0) {
                return false;
            }

            var optionIndex = state.highlightedIndex;
            if (optionIndex < 0 || optionIndex >= optionButtons.length) {
                optionIndex = 0;
            }

            var selectedButton = optionButtons[optionIndex];
            if (!selectedButton) {
                return false;
            }

            commitSelection(state, selectedButton.dataset.value || '', rows, states);
            closeDropdown(state, false);
            activeState = null;
            return true;
        }

        states.forEach(function (state) {
            state.textInput.addEventListener('focus', function () {
                var hasCommittedValue = !!state.hiddenInput.value &&
                    normalizeValue(state.textInput.value) === normalizeValue(state.hiddenInput.value);
                var searchText = hasCommittedValue
                    ? ''
                    : state.textInput.value;
                openDropdown(state, searchText);

                if (config.selectExistingValueOnFocus === true && hasCommittedValue) {
                    // Let a user replace a previous selection immediately by starting to type.
                    window.requestAnimationFrame(function () {
                        if (document.activeElement === state.textInput) {
                            state.textInput.select();
                        }
                    });
                }
            });

            state.textInput.addEventListener('input', function () {
                openDropdown(state, state.textInput.value);
            });

            state.textInput.addEventListener('keydown', function (event) {
                if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
                    openDropdown(state, state.textInput.value);

                    var optionButtons = state.optionsContainer.querySelectorAll('.inventar-filter-combobox__option:not(.inventar-filter-combobox__option--empty)');
                    if (optionButtons.length === 0) {
                        return;
                    }

                    event.preventDefault();
                    var direction = event.key === 'ArrowDown' ? 1 : -1;
                    state.highlightedIndex += direction;

                    if (state.highlightedIndex < 0) {
                        state.highlightedIndex = optionButtons.length - 1;
                    } else if (state.highlightedIndex >= optionButtons.length) {
                        state.highlightedIndex = 0;
                    }

                    updateHighlightedOption(state);
                    return;
                }

                if (event.key === 'Enter') {
                    if (activeState === state) {
                        event.preventDefault();
                        if (!selectHighlightedOption(state)) {
                            tryCommitUniqueSearch(state, rows, states);
                            closeDropdown(state, true);
                            activeState = null;
                        }
                    }

                    return;
                }

                if (event.key === 'Escape') {
                    closeDropdown(state, true);
                }
            });

            state.textInput.addEventListener('blur', function () {
                window.setTimeout(function () {
                    if (activeState === state && !state.wrapper.contains(document.activeElement)) {
                        if (!tryCommitUniqueSearch(state, rows, states)) {
                            state.textInput.value = state.hiddenInput.value;
                        }

                        closeDropdown(state, true);
                        activeState = null;
                    }
                }, 120);
            });

            state.optionsContainer.addEventListener('mousedown', function (event) {
                var button = event.target.closest('.inventar-filter-combobox__option:not(.inventar-filter-combobox__option--empty)');
                if (!button) {
                    return;
                }

                event.preventDefault();
                commitSelection(state, button.dataset.value || '', rows, states);
                closeDropdown(state, false);
                activeState = null;
            });
        });

        document.addEventListener('mousedown', function (event) {
            if (!activeState) {
                return;
            }

            if (activeState.wrapper.contains(event.target)) {
                return;
            }

            if (!tryCommitUniqueSearch(activeState, rows, states)) {
                activeState.textInput.value = activeState.hiddenInput.value;
            }

            closeDropdown(activeState, true);
            activeState = null;
        });

        if (config.formSelector) {
            var form = document.querySelector(config.formSelector);
            form?.addEventListener('submit', function () {
                states.forEach(function (state) {
                    if (normalizeValue(state.textInput.value) !== normalizeValue(state.hiddenInput.value)) {
                        tryCommitUniqueSearch(state, rows, states);
                    }
                });
            });
        }
    }

    window.InventarDependentDropdowns = {
        init: initializeDependentDropdownGroup
    };
})();

(function () {
    var fetchTrackingInitialized = false;
    var jqueryTrackingInitialized = false;

    function getRequestUrl(input) {
        if (typeof input === 'string' || input instanceof URL) {
            return input.toString();
        }

        if (input instanceof Request) {
            return input.url;
        }

        return '';
    }

    function isExportRequest(urlValue) {
        if (typeof urlValue !== 'string' || !urlValue.trim()) {
            return false;
        }

        return /(generate|export)[^?#]*(pdf|excel)/i.test(urlValue);
    }

    function getExportType(urlValue) {
        if (!isExportRequest(urlValue)) {
            return null;
        }

        if (/excel/i.test(urlValue)) {
            return 'excel';
        }

        if (/pdf/i.test(urlValue)) {
            return 'pdf';
        }

        return 'file';
    }

    function initializeFetchTracking() {
        if (fetchTrackingInitialized || typeof window.fetch !== 'function') {
            return;
        }

        fetchTrackingInitialized = true;
        var originalFetch = window.fetch.bind(window);

        window.fetch = async function (input, init) {
            var urlValue = getRequestUrl(input);
            var exportType = getExportType(urlValue);
            var taskName = exportType
                ? window.InventarPageLoader?.beginExport(exportType)
                : null;

            try {
                var response = await originalFetch(input, init);

                if (taskName && response && typeof response.clone === 'function') {
                    try {
                        await response.clone().arrayBuffer();
                    } catch {
                        // Ignore secondary read failures and still return the original response.
                    }
                }

                return response;
            } finally {
                if (taskName) {
                    window.InventarPageLoader?.finishExport(taskName);
                }
            }
        };
    }

    function initializeJQueryTracking() {
        if (jqueryTrackingInitialized || !(window.jQuery && $.ajax)) {
            return false;
        }

        jqueryTrackingInitialized = true;

        $(document).ajaxSend(function (event, jqXHR, settings) {
            var exportType = getExportType(settings?.url || '');
            if (!exportType) {
                return;
            }

            jqXHR.__inventarExportLoaderTask = window.InventarPageLoader?.beginExport(exportType) || null;
        });

        $(document).ajaxComplete(function (event, jqXHR) {
            var taskName = jqXHR?.__inventarExportLoaderTask;
            if (!taskName) {
                return;
            }

            window.InventarPageLoader?.finishExport(taskName);
            delete jqXHR.__inventarExportLoaderTask;
        });

        return true;
    }

    function initializeJQueryTrackingWhenReady() {
        if (initializeJQueryTracking()) {
            return;
        }

        var attempts = 0;
        var retryInterval = window.setInterval(function () {
            attempts += 1;

            if (initializeJQueryTracking() || attempts >= 40) {
                window.clearInterval(retryInterval);
            }
        }, 250);
    }

    initializeFetchTracking();

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', initializeJQueryTrackingWhenReady, { once: true });
    } else {
        initializeJQueryTrackingWhenReady();
    }

    window.InventarExportFeedback = {
        initializeJQueryTracking: initializeJQueryTracking,
        isExportRequest: isExportRequest,
        getExportType: getExportType
    };
})();

(function () {
    function stripHtml(value) {
        if (typeof value !== 'string' || value.indexOf('<') === -1) {
            return value ?? '';
        }

        const container = document.createElement('div');
        container.innerHTML = value;
        return container.textContent || container.innerText || '';
    }

    function parseUiNumber(value) {
        if (typeof value === 'number') {
            return Number.isFinite(value) ? value : 0;
        }

        if (typeof value === 'bigint') {
            return Number(value);
        }

        if (value === null || typeof value === 'undefined') {
            return 0;
        }

        let normalized = stripHtml(String(value))
            .replace(/\u00A0/g, ' ')
            .trim();

        if (!normalized) {
            return 0;
        }

        normalized = normalized
            .replace(/[^\d,.\- ]+/g, '')
            .replace(/\s+/g, '');

        if (!normalized) {
            return 0;
        }

        const lastComma = normalized.lastIndexOf(',');
        const lastDot = normalized.lastIndexOf('.');

        if (lastComma >= 0 && lastDot >= 0) {
            if (lastComma > lastDot) {
                normalized = normalized.replace(/\./g, '').replace(',', '.');
            } else {
                normalized = normalized.replace(/,/g, '');
            }
        } else if (lastComma >= 0) {
            normalized = normalized.replace(',', '.');
        } else {
            normalized = normalized.replace(/,/g, '');
        }

        const parsed = Number(normalized);
        return Number.isFinite(parsed) ? parsed : 0;
    }

    window.InventarNumber = window.InventarNumber || {};
    window.InventarNumber.parseUiNumber = parseUiNumber;

    window.InventarQuantitySplit = {
        formatDisplayHtml: function (totalQuantity, totalQuantityPerM2, totalQuantityPerUnit) {
            totalQuantity = Number(totalQuantity || 0);
            totalQuantityPerM2 = Number(totalQuantityPerM2 || 0);
            totalQuantityPerUnit = Number(totalQuantityPerUnit || 0);

            if (totalQuantityPerM2 > 0 && totalQuantityPerUnit > 0) {
                return totalQuantity
                    + ' (<span class="inventory-report-quantity--m2">'
                    + totalQuantityPerM2
                    + '</span>+'
                    + totalQuantityPerUnit
                    + ')';
            }

            if (totalQuantityPerM2 > 0) {
                return '<span class="inventory-report-quantity--m2">' + totalQuantity + '</span>';
            }

            return String(totalQuantity);
        },
        formatGrandTotalHtml: function (totalQuantityPerM2, totalQuantityPerUnit, labels) {
            totalQuantityPerM2 = Number(totalQuantityPerM2 || 0);
            totalQuantityPerUnit = Number(totalQuantityPerUnit || 0);

            var perM2Label = labels && labels.perM2 ? labels.perM2 : 'Per m2';
            var perUnitLabel = labels && labels.perUnit ? labels.perUnit : 'Per unit';

            return '<span class="inventory-report-quantity--m2">'
                + perM2Label
                + ': '
                + totalQuantityPerM2
                + '</span> | '
                + perUnitLabel
                + ': '
                + totalQuantityPerUnit;
        }
    };

    function defaultRowMatch(row) {
        return row.dataset.filterMatch !== 'false';
    }

    window.InventarTableLoadMore = {
        init: function (options) {
            const rows = Array.from(document.querySelectorAll(options.rowSelector));
            const button = document.getElementById(options.loadMoreButtonId);
            const pageSize = Number(options.pageSize) > 0 ? Number(options.pageSize) : rows.length;
            const isRowMatched = typeof options.isRowMatched === 'function'
                ? options.isRowMatched
                : defaultRowMatch;

            let visibleLimit = pageSize;

            function refresh(resetLimit) {
                if (resetLimit) {
                    visibleLimit = pageSize;
                }

                const matchedRows = rows.filter(isRowMatched);
                const matchedSet = new Set(matchedRows);

                matchedRows.forEach((row, index) => {
                    row.style.display = index < visibleLimit ? '' : 'none';
                });

                rows.forEach(row => {
                    if (!matchedSet.has(row)) {
                        row.style.display = 'none';
                    }
                });

                if (button) {
                    const hasMore = matchedRows.length > visibleLimit;
                    button.hidden = !hasMore;
                    button.disabled = !hasMore;
                }

                if (typeof options.onAfterRender === 'function') {
                    options.onAfterRender({
                        matchedRows: matchedRows,
                        shownCount: Math.min(visibleLimit, matchedRows.length),
                        totalCount: matchedRows.length
                    });
                }
            }

            if (button) {
                button.addEventListener('click', function () {
                    visibleLimit += pageSize;
                    refresh(false);
                });
            }

            refresh(true);

            return {
                refresh: refresh,
                reset: function () {
                    refresh(true);
                }
            };
        }
    };

    window.InventarSectionLoadMore = {
        init: function (options) {
            const sections = Array.from(document.querySelectorAll(options.sectionSelector));
            const button = document.getElementById(options.loadMoreButtonId);
            const pageSize = Number(options.pageSize) > 0 ? Number(options.pageSize) : sections.length;
            const getSectionRowCount = typeof options.getSectionRowCount === 'function'
                ? options.getSectionRowCount
                : function (section) {
                    return Number(section.dataset.sectionRowCount || 1);
                };
            const isSectionMatched = typeof options.isSectionMatched === 'function'
                ? options.isSectionMatched
                : function (section) {
                    return section.dataset.filterMatch !== 'false';
                };

            let visibleLimit = pageSize;

            function refresh(resetLimit) {
                if (resetLimit) {
                    visibleLimit = pageSize;
                }

                let consumedRows = 0;
                let matchingSectionCount = 0;
                let shownSectionCount = 0;

                sections.forEach(section => {
                    const matches = isSectionMatched(section);
                    if (!matches) {
                        section.style.display = 'none';
                        return;
                    }

                    matchingSectionCount += 1;

                    const sectionRowCount = Math.max(1, Number(getSectionRowCount(section) || 1));
                    const canShowSection = consumedRows < visibleLimit || shownSectionCount === 0;

                    if (canShowSection) {
                        section.style.display = '';
                        consumedRows += sectionRowCount;
                        shownSectionCount += 1;
                    } else {
                        section.style.display = 'none';
                    }
                });

                if (button) {
                    const hasMore = matchingSectionCount > shownSectionCount;
                    button.hidden = !hasMore;
                    button.disabled = !hasMore;
                }

                if (typeof options.onAfterRender === 'function') {
                    options.onAfterRender({
                        shownSectionCount: shownSectionCount,
                        matchingSectionCount: matchingSectionCount
                    });
                }
            }

            if (button) {
                button.addEventListener('click', function () {
                    visibleLimit += pageSize;
                    refresh(false);
                });
            }

            refresh(true);

            return {
                refresh: refresh,
                reset: function () {
                    refresh(true);
                }
            };
        }
    };
})();

(function () {
    function applyMobileInitialScale() {
        const viewport = document.querySelector('meta[name="viewport"]');
        if (!viewport) {
            return;
        }

        const width = window.innerWidth || document.documentElement.clientWidth || window.screen.width || 0;
        let viewportContent = 'width=device-width, initial-scale=1.0';

        if (width <= 480) {
            viewportContent = 'width=device-width, initial-scale=0.76, maximum-scale=5, user-scalable=yes';
        } else if (width <= 768) {
            viewportContent = 'width=device-width, initial-scale=0.82, maximum-scale=5, user-scalable=yes';
        } else if (width <= 1024) {
            viewportContent = 'width=device-width, initial-scale=0.9, maximum-scale=5, user-scalable=yes';
        }

        viewport.setAttribute('content', viewportContent);
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', applyMobileInitialScale, { once: true });
    } else {
        applyMobileInitialScale();
    }

    window.addEventListener('orientationchange', function () {
        window.setTimeout(applyMobileInitialScale, 100);
    });
})();

(function () {
    const restorableActionPattern = /\/[^/?]*(details|edit|delete)(\/|$|\?)/i;
    const presentationFilterQueryParameters = new Set([
        'includekasmir',
        'includenagrada',
        'includeunit',
        'includem2'
    ]);
    const sharedFilterControlSelector = [
        '.inventory-table__warehouse-filters input',
        '.inventory-table__type-filters input',
        '[data-warehouse-report-filters] input',
        '[data-product-type-report-filters] input'
    ].join(', ');

    function getSessionStorage() {
        try {
            return window.sessionStorage;
        } catch {
            return null;
        }
    }

    function getDataTableScope() {
        const scope = document.body?.dataset?.datatableStateScope;
        if (!scope || !scope.trim()) {
            return 'anonymous';
        }

        return encodeURIComponent(scope.trim().toLowerCase());
    }

    function getCurrentLocationKey() {
        try {
            const currentUrl = new URL(window.location.href);
            Array.from(currentUrl.searchParams.keys()).forEach(function (name) {
                if (presentationFilterQueryParameters.has(name.toLowerCase())) {
                    currentUrl.searchParams.delete(name);
                }
            });

            const path = (currentUrl.pathname || '').toLowerCase();
            const search = currentUrl.searchParams.toString();
            return search ? `${path}?${search}` : path;
        } catch {
            const path = (window.location.pathname || '').toLowerCase();
            const search = window.location.search || '';
            return `${path}${search}`;
        }
    }

    function getTableStorageKey(settings) {
        const tableId = settings?.nTable?.id || settings?.sTableId || 'datatable';
        return [
            'inventar',
            'datatable-state',
            getDataTableScope(),
            getCurrentLocationKey(),
            tableId
        ].join('::');
    }

    function getTrackedControls(tableElement) {
        if (!tableElement) {
            return [];
        }

        const tracked = [];
        const seenElements = new Set();

        function pushControl(control) {
            if (!(control instanceof HTMLElement)
                || seenElements.has(control)
                || control.closest('[data-datatable-state-ignore="true"]')) {
                return;
            }

            seenElements.add(control);
            tracked.push(control);
        }

        tableElement
            .querySelectorAll('thead tr.filters input, thead tr.filters select, thead tr.filters textarea')
            .forEach(pushControl);

        if (tableElement.id) {
            document
                .querySelectorAll(`[data-datatable-target="${tableElement.id}"]`)
                .forEach(pushControl);
        }

        // Warehouse/type fields live outside the table but control the same result set.
        // A page with one DataTable can safely restore them as part of that table's state.
        if (window.jQuery && $.fn?.dataTable && $.fn.dataTable.tables().length === 1) {
            document.querySelectorAll(sharedFilterControlSelector).forEach(pushControl);
        }

        return tracked.map(function (control, index) {
            const explicitKey = control.dataset?.datatableStateKey;
            const key = explicitKey
                || (control.id ? `id:${control.id}` : null)
                || (control.name ? `name:${control.name}` : null)
                || `index:${index}`;

            return { control, key };
        });
    }

    function readControlValue(control) {
        if (!control || control.disabled) {
            return undefined;
        }

        if (control instanceof HTMLInputElement && (control.type === 'checkbox' || control.type === 'radio')) {
            return control.checked;
        }

        return {
            value: control.value ?? '',
            exactFilterValue: control.dataset?.exactFilterValue || null
        };
    }

    function writeControlValue(control, value) {
        if (!control || typeof value === 'undefined') {
            return;
        }

        if (control instanceof HTMLInputElement && (control.type === 'checkbox' || control.type === 'radio')) {
            control.checked = value === true || value === 'true' || value === 1 || value === '1';
            return;
        }

        const savedControlValue = value && typeof value === 'object' && !Array.isArray(value)
            ? value
            : { value: value ?? '', exactFilterValue: null };

        control.value = savedControlValue.value ?? '';
        if (savedControlValue.exactFilterValue) {
            control.dataset.exactFilterValue = savedControlValue.exactFilterValue;
        } else {
            delete control.dataset.exactFilterValue;
        }
    }

    function captureExtraControlState(tableElement) {
        const values = {};

        getTrackedControls(tableElement).forEach(function (entry) {
            const value = readControlValue(entry.control);
            if (typeof value !== 'undefined') {
                values[entry.key] = value;
            }
        });

        return values;
    }

    function triggerControlRefresh(control) {
        if (!(control instanceof HTMLElement)) {
            return;
        }

        control.dispatchEvent(new Event('input', { bubbles: true }));
        control.dispatchEvent(new Event('change', { bubbles: true }));
    }

    function shouldRefreshControl(control) {
        if (!(control instanceof HTMLElement)) {
            return false;
        }

        return control.matches('thead tr.filters input[type="date"]')
            || control.closest('[data-datatable-state-refresh="true"]') !== null;
    }

    function restoreExtraControlState(tableElement, savedValues) {
        if (!tableElement || !savedValues || typeof savedValues !== 'object') {
            return;
        }

        const restoredControls = [];

        getTrackedControls(tableElement).forEach(function (entry) {
            if (!Object.prototype.hasOwnProperty.call(savedValues, entry.key)) {
                return;
            }

            writeControlValue(entry.control, savedValues[entry.key]);
            if (shouldRefreshControl(entry.control)) {
                restoredControls.push(entry.control);
            }
        });

        if (restoredControls.length === 0) {
            return;
        }

        window.setTimeout(function () {
            restoredControls.forEach(triggerControlRefresh);
        }, 0);
    }

    function getLoadedPageIndex(api, loadedState) {
        if (!loadedState) {
            return 0;
        }

        const start = Number(loadedState.start || 0);
        const length = Number(loadedState.length || api.page.len() || 25);

        if (!Number.isFinite(start) || start <= 0 || !Number.isFinite(length) || length <= 0) {
            return 0;
        }

        return Math.floor(start / length);
    }

    function restorePagingState(api, loadedState) {
        if (!api || !loadedState) {
            return;
        }

        const pageInfo = api.page.info();
        if (!pageInfo) {
            return;
        }

        const desiredPage = getLoadedPageIndex(api, loadedState);
        const lastPage = Math.max(0, (pageInfo.pages || 1) - 1);
        const pageToRestore = Math.min(desiredPage, lastPage);

        if (pageInfo.page !== pageToRestore) {
            api.page(pageToRestore).draw('page');
        }
    }

    function schedulePagingRestore(api, loadedState) {
        [0, 40, 140].forEach(function (delay) {
            window.setTimeout(function () {
                restorePagingState(api, loadedState);
            }, delay);
        });
    }

    function getPendingStatePath(storageKey) {
        return `${storageKey}::pending`;
    }

    function getSavedStatePath(storageKey) {
        return `${storageKey}::saved`;
    }

    function cloneState(value) {
        if (!value || typeof value !== 'object') {
            return value ?? null;
        }

        try {
            return JSON.parse(JSON.stringify(value));
        } catch {
            return null;
        }
    }

    function getNormalizedPathname(urlValue) {
        if (!urlValue) {
            return '';
        }

        try {
            const parsedUrl = new URL(urlValue, window.location.origin);
            return (parsedUrl.pathname || '').toLowerCase();
        } catch {
            return '';
        }
    }

    function getReferrerPathname() {
        try {
            if (!document.referrer) {
                return '';
            }

            const parsedUrl = new URL(document.referrer);
            if (parsedUrl.origin !== window.location.origin) {
                return '';
            }

            return (parsedUrl.pathname || '').toLowerCase();
        } catch {
            return '';
        }
    }

    function isRestorableActionUrl(urlValue) {
        const pathname = getNormalizedPathname(urlValue);
        return pathname ? restorableActionPattern.test(pathname) : false;
    }

    function getOwningDataTableElement(element) {
        const tableElement = element?.closest('table');
        if (!tableElement || !(window.jQuery && $.fn && $.fn.dataTable)) {
            return null;
        }

        if (!$.fn.dataTable.isDataTable(tableElement)) {
            return null;
        }

        return tableElement;
    }

    function getSingleDataTableElement() {
        if (!(window.jQuery && $.fn?.dataTable)) {
            return null;
        }

        const tableElements = $.fn.dataTable.tables();
        return tableElements.length === 1 && $.fn.dataTable.isDataTable(tableElements[0])
            ? tableElements[0]
            : null;
    }

    function getCurrentStateFromSettings(settings) {
        if (!settings) {
            return null;
        }

        return cloneState(settings._inventarCurrentState) || null;
    }

    function saveCurrentDataTableState(tableElement, expectedReferrerPath) {
        if (!tableElement || !(window.jQuery && $.fn?.dataTable) || !$.fn.dataTable.isDataTable(tableElement)) {
            return;
        }

        const api = $(tableElement).DataTable();
        if (!api) {
            return;
        }

        if (api.state && typeof api.state.save === 'function') {
            api.state.save();
        }

        const settings = api.settings()[0];
        const state = getCurrentStateFromSettings(settings);
        if (!state) {
            return;
        }

        state._inventarExtraControls = captureExtraControlState(tableElement);
        settings._inventarCurrentState = cloneState(state);
        persistSavedState(settings, state);

        if (expectedReferrerPath) {
            persistPendingState(settings, state, expectedReferrerPath);
        }
    }

    function persistPendingState(settings, state, expectedReferrerPath) {
        const storage = getSessionStorage();
        if (!storage) {
            return;
        }

        try {
            const payload = {
                state: state,
                expectedReferrerPath: expectedReferrerPath || '',
                savedAtUtc: new Date().toISOString()
            };

            storage.setItem(getPendingStatePath(getTableStorageKey(settings)), JSON.stringify(payload));
        } catch {
            // Ignore private mode/quota failures and fall back gracefully.
        }
    }

    function persistSavedState(settings, state) {
        const storage = getSessionStorage();
        if (!storage || !state) {
            return;
        }

        try {
            storage.setItem(getSavedStatePath(getTableStorageKey(settings)), JSON.stringify({
                state: state,
                savedAtUtc: new Date().toISOString()
            }));
        } catch {
            // Ignore private mode/quota failures and fall back gracefully.
        }
    }

    function loadPendingState(settings) {
        const storage = getSessionStorage();
        if (!storage) {
            return null;
        }

        try {
            const pendingPath = getPendingStatePath(getTableStorageKey(settings));
            const rawState = storage.getItem(pendingPath);
            if (!rawState) {
                return null;
            }

            const payload = JSON.parse(rawState);
            const expectedReferrerPath = (payload?.expectedReferrerPath || '').toLowerCase();
            const actualReferrerPath = getReferrerPathname();

            storage.removeItem(pendingPath);

            if (!payload?.state || !expectedReferrerPath || actualReferrerPath !== expectedReferrerPath) {
                return null;
            }

            return payload.state;
        } catch {
            return null;
        }
    }

    function loadSavedState(settings) {
        const storage = getSessionStorage();
        if (!storage) {
            return null;
        }

        try {
            const rawState = storage.getItem(getSavedStatePath(getTableStorageKey(settings)));
            if (!rawState) {
                return null;
            }

            const payload = JSON.parse(rawState);
            return payload?.state || null;
        } catch {
            return null;
        }
    }

    function restoreColumnFilterInputs(tableElement, loadedState) {
        if (!tableElement || !loadedState?.columns) {
            return;
        }

        const controls = tableElement.querySelectorAll('thead tr.filters input, thead tr.filters select, thead tr.filters textarea');
        controls.forEach(function (control) {
            if (!(control instanceof HTMLElement) || control instanceof HTMLInputElement && (control.type === 'checkbox' || control.type === 'radio')) {
                return;
            }

            const explicitIndex = control.dataset?.columnIndex;
            const columnIndex = explicitIndex
                ? Number(explicitIndex)
                : Array.from(control.closest('tr')?.children || []).indexOf(control.closest('th'));

            if (!Number.isInteger(columnIndex) || columnIndex < 0) {
                return;
            }

            if (control instanceof HTMLInputElement && control.type === 'date') {
                return;
            }

            const columnState = loadedState.columns[columnIndex];
            const searchValue = columnState?.search?.search ?? '';
            if (typeof searchValue !== 'string') {
                return;
            }

            control.value = searchValue;
        });
    }

    function persistAllDataTableStates() {
        if (!(window.jQuery && $.fn?.dataTable)) {
            return;
        }

        $.fn.dataTable.tables().forEach(function (tableElement) {
            if (!$.fn.dataTable.isDataTable(tableElement)) {
                return;
            }

            const api = $(tableElement).DataTable();
            if (api?.state && typeof api.state.save === 'function') {
                api.state.save();
            }
        });
    }

    window.InventarDataTableState = {
        initialize: function () {
            if (window.__inventarDataTableStateInitialized) {
                return;
            }

            if (!(window.jQuery && $.fn && $.fn.dataTable)) {
                return;
            }

            window.__inventarDataTableStateInitialized = true;

            $.extend(true, $.fn.dataTable.defaults, {
                pageLength: 25,
                stateSave: true,
                stateDuration: -1,
                stateSaveCallback: function (settings, data) {
                    const savedState = cloneState(data);
                    settings._inventarCurrentState = savedState;
                    persistSavedState(settings, savedState);
                },
                stateLoadCallback: function (settings) {
                    const loadedState = loadPendingState(settings) || loadSavedState(settings);
                    if (loadedState) {
                        settings._inventarCurrentState = cloneState(loadedState);
                    }

                    return loadedState;
                }
            });

            $(document).on('stateSaveParams.dt.inventarState', function (event, settings, data) {
                if (!settings?.nTable || !data) {
                    return;
                }

                data._inventarExtraControls = captureExtraControlState(settings.nTable);
                settings._inventarCurrentState = cloneState(data);
            });

            $(document).on('init.dt.inventarState', function (event, settings) {
                if (!settings?.nTable) {
                    return;
                }

                const api = new $.fn.dataTable.Api(settings);
                const loadedState = api.state.loaded();

                if (!loadedState) {
                    return;
                }

                if (loadedState._inventarExtraControls) {
                    restoreExtraControlState(settings.nTable, loadedState._inventarExtraControls);
                }
                restoreColumnFilterInputs(settings.nTable, loadedState);

                // Dropdown filters retain their exact selected value separately from
                // DataTables' text search. Rebuild those exact-match constraints.
                window.InventarTableFilterOptions?.refresh?.(settings.nTable);
                window.setTimeout(function () {
                    api.draw(false);
                }, 0);

                schedulePagingRestore(api, loadedState);
            });

            $(document).on('input.inventarState change.inventarState',
                'thead tr.filters input, thead tr.filters select, thead tr.filters textarea, ' + sharedFilterControlSelector,
                function () {
                    const tableElement = getOwningDataTableElement(this) || getSingleDataTableElement();
                    saveCurrentDataTableState(tableElement);
                });

            // Capture warehouse/type changes before individual views can start a
            // server-side reload. This preserves column filters and date ranges
            // even when the view navigates immediately from its own change handler.
            document.addEventListener('change', function (event) {
                const control = event.target;
                if (!(control instanceof HTMLElement) || !control.matches(sharedFilterControlSelector)) {
                    return;
                }

                saveCurrentDataTableState(getOwningDataTableElement(control) || getSingleDataTableElement());
            }, true);

            $(document).on('click.inventarState', 'a[href]', function () {
                const href = this.getAttribute('href');
                if (!isRestorableActionUrl(href)) {
                    return;
                }

                const tableElement = getOwningDataTableElement(this) || getSingleDataTableElement();
                saveCurrentDataTableState(tableElement, getNormalizedPathname(href));
            });

            $(document).on('submit.inventarState', 'table form[action]', function () {
                const action = this.getAttribute('action');
                if (!isRestorableActionUrl(action)) {
                    return;
                }

                const tableElement = getOwningDataTableElement(this) || getSingleDataTableElement();
                saveCurrentDataTableState(tableElement, getNormalizedPathname(action));
            });

            window.addEventListener('pagehide', persistAllDataTableStates);
        }
    };

    window.InventarDataTableState.persistAll = persistAllDataTableStates;
})();

(function () {
    // Version two stores every column as a proportion of the table, rather than
    // independent pixel widths that could make a table wider than its container.
    const storagePrefix = 'inventar::datatable-column-widths-v2';
    const minimumColumnWidth = 48;
    const enabledTables = new WeakMap();

    function supportsColumnResizing() {
        return window.innerWidth > 768
            && typeof window.matchMedia === 'function'
            && window.matchMedia('(pointer: fine)').matches;
    }

    function getSessionStorage() {
        try {
            return window.sessionStorage;
        } catch {
            return null;
        }
    }

    function getTableScope() {
        const scope = document.body?.dataset?.datatableStateScope;
        return scope && scope.trim()
            ? encodeURIComponent(scope.trim().toLowerCase())
            : 'anonymous';
    }

    function getStorageKey(tableElement) {
        const path = (window.location.pathname || '').toLowerCase();
        const tableId = tableElement.id || 'datatable';
        return [storagePrefix, getTableScope(), path, tableId].join('::');
    }

    function getSavedWidths(tableElement) {
        const storage = getSessionStorage();
        if (!storage) {
            return {};
        }

        try {
            const savedWidths = JSON.parse(storage.getItem(getStorageKey(tableElement)) || '{}');
            return savedWidths && typeof savedWidths === 'object' ? savedWidths : {};
        } catch {
            return {};
        }
    }

    function saveWidths(tableElement, widths) {
        const storage = getSessionStorage();
        if (!storage) {
            return;
        }

        try {
            storage.setItem(getStorageKey(tableElement), JSON.stringify(widths));
        } catch {
            // Ignore unavailable storage and keep the resizing behavior functional.
        }
    }

    function getHeaderCells(tableElement) {
        const headerRow = tableElement.tHead?.rows?.[0];
        return headerRow ? Array.from(headerRow.cells) : [];
    }

    function isResizableHeaderCell(headerCell) {
        return headerCell
            && headerCell.colSpan === 1
            && headerCell.getClientRects().length > 0
            && window.getComputedStyle(headerCell).display !== 'none';
    }

    function getResizableColumnIndexes(tableElement) {
        return getHeaderCells(tableElement)
            .map(function (headerCell, columnIndex) {
                return isResizableHeaderCell(headerCell) ? columnIndex : null;
            })
            .filter(function (columnIndex) {
                return Number.isInteger(columnIndex);
            });
    }

    function getEffectiveMinimumColumnWidth(tableElement) {
        const columnIndexes = getResizableColumnIndexes(tableElement);
        const totalWidth = columnIndexes.reduce(function (sum, columnIndex) {
            const headerCell = getHeaderCells(tableElement)[columnIndex];
            return sum + (headerCell?.getBoundingClientRect().width || 0);
        }, 0);

        if (!columnIndexes.length || totalWidth <= 0) {
            return minimumColumnWidth;
        }

        // Dense tables may have more columns than can all be 48px wide.
        return Math.min(minimumColumnWidth, Math.max(24, totalWidth / columnIndexes.length));
    }

    function getColumnElement(tableElement, columnIndex) {
        return tableElement.querySelector(`colgroup col[data-dt-column="${columnIndex}"]`)
            || tableElement.querySelectorAll('colgroup col')[columnIndex]
            || null;
    }

    function applyColumnWidth(tableElement, columnIndex, width, minimumWidth) {
        const normalizedWidth = Math.max(minimumWidth, Math.round(Number(width) || 0));
        const headerCell = getHeaderCells(tableElement)[columnIndex];
        const columnElement = getColumnElement(tableElement, columnIndex);

        if (headerCell) {
            headerCell.style.width = `${normalizedWidth}px`;
            headerCell.style.minWidth = `${normalizedWidth}px`;
        }

        if (columnElement) {
            columnElement.style.width = `${normalizedWidth}px`;
            columnElement.style.minWidth = `${normalizedWidth}px`;
        }
    }

    function getCurrentColumnWidths(tableElement) {
        const widths = {};
        getResizableColumnIndexes(tableElement).forEach(function (columnIndex) {
            const headerCell = getHeaderCells(tableElement)[columnIndex];
            const width = headerCell?.getBoundingClientRect().width || 0;
            if (width > 0) {
                widths[columnIndex] = width;
            }
        });

        return widths;
    }

    function normalizeWidths(widths) {
        const totalWidth = Object.values(widths).reduce(function (sum, width) {
            return sum + width;
        }, 0);

        if (totalWidth <= 0) {
            return {};
        }

        return Object.fromEntries(Object.entries(widths).map(function ([columnIndex, width]) {
            return [columnIndex, width / totalWidth];
        }));
    }

    function lockTableLayout(tableElement, widths) {
        const minimumWidth = getEffectiveMinimumColumnWidth(tableElement);
        tableElement.classList.add('inventar-column-resize-locked');
        tableElement.style.tableLayout = 'fixed';
        tableElement.style.width = '100%';
        tableElement.style.maxWidth = '100%';

        Object.entries(widths).forEach(function ([columnIndex, width]) {
            applyColumnWidth(tableElement, Number(columnIndex), width, minimumWidth);
        });
    }

    function getResizePartner(tableElement, columnIndex) {
        const columnIndexes = getResizableColumnIndexes(tableElement);
        const currentPosition = columnIndexes.indexOf(columnIndex);
        if (currentPosition < 0) {
            return null;
        }

        return columnIndexes[currentPosition + 1]
            ?? columnIndexes[currentPosition - 1]
            ?? null;
    }

    function applySavedWidths(tableElement) {
        const widths = getSavedWidths(tableElement);
        const currentWidths = getCurrentColumnWidths(tableElement);
        const columnIndexes = Object.keys(currentWidths);
        if (!columnIndexes.length || !Object.keys(widths).length) {
            return;
        }

        const savedRatios = {};
        let ratioTotal = 0;
        columnIndexes.forEach(function (columnIndex) {
            const savedRatio = Number(widths[columnIndex]);
            const ratio = Number.isFinite(savedRatio) && savedRatio > 0
                ? savedRatio
                : currentWidths[columnIndex];
            savedRatios[columnIndex] = ratio;
            ratioTotal += ratio;
        });

        const currentTotalWidth = Object.values(currentWidths).reduce(function (sum, width) {
            return sum + width;
        }, 0);
        if (ratioTotal <= 0 || currentTotalWidth <= 0) {
            return;
        }

        const restoredWidths = {};
        columnIndexes.forEach(function (columnIndex) {
            restoredWidths[columnIndex] = (savedRatios[columnIndex] / ratioTotal) * currentTotalWidth;
        });

        lockTableLayout(tableElement, restoredWidths);
    }

    function addResizeHandles(tableElement) {
        const resizableColumnIndexes = getResizableColumnIndexes(tableElement);
        const lastResizableColumnIndex = resizableColumnIndexes.at(-1);
        getHeaderCells(tableElement).forEach(function (headerCell, columnIndex) {
            if (!isResizableHeaderCell(headerCell) || columnIndex === lastResizableColumnIndex) {
                headerCell.querySelector('.inventar-column-resize-handle')?.remove();
                return;
            }

            if (headerCell.querySelector('.inventar-column-resize-handle')) {
                return;
            }

            const handle = document.createElement('span');
            handle.className = 'inventar-column-resize-handle';
            handle.dataset.columnIndex = String(columnIndex);
            handle.setAttribute('aria-hidden', 'true');
            headerCell.appendChild(handle);
        });
    }

    function scheduleSavedWidthApplication(tableElement) {
        // DataTables can finish its automatic width calculation after initialization.
        [0, 80, 220].forEach(function (delay) {
            window.setTimeout(function () {
                applySavedWidths(tableElement);
            }, delay);
        });
    }

    function enable(tableElement) {
        if (!(tableElement instanceof HTMLTableElement)
            || tableElement.dataset.columnResizing === 'false'
            || !getHeaderCells(tableElement).length
            || !supportsColumnResizing()) {
            return;
        }

        if (enabledTables.has(tableElement)) {
            addResizeHandles(tableElement);
            scheduleSavedWidthApplication(tableElement);
            return;
        }

        const state = {
            widths: getSavedWidths(tableElement),
            activeResize: null,
            suppressHandleClickUntil: 0
        };

        enabledTables.set(tableElement, state);
        tableElement.classList.add('inventar-column-resizable');
        addResizeHandles(tableElement);
        scheduleSavedWidthApplication(tableElement);

        tableElement.addEventListener('pointerdown', function (event) {
            const handle = event.target instanceof Element
                ? event.target.closest('.inventar-column-resize-handle')
                : null;
            if (!handle || !tableElement.contains(handle) || event.button !== 0) {
                return;
            }

            const columnIndex = Number(handle.dataset.columnIndex);
            const partnerColumnIndex = getResizePartner(tableElement, columnIndex);
            if (!Number.isInteger(columnIndex) || !Number.isInteger(partnerColumnIndex)) {
                return;
            }

            event.preventDefault();
            event.stopPropagation();

            // Freeze the current distribution first, so changing two columns
            // cannot increase the table's total width.
            lockTableLayout(tableElement, getCurrentColumnWidths(tableElement));

            const headerCell = getHeaderCells(tableElement)[columnIndex];
            const partnerHeaderCell = getHeaderCells(tableElement)[partnerColumnIndex];
            if (!headerCell || !partnerHeaderCell) {
                return;
            }

            state.activeResize = {
                columnIndex: columnIndex,
                partnerColumnIndex: partnerColumnIndex,
                startX: event.clientX,
                startWidth: headerCell.getBoundingClientRect().width,
                startPartnerWidth: partnerHeaderCell.getBoundingClientRect().width,
                minimumWidth: getEffectiveMinimumColumnWidth(tableElement)
            };

            document.body.classList.add('inventar-column-resizing');
        });

        tableElement.addEventListener('click', function (event) {
            const handle = event.target instanceof Element
                ? event.target.closest('.inventar-column-resize-handle')
                : null;
            if (!handle || Date.now() > state.suppressHandleClickUntil) {
                return;
            }

            event.preventDefault();
            event.stopImmediatePropagation();
        }, true);

        window.addEventListener('pointermove', function (event) {
            if (!state.activeResize) {
                return;
            }

            const requestedDelta = event.clientX - state.activeResize.startX;
            const minimumDelta = state.activeResize.minimumWidth - state.activeResize.startWidth;
            const maximumDelta = state.activeResize.startPartnerWidth - state.activeResize.minimumWidth;
            const delta = Math.min(maximumDelta, Math.max(minimumDelta, requestedDelta));

            applyColumnWidth(
                tableElement,
                state.activeResize.columnIndex,
                state.activeResize.startWidth + delta,
                state.activeResize.minimumWidth);
            applyColumnWidth(
                tableElement,
                state.activeResize.partnerColumnIndex,
                state.activeResize.startPartnerWidth - delta,
                state.activeResize.minimumWidth);
        });

        function finishResize() {
            if (!state.activeResize) {
                return;
            }

            state.widths = normalizeWidths(getCurrentColumnWidths(tableElement));
            saveWidths(tableElement, state.widths);

            state.activeResize = null;
            state.suppressHandleClickUntil = Date.now() + 300;
            document.body.classList.remove('inventar-column-resizing');
        }

        window.addEventListener('pointerup', finishResize);
        window.addEventListener('pointercancel', finishResize);
    }

    function enableExistingTables() {
        document.querySelectorAll('table').forEach(enable);
    }

    function initialize() {
        if (window.__inventarColumnResizerInitialized) {
            return;
        }

        window.__inventarColumnResizerInitialized = true;

        if (window.jQuery && $.fn && $.fn.dataTable) {
            $(document).on('init.dt.inventarColumnResizer', function (event, settings) {
                enable(settings?.nTable);
            });
        }

        if (document.readyState === 'loading') {
            document.addEventListener('DOMContentLoaded', enableExistingTables, { once: true });
        } else {
            enableExistingTables();
        }
    }

})();

(function () {
    function getWarehouseFilterInputs() {
        return Array.from(document.querySelectorAll('.inventory-report-warehouse-filter'));
    }

    function getProductTypeFilterInputs() {
        return Array.from(document.querySelectorAll('.inventory-report-product-type-filter'));
    }

    function getReportFilterSelection() {
        var filters = getWarehouseFilterInputs();
        var kasmirFilter = filters.find(function (input) {
            return input.dataset.warehouse === 'kasmir';
        });
        var nagradaFilter = filters.find(function (input) {
            return input.dataset.warehouse === 'nagrada';
        });
        var typeFilters = getProductTypeFilterInputs();
        var unitFilter = typeFilters.find(function (input) {
            return input.dataset.productType === 'unit';
        });
        var m2Filter = typeFilters.find(function (input) {
            return input.dataset.productType === 'm2';
        });

        return {
            includeKasmir: kasmirFilter ? kasmirFilter.checked : true,
            includeNagrada: nagradaFilter ? nagradaFilter.checked : true,
            includeUnit: unitFilter ? unitFilter.checked : true,
            includeM2: m2Filter ? m2Filter.checked : true
        };
    }

    function synchronizeReportFilters(selection) {
        getWarehouseFilterInputs().forEach(function (input) {
            if (input.dataset.warehouse === 'kasmir') {
                input.checked = selection.includeKasmir;
            }

            if (input.dataset.warehouse === 'nagrada') {
                input.checked = selection.includeNagrada;
            }
        });

        getProductTypeFilterInputs().forEach(function (input) {
            if (input.dataset.productType === 'unit') {
                input.checked = selection.includeUnit;
            }

            if (input.dataset.productType === 'm2') {
                input.checked = selection.includeM2;
            }
        });
    }

    document.addEventListener('change', function (event) {
        if (!(event.target instanceof HTMLInputElement) ||
            (!event.target.classList.contains('inventory-report-warehouse-filter') &&
                !event.target.classList.contains('inventory-report-product-type-filter'))) {
            return;
        }

        var selection = getReportFilterSelection();
        if (event.target.dataset.warehouse === 'kasmir') {
            selection.includeKasmir = event.target.checked;
        }

        if (event.target.dataset.warehouse === 'nagrada') {
            selection.includeNagrada = event.target.checked;
        }

        if (event.target.dataset.productType === 'unit') {
            selection.includeUnit = event.target.checked;
        }

        if (event.target.dataset.productType === 'm2') {
            selection.includeM2 = event.target.checked;
        }

        if (!selection.includeUnit && !selection.includeM2) {
            event.target.checked = true;
            return;
        }

        synchronizeReportFilters(selection);

        var url = new URL(window.location.href);
        url.searchParams.set('includeKasmir', selection.includeKasmir.toString());
        url.searchParams.set('includeNagrada', selection.includeNagrada.toString());
        url.searchParams.set('includeUnit', selection.includeUnit.toString());
        url.searchParams.set('includeM2', selection.includeM2.toString());
        window.InventarPageLoader?.showForNavigation();
        window.location.assign(url.toString());
    });

    window.InventarWarehouseReportFilters = {
        getSelection: getReportFilterSelection
    };
})();

(function () {
    function getNewTableWarehouseSelection(modalElement) {
        var filters = Array.from(modalElement.querySelectorAll('.inventory-report-new-table-warehouse-filter'));
        var kasmirFilter = filters.find(function (input) {
            return input.dataset.warehouse === 'kasmir';
        });
        var nagradaFilter = filters.find(function (input) {
            return input.dataset.warehouse === 'nagrada';
        });

        return {
            includeKasmir: kasmirFilter ? kasmirFilter.checked : true,
            includeNagrada: nagradaFilter ? nagradaFilter.checked : true
        };
    }

    window.InventarNewTableWarehouseSelection = {
        open: function (onConfirm) {
            var modalElement = document.getElementById('newTableWarehouseSelectionModal');
            var confirmButton = document.getElementById('confirmNewTableWarehouseSelection');
            if (!modalElement || !confirmButton || typeof window.bootstrap === 'undefined') {
                return;
            }

            var modal = window.bootstrap.Modal.getOrCreateInstance(modalElement);
            confirmButton.onclick = function () {
                var selection = getNewTableWarehouseSelection(modalElement);
                modal.hide();
                onConfirm(selection);
            };

            modal.show();
        }
    };
})();

(function () {
    const pendingCreationKey = 'inventar.newTable.pendingCreation';

    function getCurrentWarehouseSelection() {
        return window.InventarWarehouseReportFilters?.getSelection?.() ?? {
            includeKasmir: true,
            includeNagrada: true
        };
    }

    function selectionsMatch(left, right) {
        return left.includeKasmir === right.includeKasmir
            && left.includeNagrada === right.includeNagrada;
    }

    function activateCustomTable(button) {
        button.dataset.newTableWarehouseConfirmed = 'true';
        button.click();
    }

    function initializeNewTableControls() {
        const modalElement = document.getElementById('newTableWarehouseSelectionModal');
        const toggleButton = document.getElementById('toggleCustomTable');
        const customTableSection = document.getElementById('customTableSection');
        const toolbar = toggleButton?.closest('.inventory-report-toolbar');
        const searchContainer = toolbar?.querySelector('.inventory-report-toolbar__search');
        const addButton = document.getElementById('addToCustomTable');

        if (!modalElement || !toggleButton || !customTableSection || !searchContainer) {
            return;
        }

        // A selection is added through the input itself, so the redundant button is not shown.
        if (addButton) {
            addButton.hidden = true;
        }

        function syncSearchVisibility() {
            searchContainer.hidden = customTableSection.hidden;
        }

        syncSearchVisibility();
        new MutationObserver(syncSearchVisibility).observe(customTableSection, {
            attributes: true,
            attributeFilter: ['hidden']
        });

        try {
            const pendingCreation = JSON.parse(sessionStorage.getItem(pendingCreationKey) || 'null');
            if (pendingCreation?.pathname === window.location.pathname) {
                sessionStorage.removeItem(pendingCreationKey);
                window.requestAnimationFrame(function () {
                    activateCustomTable(toggleButton);
                });
            }
        } catch {
            sessionStorage.removeItem(pendingCreationKey);
        }
    }

    document.addEventListener('click', function (event) {
        const toggleButton = event.target.closest('#toggleCustomTable');
        if (!toggleButton || !document.getElementById('newTableWarehouseSelectionModal')) {
            return;
        }

        if (toggleButton.dataset.newTableWarehouseConfirmed === 'true') {
            delete toggleButton.dataset.newTableWarehouseConfirmed;
            return;
        }

        const customTableSection = document.getElementById('customTableSection');
        if (!customTableSection?.hidden) {
            return;
        }

        event.preventDefault();
        event.stopPropagation();

        window.InventarNewTableWarehouseSelection?.open(function (selection) {
            const currentSelection = getCurrentWarehouseSelection();
            if (selectionsMatch(selection, currentSelection)) {
                activateCustomTable(toggleButton);
                return;
            }

            sessionStorage.setItem(pendingCreationKey, JSON.stringify({
                pathname: window.location.pathname
            }));

            const url = new URL(window.location.href);
            url.searchParams.set('includeKasmir', selection.includeKasmir.toString());
            url.searchParams.set('includeNagrada', selection.includeNagrada.toString());
            window.InventarPageLoader?.showForNavigation();
            window.location.assign(url.toString());
        });
    }, true);

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', initializeNewTableControls);
    } else {
        initializeNewTableControls();
    }
})();
