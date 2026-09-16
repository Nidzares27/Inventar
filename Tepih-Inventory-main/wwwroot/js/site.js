// Please see documentation at https://docs.microsoft.com/aspnet/core/client-side/bundling-and-minification
// for details on configuring this project to bundle and minify static web assets.

// Write your JavaScript code.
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
    var dataTableTrackingInitialized = false;
    var bootOverlayReleased = false;
    var bootTrackingEnabled = true;
    var dataTableSequence = 0;
    var defaultLoaderMessage = '';

    function getBody() {
        return document.body instanceof HTMLElement ? document.body : null;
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
            bootTrackingEnabled = false;
            body.classList.remove('inventar-navigation-loading');
        }
    }

    function beginTask(taskName, options) {
        if (!taskName) {
            return null;
        }

        if (options && options.bootOnly && (!bootTrackingEnabled || bootOverlayReleased)) {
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

    function initializeLoader() {
        if (loaderInitialized) {
            return;
        }

        loaderInitialized = true;
        captureDefaultLoaderMessage();
        updateLoaderMessage();
        beginTask('window-load');

        if (document.readyState === 'complete') {
            finishTask('window-load');
        } else {
            window.addEventListener('load', function () {
                finishTask('window-load');
            }, { once: true });
        }

        if (document.readyState !== 'loading') {
            syncBodyState();
        } else {
            document.addEventListener('DOMContentLoaded', function () {
                syncBodyState();
            }, { once: true });
        }
    }

    function initializeDataTableTracking() {
        if (dataTableTrackingInitialized || !(window.jQuery && $.fn && $.fn.dataTable)) {
            return;
        }

        dataTableTrackingInitialized = true;

        $(document).on('preInit.dt.inventarPageLoader', function (event, settings) {
            if (!settings || settings._inventarPageLoaderTaskName) {
                return;
            }

            var tableId = settings.sTableId || settings.nTable?.id || ('datatable-' + (++dataTableSequence));
            var taskName = beginTask('datatable:' + tableId + ':' + (++dataTableSequence), { bootOnly: true });
            if (!taskName) {
                return;
            }

            settings._inventarPageLoaderTaskName = taskName;
            settings._inventarPageLoaderFailSafe = window.setTimeout(function () {
                finishTask(taskName);
            }, 15000);
        });

        $(document).on('init.dt.inventarPageLoader', function (event, settings) {
            if (!settings || !settings._inventarPageLoaderTaskName) {
                return;
            }

            if (settings._inventarPageLoaderFailSafe) {
                window.clearTimeout(settings._inventarPageLoaderFailSafe);
            }

            finishTask(settings._inventarPageLoaderTaskName);
            delete settings._inventarPageLoaderTaskName;
            delete settings._inventarPageLoaderFailSafe;
        });
    }

    function showForNavigation() {
        var body = getBody();
        if (!body) {
            return;
        }

        bootTrackingEnabled = true;
        bootOverlayReleased = false;
        body.classList.add('inventar-navigation-loading');
        beginTask('navigation');
    }

    window.InventarPageLoader = {
        initialize: initializeLoader,
        initializeDataTableTracking: initializeDataTableTracking,
        beginTask: beginTask,
        finishTask: finishTask,
        showForNavigation: showForNavigation,
        beginExport: beginExport,
        finishExport: finishTask
    };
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

        if (exactMatches.length > 0) {
            return sortValues(exactMatches);
        }

        if (normalizedSearch) {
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
            }
        });
    }

    function commitSelection(state, value, rows, states) {
        state.hiddenInput.value = value;
        state.textInput.value = value;
        clearInvalidSelections(state.key, rows, states);
    }

    function tryCommitUniqueSearch(state, rows, states) {
        var searchText = (state.textInput.value || '').trim();
        if (!searchText) {
            state.hiddenInput.value = '';
            state.textInput.value = '';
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
                var searchText = normalizeValue(state.textInput.value) === normalizeValue(state.hiddenInput.value)
                    ? ''
                    : state.textInput.value;
                openDropdown(state, searchText);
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
        const path = (window.location.pathname || '').toLowerCase();
        const search = window.location.search || '';
        return `${path}${search}`;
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
            if (!(control instanceof HTMLElement) || seenElements.has(control)) {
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

        return control.value ?? '';
    }

    function writeControlValue(control, value) {
        if (!control || typeof value === 'undefined') {
            return;
        }

        if (control instanceof HTMLInputElement && (control.type === 'checkbox' || control.type === 'radio')) {
            control.checked = value === true || value === 'true' || value === 1 || value === '1';
            return;
        }

        control.value = value ?? '';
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
            restoredControls.push(entry.control);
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

    function getCurrentStateFromSettings(settings) {
        if (!settings) {
            return null;
        }

        return cloneState(settings._inventarCurrentState) || null;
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

            const columnState = loadedState.columns[columnIndex];
            const searchValue = columnState?.search?.search ?? '';
            if (typeof searchValue !== 'string') {
                return;
            }

            control.value = searchValue;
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
                    settings._inventarCurrentState = cloneState(data);
                },
                stateLoadCallback: function (settings) {
                    const loadedState = loadPendingState(settings);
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

                schedulePagingRestore(api, loadedState);
            });

            $(document).on('click.inventarState', 'table a[href]', function () {
                const href = this.getAttribute('href');
                if (!isRestorableActionUrl(href)) {
                    return;
                }

                const tableElement = getOwningDataTableElement(this);
                if (!tableElement) {
                    return;
                }

                const api = $(tableElement).DataTable();
                if (!api) {
                    return;
                }

                if (api.state && typeof api.state.save === 'function') {
                    api.state.save();
                }

                const state = getCurrentStateFromSettings(api.settings()[0]);
                if (!state) {
                    return;
                }

                state._inventarExtraControls = captureExtraControlState(tableElement);
                persistPendingState(api.settings()[0], state, getNormalizedPathname(href));
            });

            $(document).on('submit.inventarState', 'table form[action]', function () {
                const action = this.getAttribute('action');
                if (!isRestorableActionUrl(action)) {
                    return;
                }

                const tableElement = getOwningDataTableElement(this);
                if (!tableElement) {
                    return;
                }

                const api = $(tableElement).DataTable();
                if (!api) {
                    return;
                }

                if (api.state && typeof api.state.save === 'function') {
                    api.state.save();
                }

                const state = getCurrentStateFromSettings(api.settings()[0]);
                if (!state) {
                    return;
                }

                state._inventarExtraControls = captureExtraControlState(tableElement);
                persistPendingState(api.settings()[0], state, getNormalizedPathname(action));
            });
        }
    };
})();

