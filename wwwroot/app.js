"use strict";

const typeLabel = { story: "Story", task: "Task", bug: "Bug" };
const typeMark = { story: "S", task: "T", bug: "B" };
const priorityMark = { highest: "⬆⬆", high: "⬆", medium: "–", low: "⬇", lowest: "⬇⬇" };
const chipStyles = [
  ["#e9f2ff", "#1d4f91"],
  ["#e7f6ef", "#216e4e"],
  ["#fff5e0", "#7a4d00"],
  ["#ffeceb", "#ae2e24"],
  ["#f3f0ff", "#5e4db2"]
];

const boardEl = document.getElementById("board");
const projectSelect = document.getElementById("project");
const projectEdit = document.getElementById("project-edit");
const searchInput = document.getElementById("search");
const filterType = document.getElementById("filter-type");
const filterPriority = document.getElementById("filter-priority");
const filterAssignee = document.getElementById("filter-assignee");
const clearButton = document.getElementById("clear-samples");
const drawer = document.getElementById("drawer");
const drawerKey = document.getElementById("drawer-key");
const drawerMeta = document.getElementById("drawer-meta");
const saveState = document.getElementById("save-state");
const commentsEl = document.getElementById("comments");
const commentForm = document.getElementById("comment-form");
const createButton = document.getElementById("drawer-create");
const deleteButton = document.getElementById("drawer-delete");
const fields = {
  title: document.getElementById("f-title"),
  description: document.getElementById("f-desc"),
  type: document.getElementById("f-type"),
  priority: document.getElementById("f-priority"),
  column: document.getElementById("f-column"),
  assignee: document.getElementById("f-assignee"),
  points: document.getElementById("f-points"),
  labels: document.getElementById("f-labels"),
  comment: document.getElementById("f-comment")
};

const projectDialog = document.getElementById("project-dialog");
const projectForm = document.getElementById("project-form");
const projectHeading = document.getElementById("project-heading");
const projectName = document.getElementById("project-name");
const projectKey = document.getElementById("project-key");
const projectSave = document.getElementById("project-save");

let board = null;
let projectById = new Map();
let issueById = new Map();
let haystack = new Map();
let mode = null;
let openId = null;
let mute = false;
let saveTimer = 0;
let preferredProject = null;
let reopenQuick = null;
let keyTouched = false;
let drag = null;
let tail = Promise.resolve();

function enqueue(work) {
  const run = tail.then(work, work);
  tail = run.then(() => undefined, () => undefined);
  return run;
}

async function send(method, url, body) {
  let response;
  try {
    response = await fetch(url, {
      method,
      cache: "no-store",
      headers: body ? { "Content-Type": "application/json" } : undefined,
      body: body ? JSON.stringify(body) : undefined
    });
  } catch {
    throw new Error("The board server is not responding.");
  }

  const text = await response.text();
  let data = null;
  if (text) {
    try { data = JSON.parse(text); } catch { data = null; }
  }
  if (!response.ok) throw new Error((data && data.error) || "Request failed.");
  if (!data) throw new Error("The server returned an empty response.");
  return data;
}

function toast(message) {
  const node = document.getElementById("toast");
  node.textContent = message;
  node.classList.add("show");
  clearTimeout(toast.timer);
  toast.timer = setTimeout(() => node.classList.remove("show"), 2800);
}

function el(tag, className, text) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text != null) node.textContent = text;
  return node;
}

function option(value, text) {
  const node = document.createElement("option");
  node.value = value;
  node.textContent = text;
  return node;
}

function hash(value) {
  let total = 0;
  for (let index = 0; index < value.length; index++) total = (total * 31 + value.charCodeAt(index)) >>> 0;
  return total;
}

function issueKey(issue) {
  const project = projectById.get(issue.projectId);
  return (project ? project.key : "ISSUE") + "-" + issue.number;
}

function ago(ms) {
  const seconds = Math.max(0, Date.now() - ms) / 1000;
  if (seconds < 45) return "just now";
  const minutes = seconds / 60;
  if (minutes < 60) return Math.floor(minutes) + "m ago";
  const hours = minutes / 60;
  if (hours < 24) return Math.floor(hours) + "h ago";
  const days = hours / 24;
  if (days < 14) return Math.floor(days) + "d ago";
  return new Date(ms).toLocaleDateString();
}

