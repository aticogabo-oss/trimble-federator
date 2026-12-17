const IS_LOCAL_HOST = window.location.hostname === "localhost" || window.location.hostname === "127.0.0.1";
const AGENT_URL = IS_LOCAL_HOST ? window.location.origin : "http://localhost:5179";

const state = {
  api: null,
  accessToken: null,
  project: null,
  agentReady: false,
  folders: [],
  files: [],
  tree: null,
  excluded: new Set(),
  expanded: new Set(),
  activeJobId: null,
  pollTimer: null,
  logCursor: 0
};

const els = {
  projectSubtitle: document.getElementById("projectSubtitle"),
  tcStatus: document.getElementById("tcStatus"),
  agentStatus: document.getElementById("agentStatus"),
  agentNotice: document.getElementById("agentNotice"),
  folderList: document.getElementById("folderList"),
  outputDir: document.getElementById("outputDir"),
  outputName: document.getElementById("outputName"),
  outputFormat: document.getElementById("outputFormat"),
  navisVersion: document.getElementById("navisVersion"),
  preferLightweight: document.getElementById("preferLightweight"),
  openAfter: document.getElementById("openAfter"),
  btnSelectAll: document.getElementById("btnSelectAll"),
  btnSelectNone: document.getElementById("btnSelectNone"),
  btnLoadFolders: document.getElementById("btnLoadFolders"),
  btnFederate: document.getElementById("btnFederate"),
  btnDownloadOnly: document.getElementById("btnDownloadOnly"),
  btnCancel: document.getElementById("btnCancel"),
  btnRetryAgent: document.getElementById("btnRetryAgent"),
  btnOpenLocal: document.getElementById("btnOpenLocal"),
  progressWrap: document.getElementById("progressWrap"),
  progressStage: document.getElementById("progressStage"),
  progressPct: document.getElementById("progressPct"),
  progressFill: document.getElementById("progressFill"),
  logBox: document.getElementById("logBox"),
  treeFilter: document.getElementById("treeFilter"),
  treeSummary: document.getElementById("treeSummary"),
  btnExpandAll: document.getElementById("btnExpandAll"),
  btnCollapseAll: document.getElementById("btnCollapseAll"),
  cadSolids: document.getElementById("cadSolids"),
  cadFlatshot: document.getElementById("cadFlatshot"),
  cadPlan2d: document.getElementById("cadPlan2d"),
  cadHidden: document.getElementById("cadHidden"),
  cadRealCoords: document.getElementById("cadRealCoords"),
  cadViews: document.getElementById("cadViews"),
  acadVersion: document.getElementById("acadVersion"),
  cadNotice: document.getElementById("cadNotice"),
  outputsBox: document.getElementById("outputsBox")
};

const LS_PREFIX = "tfed:";
function lsGet(key, fallback) {
  try {
    const raw = window.localStorage.getItem(LS_PREFIX + key);
    return raw == null ? fallback : JSON.parse(raw);
  } catch {
    return fallback;
  }
}
function lsSet(key, value) {
  try { window.localStorage.setItem(LS_PREFIX + key, JSON.stringify(value)); } catch { /* sin almacenamiento */ }
}

function log(msg) {
  const time = new Date().toLocaleTimeString();
  els.logBox.textContent += `\n[${time}] ${msg}`;
  els.logBox.scrollTop = els.logBox.scrollHeight;
}

function appendRawLogs(lines) {
  if (!lines || !lines.length) return;
  els.logBox.textContent += "\n" + lines.join("\n");
  els.logBox.scrollTop = els.logBox.scrollHeight;
}

function setBadge(el, kind, text) {
  el.className = `badge ${kind}`;
  el.textContent = text;
}

function setProgress(stage, pct) {
  els.progressWrap.style.display = "block";
  els.progressStage.textContent = stage;
  els.progressPct.textContent = `${pct}%`;
  els.progressFill.style.width = `${pct}%`;
}

