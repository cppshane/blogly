const state = {
  posts: [],
  selectedSubId: null,
  workspace: "",
  listening: false,
  dirty: false,
  saving: false,
  saveTimer: null,
  pollTimer: null,
  polling: false,
  syncCount: 0,
  savedValue: null
};

const editor = document.querySelector("#editor");
const database = document.querySelector("#database");
const statusEl = document.querySelector("#listen-status");
const globalState = document.querySelector("#global-state");
const activity = document.querySelector("#activity");
const postList = document.querySelector("#post-list");
const filePath = document.querySelector("#file-path");
const listenToggle = document.querySelector("#listen-toggle");
const saveButton = document.querySelector("#save-file");
const workspaceInput = document.querySelector("#workspace");
const writeError = document.querySelector("#write-error");
const listError = document.querySelector("#list-error");

document.querySelectorAll(".tab").forEach((tab) => {
  tab.addEventListener("click", () => showView(tab.dataset.view));
});

document.querySelector("#refresh-posts").addEventListener("click", () => loadPosts());
document.querySelector("#post-filter").addEventListener("input", renderPosts);
listenToggle.addEventListener("click", () => {
  if (state.listening) stopListen();
  else startListen();
});
saveButton.addEventListener("click", () => saveFile());
editor.addEventListener("input", () => {
  if (editor.readOnly) return;
  state.dirty = true;
  setStatus("Unsaved edits in the post file.", "wait");
  clearTimeout(state.saveTimer);
  state.saveTimer = setTimeout(saveFile, 400);
});
editor.addEventListener("keydown", (event) => {
  if ((event.metaKey || event.ctrlKey) && event.key.toLowerCase() === "s") {
    event.preventDefault();
    clearTimeout(state.saveTimer);
    saveFile();
  }
});

document.querySelector("#crosspost-platform").addEventListener("change", syncPlatformFields);
document.querySelector("#new-form").addEventListener("submit", submitNew);
document.querySelector("#migrate-form").addEventListener("submit", submitMigrate);
document.querySelector("#crosspost-form").addEventListener("submit", submitCrosspost);
document.querySelector("#generate-form").addEventListener("submit", submitGenerate);

boot();

async function boot() {
  try {
    const defaults = await api("/api/defaults");
    state.workspace = defaults.workspace || "";
    workspaceInput.value = state.workspace;
    document.querySelector("#new-workspace").value = state.workspace;
    document.querySelector("#crosspost-workspace").value = state.workspace;
  } catch (error) {
    showBanner(writeError, error.message);
  }
  syncPlatformFields();
  await loadPosts();
}

async function api(path, options = {}) {
  const response = await fetch(path, {
    ...options,
    headers: {
      Accept: "application/json",
      ...(options.body ? { "Content-Type": "application/json" } : {}),
      ...(options.headers || {})
    }
  });
  const text = await response.text();
  let body = null;
  if (text) {
    try {
      body = JSON.parse(text);
    } catch {
      body = { error: text };
    }
  }
  if (!response.ok) {
    const message = body && body.error ? body.error : response.statusText;
    const failure = new Error(message);
    failure.status = response.status;
    throw failure;
  }
  return body;
}

function showView(name) {
  document.querySelectorAll(".view").forEach((view) => {
    view.hidden = view.id !== `view-${name}`;
  });
  document.querySelectorAll(".tab").forEach((tab) => {
    const active = tab.dataset.view === name;
    tab.classList.toggle("active", active);
    if (active) tab.setAttribute("aria-current", "page");
    else tab.removeAttribute("aria-current");
  });
}

async function loadPosts() {
  try {
    state.posts = await api("/api/posts");
    showBanner(listError, "");
  } catch (error) {
    state.posts = [];
    showBanner(listError, error.message);
  }
  renderPosts();
  fillPostIds();
}

function renderPosts() {
  const filter = document.querySelector("#post-filter").value.trim().toLowerCase();
  postList.replaceChildren();
  const visible = state.posts.filter((post) => {
    if (!filter) return true;
    return `${post.title || ""} ${post.uri || ""} ${post.subId}`.toLowerCase().includes(filter);
  });
  if (visible.length === 0) {
    const empty = document.createElement("p");
    empty.className = "empty";
    empty.textContent = state.posts.length === 0 ? "No posts yet. Create one from the New tab." : "No posts match that filter.";
    postList.append(empty);
    return;
  }
  visible.forEach((post) => {
    const button = document.createElement("button");
    button.type = "button";
    button.className = "post";
    button.setAttribute("role", "option");
    if (post.subId === state.selectedSubId) {
      button.classList.add("selected");
      button.setAttribute("aria-selected", "true");
    }
    const title = document.createElement("strong");
    title.textContent = post.title || "(untitled)";
    const meta = document.createElement("small");
    const date = typeof post.date === "string" ? post.date.slice(0, 10) : "";
    meta.textContent = `#${post.subId} · ${post.type || "post"} · ${post.uri || ""}${date ? " · " + date : ""}`;
    button.append(title, meta);
    button.addEventListener("click", () => selectPost(post.subId));
    postList.append(button);
  });
}