function reindex() {
  projectById = new Map(board.projects.map(project => [project.id, project]));
  issueById = new Map(board.issues.map(issue => [issue.id, issue]));
  haystack = new Map();
  for (const issue of board.issues) {
    haystack.set(issue.id, [
      issueKey(issue),
      issue.title,
      issue.description,
      issue.assignee,
      issue.type,
      issue.priority,
      ...(issue.labels || [])
    ].join("\n").toLowerCase());
  }
}

function selectedProject() {
  return projectSelect.value || "all";
}

function defaultProjectId() {
  const selected = selectedProject();
  if (selected !== "all" && projectById.has(selected)) return selected;
  return board.projects[0] ? board.projects[0].id : null;
}

function defaultColumnId() {
  const preferred = board.columns.find(column => column.name === "To Do");
  return (preferred || board.columns[0]).id;
}

function renderAll() {
  reindex();
  renderChrome();
  renderBoard();
}

function renderChrome() {
  const projects = [option("all", "All projects")].concat(board.projects.map(project => option(project.id, project.name)));
  const desiredProject = preferredProject || projectSelect.value || sessionProject() || "all";
  projectSelect.replaceChildren(...projects);
  projectSelect.value = projects.some(item => item.value === desiredProject) ? desiredProject : "all";
  preferredProject = null;

  const names = [...new Set(board.issues.map(issue => issue.assignee).filter(Boolean))].sort((a, b) => a.localeCompare(b));
  const desiredAssignee = filterAssignee.value;
  const assigneeOptions = [option("", "All assignees"), option("__none", "Unassigned")].concat(names.map(name => option(name, name)));
  filterAssignee.replaceChildren(...assigneeOptions);
  filterAssignee.value = assigneeOptions.some(item => item.value === desiredAssignee) ? desiredAssignee : "";

  const list = document.getElementById("assignees");
  list.replaceChildren(...names.map(name => option(name, name)));
  try { sessionStorage.setItem("bf-project", projectSelect.value); } catch { /* private mode */ }
}

function sessionProject() {
  try { return sessionStorage.getItem("bf-project"); } catch { return null; }
}

function renderBoard() {
  const fragment = document.createDocumentFragment();
  let quickInput = null;
  for (const column of board.columns) {
    const built = renderColumn(column);
    fragment.append(built.section);
    if (built.input) quickInput = built.input;
  }
  fragment.append(renderAddColumn());
  boardEl.replaceChildren(fragment);
  if (quickInput) {
    quickInput.parentElement.classList.add("is-open");
    quickInput.focus();
  }
  reopenQuick = null;
  applyFilter();
}

function renderColumn(column) {
  const section = el("section", "column");
  section.dataset.id = column.id;

  const head = el("header", "col-head");
  head.draggable = true;
  head.title = "Drag to reorder. Double-click the name to rename.";
  const name = el("h2", "col-name", column.name);
  name.dataset.id = column.id;
  const count = el("span", "count", "0");
  const remove = el("button", "icon", "×");
  remove.type = "button";
  remove.setAttribute("aria-label", "Delete " + column.name);
  remove.addEventListener("click", () => deleteColumn(column.id));
  head.append(name, count, remove);

  const cards = el("div", "cards");
  const hint = el("p", "hint", "Nothing in this column");
  cards.append(hint);
  const issues = board.issues
    .filter(issue => issue.columnId === column.id)
    .sort((a, b) => a.order - b.order || a.number - b.number);
  for (const issue of issues) cards.append(renderCard(issue));

  const form = el("form", "quick");
  const button = el("button", "quick-btn", "+ Create");
  button.type = "button";
  const input = el("input", "quick-input");
  input.type = "text";
  input.maxLength = 180;
  input.placeholder = "What needs doing?";
  input.setAttribute("aria-label", "New issue in " + column.name);
  button.addEventListener("click", () => {
    form.classList.add("is-open");
    input.focus();
  });
  input.addEventListener("keydown", event => {
    if (event.key === "Escape") {
      event.stopPropagation();
      form.classList.remove("is-open");
      input.value = "";
    } else if (event.key === "Enter") {
      event.preventDefault();
      const title = input.value.trim();
      if (!title) return;
      submitQuick(column.id, title);
    }
  });
  form.addEventListener("submit", event => event.preventDefault());
  form.append(button, input);
  section.append(head, cards, form);
  return { section, input: reopenQuick === column.id ? input : null };
}