function updateActionButtons() {
  const running = Boolean(state.activeJobId);
  const ready = Boolean(state.agentReady && state.accessToken && state.project && !running);
  els.btnFederate.disabled = !ready;
  els.btnDownloadOnly.disabled = !ready;
  els.btnCancel.disabled = !running;
}

async function checkAgent() {
  try {
    const res = await fetch(`${AGENT_URL}/api/health`, { method: "GET" });
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    const data = await res.json();

    state.agentReady = true;
    els.agentNotice.style.display = "none";
    setBadge(els.agentStatus, "ok", `Agente PC: Conectado (v${data.version})`);

    els.navisVersion.innerHTML = "";
    if (data.navisworksInstallations && data.navisworksInstallations.length > 0) {
      data.navisworksInstallations.forEach((inst) => {
        const opt = document.createElement("option");
        opt.value = inst.runnerPath;
        opt.textContent = inst.name;
        els.navisVersion.appendChild(opt);
      });
      log(`Navisworks detectado: ${data.navisworksInstallations.map((i) => i.name).join(", ")}`);
    } else {
      const opt = document.createElement("option");
      opt.value = "";
      opt.textContent = "No se encontró Navisworks instalado";
      els.navisVersion.appendChild(opt);
      log("Aviso: No se detectó Navisworks en C:\\Program Files\\Autodesk. Solo podrás descargar archivos.");
    }

    els.acadVersion.innerHTML = "";
    const acads = data.autocadInstallations || [];
    if (acads.length > 0) {
      acads.forEach((inst) => {
        const opt = document.createElement("option");
        opt.value = inst.consolePath;
        opt.textContent = inst.name;
        els.acadVersion.appendChild(opt);
      });
      log(`AutoCAD detectado: ${acads.map((i) => i.name).join(", ")}`);
    } else {
      const opt = document.createElement("option");
      opt.value = "";
      opt.textContent = "No se encontró AutoCAD (se entregan DXF)";
      els.acadVersion.appendChild(opt);
    }
    updateCadNotice();
  } catch (err) {
    state.agentReady = false;
    els.agentNotice.style.display = "block";
    setBadge(els.agentStatus, "err", "Agente PC: Desconectado");
    log("No se pudo conectar directamente con el Agente Local en http://localhost:5179.");
  }
  updateActionButtons();
}

