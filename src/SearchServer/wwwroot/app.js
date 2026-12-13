"use strict";

const STAGES = ["query_expansion", "keyword_search", "done"];
const REFRESH_INTERVAL_MS = 5_000;
const HEALTH_TIMEOUT_MS = 5_000;
const RECONNECT_MIN_MS = 1_000;
const RECONNECT_MAX_MS = 10_000;

// Must match Tokenizer.cs: the index ignores these words, so they are never a match and are not highlighted.
const MIN_TOKEN_LENGTH = 2;
const STOP_WORDS = new Set((
    "a about above after again against all am an and any are as at " +
    "be because been before being below between both but by can cannot " +
    "could did do does doing down during each every few for from further " +
    "had has have having he her here hers herself him himself his how " +
    "i if in into is it its itself just may me meanwhile might more " +
    "most much must my myself no nor not now of off often on once " +
    "one only or other our ours ourselves out over own really same say " +
    "she should so some such than that the their theirs them themselves " +
    "then there these they this those through to too under until up very " +
    "was we were what when where which while who whom why will with " +
    "without would you your yours yourself yourselves"
).split(" "));

// What the user can do about an error; other codes show only the server's message.
const ERROR_HINTS = {
    index_build_in_progress: "An index build is already running. Wait until it finishes.",
    invalid_query: "Enter a word or a phrase to search for.",
    invalid_threads: "Enter a whole number of threads from 1 to 64.",
    internal_error: "Something went wrong on the server. Try again, or check the server log.",
};

const byId = (id) => document.getElementById(id);

const searchForm = byId("search-form");
const queryInput = byId("query");
const searchButton = byId("search-button");
const searchMessage = byId("search-message");
const indexForm = byId("index-form");
const threadsInput = byId("threads");
const indexButton = byId("index-button");
const indexMessage = byId("index-message");

/** The open WebSocket, or null while disconnected. */
let socket = null;
let reconnectDelay = RECONNECT_MIN_MS;

/** The running search: { startedAt, stageIndex (next expected stage), original, expandedTerms }, or null. */
let search = null;

// --- Helpers ---

function formatMs(milliseconds) {
    return `${Math.round(milliseconds).toLocaleString("en-US")} ms`;
}

function createElement(tag, className, text) {
    const element = document.createElement(tag);
    element.className = className;
    if (text !== undefined) {
        element.textContent = text;
    }

    return element;
}

function setStatus(id, state, text) {
    const element = byId(id);
    element.dataset.state = state;
    element.querySelector("span").textContent = text;
}

function showMessage(element, kind, text, code = "") {
    element.dataset.kind = kind;
    element.dataset.code = code;
    element.textContent = text;
    element.hidden = false;
}

function describeError({ error, message }) {
    return `${ERROR_HINTS[error] ?? message} (${error})`;
}

// --- WebSocket connection ---

function connect() {
    const scheme = location.protocol === "https:" ? "wss:" : "ws:";
    const candidate = new WebSocket(`${scheme}//${location.host}/ws/search`);

    candidate.addEventListener("open", () => {
        socket = candidate;
        reconnectDelay = RECONNECT_MIN_MS;
        setStatus("status-socket", "ok", "connected");
        if (searchMessage.dataset.code === "connection_lost") {
            searchMessage.hidden = true;
        } else if (searchMessage.dataset.code === "search_interrupted") {
            showMessage(searchMessage, "info", "The connection is restored. The last search was interrupted, run it again.");
        }

        updateSearchButton();

        // A restarted server has lost its index.
        refreshHealth();
        refreshStats();
    });

    candidate.addEventListener("message", (event) => handleStage(JSON.parse(event.data)));

    // Also fires when the connection could not be opened.
    candidate.addEventListener("close", () => {
        socket = null;
        setStatus("status-socket", "error", "reconnecting");
        if (search !== null) {
            failSearch();
            showMessage(
                searchMessage,
                "error",
                "The connection was lost during the search. Reconnecting automatically.",
                "search_interrupted");
        } else if (searchMessage.dataset.code !== "search_interrupted") {
            // Failed reconnect attempts must not replace the message about the interrupted search.
            showMessage(
                searchMessage,
                "error",
                "No connection to the server. Reconnecting automatically.",
                "connection_lost");
        }

        updateSearchButton();
        refreshHealth();

        setTimeout(connect, reconnectDelay);
        reconnectDelay = Math.min(reconnectDelay * 2, RECONNECT_MAX_MS);
    });
}