function renderCard(issue) {
  const card = el("article", "card");
  card.dataset.id = issue.id;
  card.dataset.project = issue.projectId;
  card.dataset.type = issue.type;
  card.dataset.priority = issue.priority;
  card.dataset.assignee = issue.assignee || "";
  card.draggable = true;
  card.tabIndex = 0;
  card.setAttribute("role", "button");
  card.setAttribute("aria-label", issueKey(issue) + " " + issue.title);

  card.append(el("h3", null, issue.title));
  const labels = issue.labels || [];
  if (labels.length) {
    const row = el("div", "labels");
    labels.slice(0, 3).forEach(label => {
      const chip = el("span", "chip", label);
      const colors = chipStyles[hash(label) % chipStyles.length];
      chip.style.background = colors[0];
      chip.style.color = colors[1];
      row.append(chip);
    });
    if (labels.length > 3) row.append(el("span", "chip", "+" + (labels.length - 3)));
    card.append(row);
  }

  const meta = el("div", "meta");
  const kind = el("span", "type type-" + (typeLabel[issue.type] ? issue.type : "task"), typeMark[issue.type] || "T");
  kind.title = typeLabel[issue.type] || "Task";
  meta.append(kind, el("span", "key", issueKey(issue)), el("span", "grow"));
  const priority = el("span", "pri pri-" + issue.priority, priorityMark[issue.priority] || "–");
  priority.title = issue.priority;
  meta.append(priority);
  if (issue.points) {
    const points = el("span", "points", String(issue.points));
    points.title = issue.points + (issue.points === 1 ? " point" : " points");
    meta.append(points);
  }
  if (issue.assignee) {
    const avatar = el("span", "avatar", initials(issue.assignee));
    avatar.title = issue.assignee;
    avatar.style.background = "hsl(" + (hash(issue.assignee) % 360) + " 42% 38%)";
    meta.append(avatar);
  }
  card.append(meta);
  return card;
}

function initials(name) {
  const parts = name.trim().split(/\s+/);
  return ((parts[0][0] || "") + (parts[1] ? parts[1][0] : "")).toUpperCase();
}

function renderAddColumn() {
  const wrap = el("div", "add-wrap");
  const button = el("button", "add-col", "+ Add column");
  button.type = "button";
  const input = el("input", "add-input");
  input.type = "text";
  input.maxLength = 40;
  input.placeholder = "Column name";
  input.setAttribute("aria-label", "New column name");
  button.addEventListener("click", () => {
    wrap.classList.add("is-open");
    input.focus();
  });
  input.addEventListener("keydown", event => {
    if (event.key === "Escape") {
      event.stopPropagation();
      wrap.classList.remove("is-open");
      input.value = "";
    } else if (event.key === "Enter") {
      event.preventDefault();
      const name = input.value.trim();
      if (!name) return;
      enqueue(async () => {
        try {
          board = await send("POST", "/api/columns", { name });
          renderAll();
        } catch (error) {
          toast(error.message);
        }
      });
    }
  });
  wrap.append(button, input);
  return wrap;
}