async function connectTrimble() {
  try {
    const WS = window.TrimbleConnectWorkspace || window.WorkspaceAPI;
    if (!WS) {
      throw new Error("TrimbleConnectWorkspace no cargó. Abre esta pantalla dentro de Trimble Connect Web.");
    }

    state.api = await WS.connect(window.parent, (event, args) => {
      if (event === "extension.accessToken" && args?.data) {
        state.accessToken = args.data;
        setBadge(els.tcStatus, "ok", "Trimble: Token activo");
        log("Token de sesión recibido desde Trimble Connect.");
        updateActionButtons();
        loadFolders();
      } else if (event === "extension.command") {
        log(`Comando recibido: ${args?.data || "open_federator"}`);
      }
    }, 30000);

    try {
      await state.api.ui.setMenu({
        title: "Trimble Federation Gabotoxic",
        icon: "https://aticogabo-oss.github.io/trimble-federator/icon.svg",
        command: "open_federator"
      });
    } catch (menuErr) {
      log(`Aviso al registrar menú lateral: ${menuErr.message}`);
    }

    state.project = await state.api.project.getProject();
    els.projectSubtitle.textContent = `${state.project.name || "Proyecto"} (ID: ${state.project.id} | Región: ${state.project.location || "auto"})`;

    const safeName = (state.project.name || state.project.id || "Proyecto")
      .replace(/[<>:"/\\|?*]+/g, "_")
      .trim()
      .slice(0, 40);
    els.outputDir.value = `C:\\TrimbleFederado\\${safeName}`;
    els.outputName.value = `Federado_${safeName}`;

    log(`Conectado al proyecto: ${state.project.name} (${state.project.id}). Solicitando permiso de sesión...`);

    const tokenResult = await state.api.extension.requestPermission("accesstoken");
    if (tokenResult && tokenResult !== "pending" && tokenResult !== "denied") {
      state.accessToken = tokenResult;
      setBadge(els.tcStatus, "ok", "Trimble: Conectado");
      log("Permiso concedido. Listo para consultar carpetas.");
      updateActionButtons();
      await loadFolders();
    } else if (tokenResult === "pending") {
      setBadge(els.tcStatus, "warn", "Trimble: Acepta el permiso...");
      log("Acepta el cuadro de permiso en Trimble Connect para continuar.");
    } else {
      setBadge(els.tcStatus, "err", "Trimble: Permiso denegado");
      log("Permiso denegado en Trimble Connect.");
    }
  } catch (err) {
    setBadge(els.tcStatus, "err", "Trimble: Fuera de contexto");
    els.projectSubtitle.textContent = "Abre esta extensión dentro de Trimble Connect Web.";
    log(`Error conectando con WorkspaceAPI: ${err.message}`);
  }
}

async function loadFolders() {
  if (!state.agentReady || !state.accessToken || !state.project) {
    return;
  }

  els.btnLoadFolders.disabled = true;
  els.folderList.innerHTML = `<div class="tree-empty">Leyendo carpetas y archivos del proyecto...</div>`;
  log("Consultando carpetas y archivos del proyecto vía REST API...");

  try {
    const res = await fetch(`${AGENT_URL}/api/folders`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        accessToken: state.accessToken,
        projectId: state.project.id,
        region: state.project.location || ""
      })
    });

    const data = await res.json();
    if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);

    state.folders = data.folders || [];
    state.files = data.files || [];
    state.excluded = new Set(lsGet(`excluded:${state.project.id}`, []));
    state.expanded = new Set(lsGet(`expanded:${state.project.id}`, []));
    state.tree = buildTree(state.folders, state.files);
    renderTree();
    log(`Se encontraron ${state.folders.length} carpetas y ${state.files.length} archivos en el proyecto.`);
  } catch (err) {
    els.folderList.innerHTML = `<div class="tree-empty">No se pudieron leer las carpetas.</div>`;
    log(`Error cargando carpetas: ${err.message}`);
  } finally {
    els.btnLoadFolders.disabled = false;
  }
}

// ---------- Árbol de carpetas / archivos ----------

function buildTree(folders, files) {
  const byId = new Map();
  folders.forEach((f) => byId.set(f.id, { ...f, children: [], files: [] }));
  let root = folders.find((f) => !f.parentId);
  root = root ? byId.get(root.id) : { id: "__root", name: "Raíz del Proyecto", path: "/", children: [], files: [] };

  byId.forEach((node) => {
    if (node === root) return;
    const parent = byId.get(node.parentId) || root;
    parent.children.push(node);
  });
  files.forEach((file) => {
    const folder = byId.get(file.folderId) || root;
    folder.files.push(file);
  });

  const sortNodes = (node) => {
    node.children.sort((a, b) => a.name.localeCompare(b.name, "es", { numeric: true }));
    node.files.sort((a, b) => a.name.localeCompare(b.name, "es", { numeric: true }));
    node.children.forEach(sortNodes);
  };
  sortNodes(root);
  return root;
}

function allowedExtensionSet() {
  return new Set(getSelectedExtensions());
}

function fileIsVisible(file, extSet, filterText) {
  if (!extSet.has(file.extension)) return false;
  if (filterText && !file.name.toLowerCase().includes(filterText)) return false;
  return true;
}