function fillPostIds() {
  const list = document.querySelector("#post-ids");
  list.replaceChildren();
  state.posts.forEach((post) => {
    const option = document.createElement("option");
    option.value = post.subId;
    option.label = post.title || post.uri || "";
    list.append(option);
  });
}

async function selectPost(subId) {
  if (state.listening && state.selectedSubId !== subId) {
    await stopListen();
  }
  state.selectedSubId = subId;
  state.dirty = false;
  renderPosts();
  updateControls();
  await Promise.all([loadEditorFromFile(), loadDatabase()]);
}

async function loadEditorFromFile() {
  if (state.selectedSubId == null) return;
  try {
    const file = await api(`/api/posts/${state.selectedSubId}/file?${workspaceQuery()}`);
    if (!state.dirty) {
      editor.value = file.content || "";
      state.savedValue = editor.value;
    }
    filePath.textContent = file.path || "";
    showBanner(writeError, "");
  } catch (error) {
    showBanner(writeError, error.message);
  }
}

async function loadDatabase() {
  if (state.selectedSubId == null) return;
  try {
    const post = await api(`/api/posts/${state.selectedSubId}`);
    showDatabase(post.content);
  } catch (error) {
    showBanner(writeError, error.message);
  }
}

function showDatabase(content) {
  if (content == null || content === "") {
    database.textContent = "(no content in the database yet)";
    return;
  }
  database.textContent = content;
}

async function startListen() {
  if (state.selectedSubId == null) return;
  clearTimeout(state.saveTimer);
  state.dirty = false;
  showBanner(writeError, "");
  try {
    const status = await api("/api/listen/start", {
      method: "POST",
      body: JSON.stringify({ subId: state.selectedSubId, workspace: workspaceInput.value.trim() })
    });
    state.workspace = workspaceInput.value.trim();
    applyStatus(status);
    await loadEditorFromFile();
    editor.readOnly = false;
    editor.focus();
    beginPoll();
  } catch (error) {
    showBanner(writeError, error.message);
  }
}

async function stopListen() {
  clearTimeout(state.saveTimer);
  try {
    const status = await api("/api/listen/stop", { method: "POST" });
    applyStatus(status);
  } catch (error) {
    showBanner(writeError, error.message);
  }
  endPoll();
  state.listening = false;
  state.dirty = false;
  editor.readOnly = true;
  updateControls();
  setStatus("Not listening.", "");
  globalState.textContent = "Idle";
  globalState.classList.remove("live");
}

async function saveFile() {
  if (state.selectedSubId == null || editor.readOnly || state.saving) {
    if (state.dirty && !state.saving) scheduleRetry();
    return;
  }
  const content = editor.value;
  state.saving = true;
  setStatus("Saving the file…", "wait");
  try {
    await api(`/api/posts/${state.selectedSubId}/file`, {
      method: "PUT",
      body: JSON.stringify({ workspace: state.workspace || workspaceInput.value.trim(), content })
    });
    if (editor.value === content) {
      state.dirty = false;
      state.savedValue = content;
      setStatus("File saved. Writing to the database…", "wait");
    } else {
      state.dirty = true;
      scheduleRetry();
    }
  } catch (error) {
    showBanner(writeError, error.message);
    setStatus(error.message, "bad");
  } finally {
    state.saving = false;
  }
}

function scheduleRetry() {
  clearTimeout(state.saveTimer);
  state.saveTimer = setTimeout(saveFile, 400);
}

function beginPoll() {
  endPoll();
  state.pollTimer = setInterval(poll, 700);
  poll();
}

function endPoll() {
  clearInterval(state.pollTimer);
  state.pollTimer = null;
}

async function poll() {
  if (state.polling) return;
  state.polling = true;
  try {
    const status = await api("/api/listen");
    applyStatus(status);
  } catch (error) {
    setStatus(error.message, "bad");
  } finally {
    state.polling = false;
  }
}

function applyStatus(status) {
  state.listening = Boolean(status.running);
  state.syncCount = status.syncCount || 0;
  if (status.workspace) state.workspace = status.workspace;
  if (status.running && status.subId != null && status.subId !== state.selectedSubId) {
    state.selectedSubId = status.subId;
    renderPosts();
  }
  renderActivity(status.log || []);
  if (!state.dirty && !state.saving && typeof status.fileContent === "string" && editor.value !== status.fileContent) {
    editor.value = status.fileContent;
    state.savedValue = status.fileContent;
  }
  if (status.databaseContent != null) showDatabase(status.databaseContent);
  if (status.uri && state.workspace) filePath.textContent = `${state.workspace.replace(/\/$/, "")}/${status.uri}.html`;

  editor.readOnly = !status.running;
  updateControls();

  if (status.error) {
    setStatus(status.error, "bad");
    globalState.textContent = "Listener error";
    globalState.classList.remove("live");
    return;
  }
  if (!status.running) {
    if (state.pollTimer) {
      endPoll();
      setStatus("Not listening.", "");
      globalState.textContent = "Idle";
      globalState.classList.remove("live");
    }
    return;
  }

  globalState.textContent = `Listening to #${status.subId}`;
  globalState.classList.add("live");
  if (state.dirty || state.saving) return;

  if (status.inSync && state.syncCount > 0) {
    const when = status.lastSync ? formatWhen(status.lastSync) : "";
    setStatus(`In the database${when ? " · " + when : ""} · ${state.syncCount} write${state.syncCount === 1 ? "" : "s"}`, "live");
  } else if (status.inSync) {
    setStatus("Listening. The file already matches the database.", "live");
  } else {
    setStatus(status.phase || "Listening. The next edit is written to the database.", "wait");
  }
}