function applyFilter() {
  const query = searchInput.value.trim().toLowerCase();
  const type = filterType.value;
  const priority = filterPriority.value;
  const assignee = filterAssignee.value;
  const project = selectedProject();
  for (const card of boardEl.querySelectorAll(".card")) {
    const hide =
      (project !== "all" && card.dataset.project !== project) ||
      (type && card.dataset.type !== type) ||
      (priority && card.dataset.priority !== priority) ||
      (assignee === "__none" && card.dataset.assignee !== "") ||
      (assignee && assignee !== "__none" && card.dataset.assignee !== assignee) ||
      (query && !(haystack.get(card.dataset.id) || "").includes(query));
    card.classList.toggle("is-hidden", hide);
  }

  for (const column of boardEl.querySelectorAll(".column")) {
    const cards = [...column.querySelectorAll(".card")];
    const shown = cards.filter(card => !card.classList.contains("is-hidden")).length;
    const count = column.querySelector(".count");
    count.textContent = String(shown);
    count.title = shown === cards.length ? shown + " issues" : shown + " of " + cards.length + " shown";
    const hint = column.querySelector(".hint");
    if (cards.length === 0) hint.textContent = "Nothing in this column";
    else if (shown === 0) hint.textContent = "Nothing matches";
    hint.hidden = shown !== 0;
  }

  clearButton.hidden = !board.issues.some(issue => (issue.labels || []).includes("sample"));
  projectEdit.disabled = project === "all";
  const current = project === "all" ? null : projectById.get(project);
  document.title = current ? "BoardFocus · " + current.name : "BoardFocus";
}

function submitQuick(columnId, title) {
  const projectId = defaultProjectId();
  if (!projectId) {
    openProjectDialog(null);
    return;
  }
  reopenQuick = columnId;
  enqueue(async () => {
    try {
      board = await send("POST", "/api/issues", {
        projectId,
        columnId,
        title,
        type: "task",
        priority: "medium"
      });
      renderAll();
    } catch (error) {
      reopenQuick = null;
      toast(error.message);
      renderAll();
    }
  });
}

function deleteColumn(id) {
  const column = board.columns.find(item => item.id === id);
  if (!column) return;
  const count = board.issues.filter(issue => issue.columnId === id).length;
  if (count) {
    toast("Move the issues out of this column first.");
    return;
  }
  if (board.columns.length === 1) {
    toast("The board needs at least one column.");
    return;
  }
  if (!confirm('Delete column "' + column.name + '"?')) return;
  enqueue(async () => {
    try {
      board = await send("DELETE", "/api/columns/" + id);
      renderAll();
      syncColumnSelect();
    } catch (error) {
      toast(error.message);
    }
  });
}

function startRename(nameEl) {
  const column = board.columns.find(item => item.id === nameEl.dataset.id);
  if (!column) return;
  const head = nameEl.closest(".col-head");
  const input = el("input", "rename");
  input.value = column.name;
  input.maxLength = 40;
  input.setAttribute("aria-label", "Column name");
  head.draggable = false;
  nameEl.replaceWith(input);
  input.focus();
  input.select();
  let done = false;
  const commit = save => {
    if (done) return;
    done = true;
    const next = input.value.trim();
    if (!save || !next || next === column.name) {
      renderBoard();
      return;
    }
    enqueue(async () => {
      try {
        board = await send("PUT", "/api/columns/" + column.id, { name: next });
      } catch (error) {
        toast(error.message);
      }
      renderAll();
      syncColumnSelect();
    });
  };
  input.addEventListener("keydown", event => {
    if (event.key === "Enter") {
      event.preventDefault();
      commit(true);
    } else if (event.key === "Escape") {
      event.stopPropagation();
      commit(false);
    }
  });
  input.addEventListener("blur", () => commit(true));
}

function cardAfter(list, y) {
  const cards = [...list.querySelectorAll(".card:not(.dragging)")].filter(card => !card.classList.contains("is-hidden"));
  return cards.reduce((closest, card) => {
    const box = card.getBoundingClientRect();
    const offset = y - box.top - box.height / 2;
    if (offset < 0 && offset > closest.offset) return { offset, element: card };
    return closest;
  }, { offset: Number.NEGATIVE_INFINITY }).element;
}

function nextCardId(node) {
  let sibling = node.nextElementSibling;
  while (sibling && !sibling.classList.contains("card")) sibling = sibling.nextElementSibling;
  return sibling ? sibling.dataset.id : null;
}