(function () {
    function getWarehouseFilterInputs() {
        return Array.from(document.querySelectorAll('.inventory-report-warehouse-filter'));
    }

    function getWarehouseSelection() {
        var filters = getWarehouseFilterInputs();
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

    function synchronizeWarehouseFilters(selection) {
        getWarehouseFilterInputs().forEach(function (input) {
            if (input.dataset.warehouse === 'kasmir') {
                input.checked = selection.includeKasmir;
            }

            if (input.dataset.warehouse === 'nagrada') {
                input.checked = selection.includeNagrada;
            }
        });
    }

    document.addEventListener('change', function (event) {
        if (!(event.target instanceof HTMLInputElement) || !event.target.classList.contains('inventory-report-warehouse-filter')) {
            return;
        }

        var selection = getWarehouseSelection();
        if (event.target.dataset.warehouse === 'kasmir') {
            selection.includeKasmir = event.target.checked;
        }

        if (event.target.dataset.warehouse === 'nagrada') {
            selection.includeNagrada = event.target.checked;
        }

        synchronizeWarehouseFilters(selection);

        var url = new URL(window.location.href);
        url.searchParams.set('includeKasmir', selection.includeKasmir.toString());
        url.searchParams.set('includeNagrada', selection.includeNagrada.toString());
        window.InventarPageLoader?.showForNavigation();
        window.location.assign(url.toString());
    });

    window.InventarWarehouseReportFilters = {
        getSelection: getWarehouseSelection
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