function formatSize(bytes) {
  if (bytes == null) return "";
  if (bytes >= 1024 ** 3) return `${(bytes / 1024 ** 3).toFixed(1)} GB`;
  if (bytes >= 1024 ** 2) return `${(bytes / 1024 ** 2).toFixed(1)} MB`;
  if (bytes >= 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${bytes} B`;
}

function renderTree() {
  if (!state.tree) return;
  const extSet = allowedExtensionSet();
  const filterText = (els.treeFilter.value || "").trim().toLowerCase();

  // Cuenta archivos visibles por subárbol para no mostrar carpetas vacías
  const countVisible = (node) => {
    let n = node.files.filter((f) => fileIsVisible(f, extSet, filterText)).length;
    node.children.forEach((c) => { n += countVisible(c); });
    node._visible = n;
    return n;
  };
  countVisible(state.tree);

  const renderNode = (node, depth) => {
    if (node._visible === 0 && depth > 0) return "";
    const open = depth === 0 || filterText.length > 0 || state.expanded.has(node.id);
    const files = node.files.filter((f) => fileIsVisible(f, extSet, filterText));
    const childrenHtml = node.children.map((c) => renderNode(c, depth + 1)).join("");
    const filesHtml = files
      .map((f) => `
        <label class="tree-file" title="${escapeHtml(f.folderPath + "/" + f.name)}">
          <input type="checkbox" class="file-cb" value="${escapeHtml(f.id)}" ${state.excluded.has(f.id) ? "" : "checked"} />
          <span class="file-name">${escapeHtml(f.name)}</span>
          <span class="file-meta">${escapeHtml(f.extension)}${f.size != null ? " · " + formatSize(f.size) : ""}</span>
        </label>`)
      .join("");

    const label = depth === 0 ? "Raíz del proyecto" : node.name;
    return `
      <div class="tree-node${open ? " open" : ""}" data-folder="${escapeHtml(node.id)}">
        <div class="tree-row">
          <button type="button" class="twisty" data-toggle="${escapeHtml(node.id)}" aria-label="Abrir o cerrar carpeta">${open ? "▾" : "▸"}</button>
          <input type="checkbox" class="folder-cb" data-folder="${escapeHtml(node.id)}" />
          <span class="folder-name" data-toggle="${escapeHtml(node.id)}">${escapeHtml(label)}</span>
          <span class="folder-count" data-count="${escapeHtml(node.id)}"></span>
        </div>
        <div class="tree-children">${childrenHtml}${filesHtml}</div>
      </div>`;
  };

  if (state.tree._visible === 0) {
    els.folderList.innerHTML = `<div class="tree-empty">No hay archivos con los formatos o el filtro seleccionados.</div>`;
  } else {
    els.folderList.innerHTML = renderNode(state.tree, 0);
  }
  refreshTreeState();
}

function refreshTreeState() {
  // Estado de cada carpeta según sus archivos visibles (marcada / parcial / vacía)
  let totalChecked = 0;
  let total = 0;
  const walk = (nodeEl) => {
    const childrenEl = nodeEl.querySelector(":scope > .tree-children");
    let checked = 0;
    let count = 0;
    childrenEl.querySelectorAll(":scope > .tree-file .file-cb").forEach((cb) => {
      count += 1;
      if (cb.checked) checked += 1;
    });
    childrenEl.querySelectorAll(":scope > .tree-node").forEach((child) => {
      const r = walk(child);
      checked += r.checked;
      count += r.count;
    });
    const cb = nodeEl.querySelector(":scope > .tree-row .folder-cb");
    cb.checked = count > 0 && checked === count;
    cb.indeterminate = checked > 0 && checked < count;
    const countEl = nodeEl.querySelector(":scope > .tree-row .folder-count");
    countEl.textContent = `${checked}/${count}`;
    return { checked, count };
  };

  const rootEl = els.folderList.querySelector(":scope > .tree-node");
  if (rootEl) {
    const r = walk(rootEl);
    totalChecked = r.checked;
    total = r.count;
  }
  els.treeSummary.textContent = total > 0 ? `${totalChecked} de ${total} archivos marcados` : "";
}

function saveTreeSelection() {
  if (!state.project) return;
  lsSet(`excluded:${state.project.id}`, Array.from(state.excluded));
  lsSet(`expanded:${state.project.id}`, Array.from(state.expanded));
}

function setFileChecked(cb, checked) {
  cb.checked = checked;
  if (checked) state.excluded.delete(cb.value);
  else state.excluded.add(cb.value);
}

function onTreeClick(ev) {
  const toggle = ev.target.closest("[data-toggle]");
  if (!toggle) return;
  const id = toggle.getAttribute("data-toggle");
  const node = toggle.closest(".tree-node");
  const open = !node.classList.contains("open");
  node.classList.toggle("open", open);
  node.querySelector(":scope > .tree-row .twisty").textContent = open ? "▾" : "▸";
  if (open) state.expanded.add(id);
  else state.expanded.delete(id);
  saveTreeSelection();
}

function onTreeChange(ev) {
  const target = ev.target;
  if (target.classList.contains("folder-cb")) {
    const node = target.closest(".tree-node");
    node.querySelectorAll(".file-cb").forEach((cb) => setFileChecked(cb, target.checked));
  } else if (target.classList.contains("file-cb")) {
    setFileChecked(target, target.checked);
  } else {
    return;
  }
  refreshTreeState();
  saveTreeSelection();
}

function setAllVisible(checked) {
  els.folderList.querySelectorAll(".file-cb").forEach((cb) => setFileChecked(cb, checked));
  refreshTreeState();
  saveTreeSelection();
}

function setAllExpanded(open) {
  els.folderList.querySelectorAll(".tree-node").forEach((node) => {
    const id = node.getAttribute("data-folder");
    if (open) state.expanded.add(id);
    else state.expanded.delete(id);
  });
  saveTreeSelection();
  renderTree();
}

function escapeHtml(str) {
  return String(str).replace(/[&<>"']/g, (c) => ({
    "&": "&amp;",
    "<": "&lt;",
    ">": "&gt;",
    '"': "&quot;",
    "'": "&#39;"
  }[c]));
}

function getSelectedExtensions() {
  return Array.from(document.querySelectorAll("#extChips input:checked")).map((i) => i.value);
}

function getSelectedFileIds() {
  // Archivos marcados y visibles con los formatos elegidos (el filtro de texto no quita selección)
  if (!state.tree) return null;
  const extSet = allowedExtensionSet();
  return state.files
    .filter((f) => extSet.has(f.extension) && !state.excluded.has(f.id))
    .map((f) => f.id);
}

// ---------- Salidas AutoCAD ----------

function getCadOptions() {
  const views = Array.from(els.cadViews.querySelectorAll("input:checked")).map((i) => i.value);
  return {
    solids3d: els.cadSolids.checked,
    flatshot: els.cadFlatshot.checked,
    flatshotViews: views,
    plan2d: els.cadPlan2d.checked,
    includeHiddenLines: els.cadHidden.checked,
    keepRealCoordinates: els.cadRealCoords.checked,
    autocadConsolePath: els.acadVersion.value || null,
    reuseExtraction: true
  };
}

function saveCadOptions() {
  lsSet("cad", getCadOptions());
  updateCadNotice();
}

function restoreCadOptions() {
  const saved = lsGet("cad", null);
  if (!saved) return;
  els.cadSolids.checked = !!saved.solids3d;
  els.cadFlatshot.checked = !!saved.flatshot;
  els.cadPlan2d.checked = !!saved.plan2d;
  els.cadHidden.checked = !!saved.includeHiddenLines;
  els.cadRealCoords.checked = saved.keepRealCoordinates !== false;
  if (Array.isArray(saved.flatshotViews)) {
    els.cadViews.querySelectorAll("input").forEach((i) => { i.checked = saved.flatshotViews.includes(i.value); });
  }
}

function updateCadNotice() {
  const o = getCadOptions();
  const any = o.solids3d || o.flatshot || o.plan2d;
  els.cadViews.classList.toggle("disabled", !o.flatshot);
  els.btnFederate.textContent = any ? "Descargar, Federar y Generar DWG" : "Descargar Limpio y Federar en Navisworks";
  if (!any) {
    els.cadNotice.textContent = "";
    return;
  }
  const noAcad = !els.acadVersion.value;
  els.cadNotice.textContent = noAcad
    ? "No hay AutoCAD en esta PC: se entregarán archivos DXF (el 3D quedará como polyface hasta convertirlo en AutoCAD)."
    : "Navisworks lee los modelos y AutoCAD Core Console genera los DWG en segundo plano. La primera vez se compila el lector de Navisworks (1 a 2 minutos).";
}

async function startJob(federate) {
  const extensions = getSelectedExtensions();
  const fileIds = getSelectedFileIds();

  if (extensions.length === 0) {
    log("Selecciona al menos una extensión de archivo (.ifc, .rvt, .dwg, etc.).");
    return;
  }
  if (fileIds && fileIds.length === 0) {
    log("No hay archivos marcados en el árbol de carpetas.");
    return;
  }

  const cad = federate ? getCadOptions() : null;
  const wantsCad = cad && (cad.solids3d || cad.flatshot || cad.plan2d);
  if (wantsCad && cad.flatshot && cad.flatshotViews.length === 0) {
    log("Marca al menos una vista para el Flatshot.");
    return;
  }
  els.outputsBox.style.display = "none";
  els.outputsBox.innerHTML = "";

  try {
    state.logCursor = 0;
    setProgress("Iniciando proceso...", 2);

    const res = await fetch(`${AGENT_URL}/api/jobs/start`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({
        accessToken: state.accessToken,
        projectId: state.project.id,
        region: state.project.location || "",
        folderIds: null,
        fileIds,
        extensions,
        outputDirectory: els.outputDir.value.trim(),
        outputFileName: els.outputName.value.trim(),
        outputFormat: els.outputFormat.value,
        navisworksRunnerPath: els.navisVersion.value,
        federate,
        openAfter: els.openAfter.checked,
        preferLightweight: els.preferLightweight.checked,
        cad: wantsCad ? cad : null
      })
    });

    const data = await res.json();
    if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);

    state.activeJobId = data.jobId;
    updateActionButtons();
    pollJobStatus();
  } catch (err) {
    log(`Error iniciando proceso: ${err.message}`);
    updateActionButtons();
  }
}

async function pollJobStatus() {
  if (!state.activeJobId) return;

  try {
    const res = await fetch(`${AGENT_URL}/api/jobs/${state.activeJobId}?since=${state.logCursor}`);
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);

    if (data.logs && data.logs.length > 0) {
      appendRawLogs(data.logs);
      state.logCursor += data.logs.length;
    }

    setProgress(data.stage || "Procesando...", data.percent ?? 0);

    if (data.state === "running") {
      state.pollTimer = setTimeout(pollJobStatus, 1200);
      return;
    }

    state.activeJobId = null;
    updateActionButtons();

    if (data.state === "completed") {
      log(
        `Resumen final: ${data.downloadedCount} descargados, ${data.skippedCount} sin cambios, ${data.omittedDuplicatesCount} nativos duplicados omitidos, ${data.totalFiles} archivos procesados.`
      );
      if (data.federatedOutputPath) {
        log(`Modelo federado listo en: ${data.federatedOutputPath}`);
      }
      showOutputs(data.outputFiles || []);
    } else if (data.state === "cancelled") {
      log("Proceso cancelado por el usuario.");
    } else if (data.state === "failed") {
      log(`El proceso falló: ${data.error || "Error desconocido"}`);
    }
  } catch (err) {
    log(`Error consultando estado del proceso: ${err.message}`);
    state.activeJobId = null;
    updateActionButtons();
  }
}

function showOutputs(files) {
  if (!files.length) return;
  els.outputsBox.innerHTML = `<strong>Archivos generados</strong><ul>${files
    .map((f) => `<li><code>${escapeHtml(f)}</code></li>`)
    .join("")}</ul>`;
  els.outputsBox.style.display = "block";
}

async function cancelActiveJob() {
  if (!state.activeJobId) return;
  els.btnCancel.disabled = true;
  try {
    await fetch(`${AGENT_URL}/api/jobs/${state.activeJobId}/cancel`, { method: "POST" });
    log("Solicitud de cancelación enviada al Agente PC...");
  } catch (err) {
    log(`No se pudo cancelar: ${err.message}`);
  }
}

function openLocalConsole() {
  if (!state.accessToken || !state.project) {
    log("Espera a que Trimble Connect confirme tu sesión antes de abrir la consola local.");
    return;
  }
  const params = new URLSearchParams({
    projectId: state.project.id || "",
    projectName: state.project.name || "",
    region: state.project.location || "",
    token: state.accessToken
  });
  const targetUrl = `http://localhost:5179/#${params.toString()}`;
  window.open(targetUrl, "_blank", "noopener");
  log("Consola local abierta en una pestaña nueva (http://localhost:5179).");
}

async function initFromLocalHash() {
  const hash = window.location.hash.replace(/^#/, "");
  if (!hash) return false;

  const params = new URLSearchParams(hash);
  const token = params.get("token");
  const projectId = params.get("projectId");
  const projectName = params.get("projectName") || "Proyecto Trimble";
  const region = params.get("region") || "northAmerica";

  if (!token || !projectId) return false;

  window.history.replaceState(null, "", window.location.pathname);

  state.accessToken = token;
  state.project = { id: projectId, name: projectName, location: region };

  els.projectSubtitle.textContent = `${projectName} (ID: ${projectId} | Región: ${region})`;
  const safeName = projectName.replace(/[<>:"/\\|?*]+/g, "_").trim().slice(0, 40);
  els.outputDir.value = `C:\\TrimbleFederado\\${safeName}`;
  els.outputName.value = `Federado_${safeName}`;

  setBadge(els.tcStatus, "ok", "Trimble: Sesión recibida");
  log(`Sesión recibida desde Trimble Connect para: ${projectName} (${projectId}).`);
  updateActionButtons();
  await loadFolders();
  return true;
}

els.btnSelectAll.addEventListener("click", () => setAllVisible(true));
els.btnSelectNone.addEventListener("click", () => setAllVisible(false));
els.btnExpandAll.addEventListener("click", () => setAllExpanded(true));
els.btnCollapseAll.addEventListener("click", () => setAllExpanded(false));
els.folderList.addEventListener("click", onTreeClick);
els.folderList.addEventListener("change", onTreeChange);
els.treeFilter.addEventListener("input", () => renderTree());
document.querySelectorAll("#extChips input").forEach((i) => i.addEventListener("change", () => {
  lsSet("extensions", getSelectedExtensions());
  renderTree();
}));
[els.cadSolids, els.cadFlatshot, els.cadPlan2d, els.cadHidden, els.cadRealCoords, els.acadVersion].forEach((el) =>
  el.addEventListener("change", saveCadOptions));
els.cadViews.addEventListener("change", saveCadOptions);
els.btnRetryAgent.addEventListener("click", checkAgent);
els.btnOpenLocal.addEventListener("click", openLocalConsole);
els.btnLoadFolders.addEventListener("click", loadFolders);
els.btnFederate.addEventListener("click", () => startJob(true));
els.btnDownloadOnly.addEventListener("click", () => startJob(false));
els.btnCancel.addEventListener("click", cancelActiveJob);

(function restorePreferences() {
  const exts = lsGet("extensions", null);
  if (Array.isArray(exts)) {
    document.querySelectorAll("#extChips input").forEach((i) => { i.checked = exts.includes(i.value); });
  }
  restoreCadOptions();
  updateCadNotice();
})();

(async () => {
  if (IS_LOCAL_HOST) {
    await checkAgent();
    const loadedFromHash = await initFromLocalHash();
    if (!loadedFromHash) {
      setBadge(els.tcStatus, "warn", "Trimble: Abre desde Trimble Connect");
      els.projectSubtitle.textContent = "Abre 'Trimble Federation Gabotoxic' en Trimble Connect y pulsa 'Abrir Consola Local en mi PC'.";
    }
  } else {
    connectTrimble();
    checkAgent();
  }
})();