function onDragStart(event) {
  if (event.target.closest("button, input, textarea")) {
    event.preventDefault();
    return;
  }
  const card = event.target.closest(".card");
  if (card) {
    drag = { kind: "card", id: card.dataset.id, el: card, dropped: false };
    card.classList.add("dragging");
    event.dataTransfer.effectAllowed = "move";
    event.dataTransfer.setData("text/plain", card.dataset.id);
    return;
  }
  const head = event.target.closest(".col-head");
  if (!head) return;
  const column = head.closest(".column");
  drag = { kind: "column", id: column.dataset.id, el: column, dropped: false };
  column.classList.add("dragging");
  event.dataTransfer.effectAllowed = "move";
  event.dataTransfer.setData("text/plain", column.dataset.id);
}

function onDragOver(event) {
  if (!drag) return;
  event.preventDefault();
  event.dataTransfer.dropEffect = "move";
  if (drag.kind === "card") {
    const column = event.target.closest(".column");
    if (!column) return;
    const list = column.querySelector(".cards");
    const after = cardAfter(list, event.clientY);
    if (after) list.insertBefore(drag.el, after);
    else list.appendChild(drag.el);
    return;
  }
  const column = event.target.closest(".column");
  if (column && column !== drag.el) {
    const bounds = column.getBoundingClientRect();
    boardEl.insertBefore(drag.el, event.clientX < bounds.left + bounds.width / 2 ? column : column.nextSibling);
    return;
  }
  if (event.target.closest(".add-wrap")) boardEl.insertBefore(drag.el, event.target.closest(".add-wrap"));
}

function onDrop(event) {
  if (!drag) return;
  event.preventDefault();
  const current = drag;
  current.dropped = true;
  if (current.kind === "card") {
    const columnId = current.el.closest(".column")?.dataset.id;
    const beforeId = nextCardId(current.el);
    enqueue(() => finishMove(current.id, columnId, beforeId));
  } else {
    const ids = [...boardEl.querySelectorAll(":scope > .column")].map(column => column.dataset.id);
    enqueue(() => finishOrder(ids));
  }
}

function onDragEnd() {
  if (!drag) return;
  const current = drag;
  drag = null;
  current.el.classList.remove("dragging");
  if (!current.dropped) renderBoard();
}

async function finishMove(id, columnId, beforeId) {
  try {
    board = await send("POST", "/api/issues/" + id + "/move", { columnId, beforeId });
    renderAll();
    syncColumnSelect();
  } catch (error) {
    toast(error.message);
    await reloadSafe();
  }
}

async function finishOrder(ids) {
  try {
    board = await send("POST", "/api/columns/order", { ids });
    renderAll();
  } catch (error) {
    toast(error.message);
    await reloadSafe();
  }
}

function setDrawer(open) {
  drawer.classList.toggle("open", open);
  drawer.inert = !open;
}

function payloadFromDrawer() {
  const title = fields.title.value.trim();
  if (!title) return { error: "A title is required." };
  const rawPoints = fields.points.value.trim();
  let points = null;
  if (rawPoints) {
    points = Number(rawPoints);
    if (!Number.isInteger(points) || points < 1 || points > 100) {
      return { error: "Points are a whole number from 1 to 100." };
    }
  }
  const labels = fields.labels.value.split(",").map(label => label.trim()).filter(Boolean);
  if (labels.length > 8) return { error: "An issue can have at most 8 labels." };
  if (labels.some(label => !/^[A-Za-z0-9][A-Za-z0-9-]{0,23}$/.test(label))) {
    return { error: "Labels are 1 to 24 letters, numbers, or hyphens." };
  }
  return {
    value: {
      title,
      description: fields.description.value,
      type: fields.type.value,
      priority: fields.priority.value,
      assignee: fields.assignee.value.trim(),
      labels,
      points
    }
  };
}

function syncColumnSelect() {
  if (!board) return;
  const current = fields.column.value;
  fields.column.replaceChildren(...board.columns.map(column => option(column.id, column.name)));
  if (board.columns.some(column => column.id === current)) fields.column.value = current;
}