// --- Search pipeline ---

function updateSearchButton() {
    searchButton.disabled = socket === null || search !== null;
    searchButton.textContent = search === null ? "Search" : "Searching…";
}

function setStage(name, state, time = "") {
    const element = document.querySelector(`[data-stage="${name}"]`);
    element.dataset.state = state;
    element.querySelector(".stage-time").textContent = time;
}

function resetStages() {
    STAGES.forEach((stage) => setStage(stage, "idle"));
}

function startSearch(event) {
    event.preventDefault();
    if (socket === null || search !== null) {
        return;
    }

    searchMessage.hidden = true;
    byId("expansion").hidden = true;
    byId("results").hidden = true;
    resetStages();
    setStage(STAGES[0], "waiting", "waiting…");

    // An empty query is sent too: validation is the server's job (stage "error", invalid_query).
    search = { startedAt: performance.now(), stageIndex: 0, original: "", expandedTerms: [] };
    socket.send(JSON.stringify({ query: queryInput.value }));
    updateSearchButton();
}

function handleStage({ stage, data }) {
    if (search === null) {
        return;
    }

    if (stage === "error") {
        failSearch();
        showMessage(searchMessage, "error", describeError(data), data.error);
        return;
    }

    setStage(stage, "complete", `+${formatMs(performance.now() - search.startedAt)}`);
    search.stageIndex = STAGES.indexOf(stage) + 1;
    if (search.stageIndex < STAGES.length) {
        setStage(STAGES[search.stageIndex], "waiting", "waiting…");
    }

    switch (stage) {
        case "query_expansion":
            search.original = data.original;
            search.expandedTerms = data.expanded_terms;
            renderExpansion(data);
            break;
        case "keyword_search":
            renderResults(data);
            break;
        case "done":
            search = null;
            updateSearchButton();
            break;
    }
}

/** Ends the running search and marks the stage that did not complete. */
function failSearch() {
    if (search.stageIndex < STAGES.length) {
        setStage(STAGES[search.stageIndex], "failed", "not completed");
    }

    search = null;
    updateSearchButton();
}

function renderExpansion({ original, expanded_terms: expandedTerms }) {
    byId("expansion-original").textContent = original;
    byId("expansion-terms").replaceChildren(
        ...(expandedTerms.length > 0
            ? expandedTerms.map((term) => createElement("span", "tag tag-expanded", term))
            : ["no words added, searching for the original query only"]));
    byId("expansion").hidden = false;
}

function renderResults({ results, time_ms: timeMs }) {
    const originalTerms = new Set(tokenize(search.original));
    const expandedTerms = new Set(search.expandedTerms);

    byId("results-summary").textContent = results.length > 0
        ? `${results.length} shown, keyword search took ${formatMs(timeMs)}`
        : `Nothing found, keyword search took ${formatMs(timeMs)}`;
    byId("results-list").replaceChildren(
        ...results.map((result) => createResult(result, originalTerms, expandedTerms)));
    byId("results").hidden = false;
}