function renderActivity(lines) {
  activity.replaceChildren();
  lines.forEach((line) => {
    const item = document.createElement("li");
    item.textContent = line;
    activity.append(item);
  });
}

function updateControls() {
  const hasPost = state.selectedSubId != null;
  listenToggle.disabled = !hasPost;
  listenToggle.textContent = state.listening ? "Stop listening" : "Start listening";
  listenToggle.classList.toggle("primary", !state.listening);
  saveButton.disabled = !state.listening;
  workspaceInput.disabled = state.listening;
  editor.readOnly = !state.listening;
}

function setStatus(text, kind) {
  statusEl.textContent = text;
  statusEl.classList.remove("live", "wait", "bad");
  if (kind) statusEl.classList.add(kind);
}

function showBanner(node, message) {
  node.hidden = !message;
  node.textContent = message || "";
}

function workspaceQuery() {
  return new URLSearchParams({ workspace: workspaceInput.value.trim() || state.workspace });
}

function formatWhen(value) {
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return "";
  return new Intl.DateTimeFormat(undefined, {
    hour: "numeric",
    minute: "2-digit",
    second: "2-digit",
    timeZoneName: "short"
  }).format(date);
}

function syncPlatformFields() {
  const platform = document.querySelector("#crosspost-platform").value;
  document.querySelectorAll(".creds").forEach((block) => {
    block.hidden = block.dataset.platform !== platform;
  });
}

async function submitNew(event) {
  event.preventDefault();
  const result = document.querySelector("#new-result");
  const button = event.submitter;
  button.disabled = true;
  result.textContent = "Creating…";
  try {
    const created = await api("/api/posts", {
      method: "POST",
      body: JSON.stringify({
        title: document.querySelector("#new-title").value,
        uri: document.querySelector("#new-uri").value,
        image: document.querySelector("#new-image").value,
        video: document.querySelector("#new-video").value,
        keywords: document.querySelector("#new-keywords").value,
        type: document.querySelector("#new-type").value,
        preview: document.querySelector("#new-preview").value,
        workspace: document.querySelector("#new-workspace").value,
        openInVsCode: document.querySelector("#new-vscode").checked,
        listen: document.querySelector("#new-listen").checked
      })
    });
    result.textContent = created.error
      ? `Created #${created.subId}, but listening did not start. ${created.error}`
      : `Created #${created.subId} at ${created.path}`;
    workspaceInput.value = document.querySelector("#new-workspace").value.trim() || state.workspace;
    state.selectedSubId = created.subId;
    await loadPosts();
    showView("write");
    if (created.listening) {
      beginPoll();
      editor.readOnly = false;
    }
    await loadEditorFromFile();
    await loadDatabase();
    if (created.listening) editor.focus();
  } catch (error) {
    result.textContent = error.message;
  } finally {
    button.disabled = false;
  }
}

async function submitMigrate(event) {
  event.preventDefault();
  await submitJson(event, "/api/migrate", {
    source: document.querySelector("#migrate-source").value,
    destination: document.querySelector("#migrate-destination").value
  }, "#migrate-result");
}

async function submitCrosspost(event) {
  event.preventDefault();
  await submitJson(event, "/api/crosspost", {
    platform: document.querySelector("#crosspost-platform").value,
    subId: Number(document.querySelector("#crosspost-subid").value),
    workspace: document.querySelector("#crosspost-workspace").value,
    mediumUserId: document.querySelector("#medium-user").value,
    mediumToken: document.querySelector("#medium-token").value,
    devToken: document.querySelector("#dev-token").value,
    publicationId: document.querySelector("#hashnode-publication").value,
    hashnodeToken: document.querySelector("#hashnode-token").value
  }, "#crosspost-result");
}

async function submitGenerate(event) {
  event.preventDefault();
  await submitJson(event, "/api/generate", {
    connectionString: document.querySelector("#generate-connection").value,
    routesPath: document.querySelector("#generate-routes").value,
    sitemapPath: document.querySelector("#generate-sitemap").value
  }, "#generate-result");
}

async function submitJson(event, path, payload, resultSelector) {
  const result = document.querySelector(resultSelector);
  const button = event.submitter;
  button.disabled = true;
  result.textContent = "Working…";
  try {
    const body = await api(path, { method: "POST", body: JSON.stringify(payload) });
    result.textContent = body.message || "Done.";
  } catch (error) {
    result.textContent = error.message;
  } finally {
    button.disabled = false;
  }
}