function fillDrawer(issue) {
  mute = true;
  mode = "edit";
  openId = issue.id;
  fields.title.value = issue.title;
  fields.description.value = issue.description || "";
  fields.type.value = issue.type;
  fields.priority.value = issue.priority;
  fields.assignee.value = issue.assignee || "";
  fields.points.value = issue.points ?? "";
  fields.labels.value = (issue.labels || []).join(", ");
  syncColumnSelect();
  fields.column.value = issue.columnId;
  drawerKey.textContent = issueKey(issue);
  drawerMeta.textContent = "Created " + ago(issue.createdUtc) + " · Updated " + ago(issue.updatedUtc);
  saveState.textContent = "Saved";
  commentForm.hidden = false;
  deleteButton.hidden = false;
  createButton.hidden = true;
  renderComments();
  mute = false;
}

function openIssue(id) {
  const issue = issueById.get(id);
  if (!issue) return;
  fillDrawer(issue);
  setDrawer(true);
  const key = issueKey(issue);
  if (decodeURIComponent(location.hash.slice(1)) !== key) {
    history.replaceState(null, "", "#" + encodeURIComponent(key));
  }
}

function openDraft() {
  const projectId = defaultProjectId();
  if (!projectId) {
    openProjectDialog(null);
    return;
  }
  mute = true;
  mode = "draft";
  openId = null;
  fields.title.value = "";
  fields.description.value = "";
  fields.type.value = "task";
  fields.priority.value = "medium";
  fields.assignee.value = "";
  fields.points.value = "";
  fields.labels.value = "";
  syncColumnSelect();
  fields.column.value = defaultColumnId();
  drawerKey.textContent = "New issue";
  drawerMeta.textContent = "";
  saveState.textContent = "";
  commentsEl.replaceChildren();
  commentForm.hidden = true;
  deleteButton.hidden = true;
  createButton.hidden = false;
  setDrawer(true);
  mute = false;
  fields.title.focus();
  if (location.hash) history.replaceState(null, "", location.pathname);
}

function closeDrawer(skipSave) {
  clearTimeout(saveTimer);
  const id = openId;
  const editing = mode === "edit";
  const parsed = editing ? payloadFromDrawer() : null;
  mode = null;
  openId = null;
  setDrawer(false);
  if (location.hash) history.replaceState(null, "", location.pathname);
  if (skipSave || !editing || !id || !parsed) return;
  if (parsed.error) {
    toast(parsed.error);
    return;
  }
  enqueue(async () => {
    try {
      board = await send("PUT", "/api/issues/" + id, parsed.value);
      renderAll();
    } catch (error) {
      toast(error.message);
    }
  });
}

function scheduleSave() {
  if (mute || mode !== "edit" || !openId) return;
  saveState.textContent = "Saving…";
  clearTimeout(saveTimer);
  saveTimer = setTimeout(() => {
    const id = openId;
    if (mode !== "edit" || openId !== id) return;
    const parsed = payloadFromDrawer();
    if (parsed.error) {
      saveState.textContent = parsed.error;
      return;
    }
    enqueue(async () => {
      try {
        board = await send("PUT", "/api/issues/" + id, parsed.value);
        renderAll();
        if (mode === "edit" && openId === id) saveState.textContent = "Saved";
      } catch (error) {
        if (mode === "edit" && openId === id) saveState.textContent = error.message;
        else toast(error.message);
      }
    });
  }, 300);
}

function renderComments() {
  const issue = openId ? issueById.get(openId) : null;
  commentsEl.replaceChildren();
  if (!issue) return;
  commentsEl.append(el("h3", null, "Comments"));
  if (!issue.comments || issue.comments.length === 0) {
    commentsEl.append(el("p", "muted", "No comments yet."));
    return;
  }
  for (const comment of issue.comments) {
    const block = el("article", "comment");
    const meta = el("div", "comment-meta");
    meta.append(el("span", null, ago(comment.createdUtc)));
    const remove = el("button", null, "Delete");
    remove.type = "button";
    remove.addEventListener("click", () => deleteComment(issue.id, comment.id));
    meta.append(remove);
    block.append(meta, el("p", null, comment.text));
    commentsEl.append(block);
  }
}