function createResult({ doc_id: docId, score, snippet }, originalTerms, expandedTerms) {
    const bar = createElement("div", "score-bar");
    bar.style.width = `${score * 100}%`;
    const track = createElement("div", "score-track");
    track.append(bar);
    const scoreElement = createElement("div", "score");
    scoreElement.append(track, `score ${score.toFixed(4)}`);

    const header = createElement("div", "result-header");
    header.append(createElement("span", "result-id", docId), scoreElement);

    const snippetElement = createElement("p", "snippet");
    snippetElement.append(...highlight(snippet, originalTerms, expandedTerms));

    const item = createElement("li", "result");
    item.append(header, snippetElement);
    return item;
}

/** Same rules as Tokenizer.cs: runs of Latin letters, lower-cased, without stop words and single letters. */
function tokenize(text) {
    return (text.match(/[a-z]+/gi) ?? [])
        .map((word) => word.toLowerCase())
        .filter((word) => word.length >= MIN_TOKEN_LENGTH && !STOP_WORDS.has(word));
}

/** Splits the text into strings and <mark> elements; only whole words match, as in the index. */
function highlight(text, originalTerms, expandedTerms) {
    return text.split(/([a-z]+)/i).map((part) => {
        const word = part.toLowerCase();
        if (originalTerms.has(word)) {
            return createElement("mark", "match-original", part);
        }

        return expandedTerms.has(word) ? createElement("mark", "match-expanded", part) : part;
    });
}

// --- Index, statistics, health ---

async function buildIndex(event) {
    event.preventDefault();
    const startedAt = performance.now();
    const showProgress = () => {
        const seconds = Math.floor((performance.now() - startedAt) / 1000);
        showMessage(indexMessage, "info", `Building the index… ${seconds} s`);
    };

    indexButton.disabled = true;
    showProgress();
    const timer = setInterval(showProgress, 1000);
    try {
        const response = await fetch("/api/index", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ threads: threadsInput.valueAsNumber }),
        });
        const body = await response.json();
        if (response.ok) {
            const documents = body.documents_indexed.toLocaleString("en-US");
            showMessage(indexMessage, "ok", `Indexed ${documents} documents in ${formatMs(body.time_ms)}.`);
        } else {
            showMessage(indexMessage, "error", describeError(body), body.error);
        }
    } catch {
        showMessage(indexMessage, "error", "The server did not respond, so the index may not have been built.");
    } finally {
        clearInterval(timer);
        indexButton.disabled = false;
    }

    await refreshStats();
}

async function refreshStats() {
    try {
        const response = await fetch("/api/stats");
        const stats = await response.json();
        const built = stats.threads_used > 0;
        byId("stats-documents").textContent = built ? stats.documents.toLocaleString("en-US") : "not built";
        byId("stats-time").textContent = built ? formatMs(stats.index_build_time_ms) : "–";
        byId("stats-threads").textContent = built ? stats.threads_used : "–";
        if (!built && indexMessage.dataset.kind === "ok") {
            // The server was restarted: the "Indexed ..." message is about an index that is gone.
            indexMessage.hidden = true;
        }

        if (built && searchMessage.dataset.code === "index_not_built" && search === null) {
            // The server builds the index at startup, so it can appear without pressing the button.
            searchMessage.dataset.code = "";
            searchMessage.hidden = true;
            resetStages();
        }
    } catch {
        // The server is unreachable: the status line says so, and reconnecting refreshes the statistics.
    }
}

async function refreshHealth() {
    try {
        const response = await fetch("/api/health", { signal: AbortSignal.timeout(HEALTH_TIMEOUT_MS) });
        const health = await response.json();
        setStatus("status-server", health.status === "ok" ? "ok" : "error", health.status);
        setStatus("status-ollama", health.ollama ? "ok" : "error", health.ollama ? "available" : "unavailable");
    } catch {
        setStatus("status-server", "error", "unavailable");
        setStatus("status-ollama", "unknown", "unknown");
    }
}

searchForm.addEventListener("submit", startSearch);
indexForm.addEventListener("submit", buildIndex);
setInterval(() => {
    refreshHealth();
    refreshStats();
}, REFRESH_INTERVAL_MS);
refreshHealth();
refreshStats();
connect();