function deleteComment(issueId, commentId) {
  enqueue(async () => {
    try {
      board = await send("DELETE", "/api/issues/" + issueId + "/comments/" + commentId);
      reindex();
      renderBoard();
      if (openId === issueId) {
        const issue = issueById.get(issueId);
        if (issue) drawerMeta.textContent = "Created " + ago(issue.createdUtc) + " · Updated " + ago(issue.updatedUtc);
        renderComments();
      }
    } catch (error) {
      toast(error.message);
    }
  });
}

async function reloadSafe() {
  try {
    board = await send("GET", "/api/board");
    renderAll();
    if (openId && !issueById.get(openId)) closeDrawer(true);
  } catch (error) {
    toast(error.message);
  }
}

function suggestKey(name) {
  const letters = name.toUpperCase().replace(/[^A-Z]/g, "");
  return letters.slice(0, 5);
}

function openProjectDialog(project) {
  projectDialog.dataset.id = project ? project.id : "";
  projectHeading.textContent = project ? "Edit project" : "New project";
  projectSave.textContent = project ? "Save project" : "Create project";
  projectName.value = project ? project.name : "";
  projectKey.value = project ? project.key : "";
  keyTouched = !!project;
  projectDialog.showModal();
  projectName.focus();
}

function bind() {
  document.getElementById("create").addEventListener("click", openDraft);
  document.getElementById("project-new").addEventListener("click", () => openProjectDialog(null));
  projectEdit.addEventListener("click", () => {
    const project = projectById.get(projectSelect.value);
    if (!project) {
      toast("Choose a single project to edit.");
      return;
    }
    openProjectDialog(project);
  });
  document.getElementById("project-cancel").addEventListener("click", () => projectDialog.close());
  projectName.addEventListener("input", () => {
    if (!keyTouched) projectKey.value = suggestKey(projectName.value);
  });
  projectKey.addEventListener("input", () => { keyTouched = true; });
  projectForm.addEventListener("submit", event => {
    event.preventDefault();
    const id = projectDialog.dataset.id;
    const body = { name: projectName.value.trim(), key: projectKey.value.trim() };
    const known = new Set(board.projects.map(project => project.id));
    enqueue(async () => {
      try {
        board = await send(id ? "PUT" : "POST", id ? "/api/projects/" + id : "/api/projects", body);
        projectDialog.close();
        if (!id) {
          const created = board.projects.find(project => !known.has(project.id));
          if (created) preferredProject = created.id;
        }
        renderAll();
      } catch (error) {
        toast(error.message);
      }
    });
  });

  projectSelect.addEventListener("change", () => {
    try { sessionStorage.setItem("bf-project", projectSelect.value); } catch { /* private mode */ }
    applyFilter();
  });
  searchInput.addEventListener("input", applyFilter);
  filterType.addEventListener("change", applyFilter);
  filterPriority.addEventListener("change", applyFilter);
  filterAssignee.addEventListener("change", applyFilter);
  clearButton.addEventListener("click", () => {
    const ids = board.issues.filter(issue => (issue.labels || []).includes("sample")).map(issue => issue.id);
    if (ids.length === 0) return;
    if (!confirm("Delete " + ids.length + " sample issues?")) return;
    if (openId && ids.includes(openId)) closeDrawer(true);
    enqueue(async () => {
      try {
        for (const id of ids) board = await send("DELETE", "/api/issues/" + id);
        renderAll();
      } catch (error) {
        toast(error.message);
        await reloadSafe();
      }
    });
  });

  boardEl.addEventListener("click", event => {
    if (event.target.closest("button, input, textarea")) return;
    const card = event.target.closest(".card");
    if (card) openIssue(card.dataset.id);
  });
  boardEl.addEventListener("dblclick", event => {
    const name = event.target.closest(".col-name");
    if (name) startRename(name);
  });
  boardEl.addEventListener("keydown", event => {
    if (event.key !== "Enter" && event.key !== " ") return;
    const card = event.target.closest(".card");
    if (!card) return;
    event.preventDefault();
    openIssue(card.dataset.id);
  });
  boardEl.addEventListener("dragstart", onDragStart);
  boardEl.addEventListener("dragover", onDragOver);
  boardEl.addEventListener("drop", onDrop);
  boardEl.addEventListener("dragend", onDragEnd);

  for (const field of [fields.title, fields.description, fields.assignee, fields.labels, fields.points]) {
    field.addEventListener("input", scheduleSave);
  }
  for (const field of [fields.type, fields.priority]) field.addEventListener("change", scheduleSave);
  fields.column.addEventListener("change", () => {
    if (mute || mode !== "edit" || !openId) return;
    const id = openId;
    const columnId = fields.column.value;
    clearTimeout(saveTimer);
    const parsed = payloadFromDrawer();
    enqueue(async () => {
      try {
        if (!parsed.error) board = await send("PUT", "/api/issues/" + id, parsed.value);
        board = await send("POST", "/api/issues/" + id + "/move", { columnId, beforeId: null });
        renderAll();
        if (mode === "edit" && openId === id) saveState.textContent = "Saved";
      } catch (error) {
        toast(error.message);
        await reloadSafe();
        const issue = issueById.get(id);
        if (issue && mode === "edit" && openId === id) fillDrawer(issue);
      }
    });
  });

  document.getElementById("drawer-close").addEventListener("click", () => closeDrawer(false));
  createButton.addEventListener("click", () => {
    const parsed = payloadFromDrawer();
    if (parsed.error) {
      saveState.textContent = parsed.error;
      return;
    }
    const projectId = defaultProjectId();
    const columnId = fields.column.value;
    createButton.disabled = true;
    const known = new Set(board.issues.map(issue => issue.id));
    enqueue(async () => {
      try {
        board = await send("POST", "/api/issues", { ...parsed.value, projectId, columnId });
        const created = board.issues.find(issue => !known.has(issue.id));
        renderAll();
        if (created) openIssue(created.id);
      } catch (error) {
        saveState.textContent = error.message;
      } finally {
        createButton.disabled = false;
      }
    });
  });
  deleteButton.addEventListener("click", () => {
    const issue = openId ? issueById.get(openId) : null;
    if (!issue) return;
    if (!confirm("Delete " + issueKey(issue) + "?")) return;
    const id = issue.id;
    closeDrawer(true);
    enqueue(async () => {
      try {
        board = await send("DELETE", "/api/issues/" + id);
        renderAll();
      } catch (error) {
        toast(error.message);
        await reloadSafe();
      }
    });
  });
  commentForm.addEventListener("submit", event => {
    event.preventDefault();
    const text = fields.comment.value.trim();
    if (!text || !openId) return;
    const id = openId;
    fields.comment.disabled = true;
    enqueue(async () => {
      try {
        board = await send("POST", "/api/issues/" + id + "/comments", { text });
        fields.comment.value = "";
        reindex();
        renderBoard();
        if (openId === id) {
          const issue = issueById.get(id);
          if (issue) drawerMeta.textContent = "Created " + ago(issue.createdUtc) + " · Updated " + ago(issue.updatedUtc);
          renderComments();
        }
      } catch (error) {
        toast(error.message);
      } finally {
        fields.comment.disabled = false;
      }
    });
  });

  document.addEventListener("keydown", event => {
    const typing = event.target.closest("input, textarea, select");
    if (event.key === "Escape") {
      if (projectDialog.open) {
        projectDialog.close();
        return;
      }
      if (drawer.classList.contains("open")) closeDrawer(false);
      return;
    }
    if (typing || event.metaKey || event.ctrlKey || event.altKey) return;
    if (event.key === "c") {
      event.preventDefault();
      if (mode === "edit") closeDrawer(false);
      openDraft();
    } else if (event.key === "/") {
      event.preventDefault();
      searchInput.focus();
      searchInput.select();
    }
  });
}

async function main() {
  bind();
  try {
    board = await send("GET", "/api/board");
  } catch (error) {
    document.getElementById("loading").textContent = "Could not load the board. " + error.message;
    return;
  }
  const saved = sessionProject();
  if (saved) preferredProject = saved;
  renderAll();
  const hashKey = decodeURIComponent(location.hash.slice(1));
  const found = hashKey ? board.issues.find(issue => issueKey(issue) === hashKey) : null;
  if (found) openIssue(found.id);
}

main();
