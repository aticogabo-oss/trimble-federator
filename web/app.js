const IS_LOCAL_HOST = window.location.hostname === "localhost" || window.location.hostname === "127.0.0.1";
const AGENT_URL = IS_LOCAL_HOST ? window.location.origin : "http://localhost:5179";

const state = {
  api: null,
  accessToken: null,
  project: null,
  agentReady: false,
  folders: [],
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
  logBox: document.getElementById("logBox")
};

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
  log("Consultando estructura de carpetas del proyecto vía REST API...");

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
    renderFolders(state.folders);
    log(`Se encontraron ${state.folders.length} carpetas en el proyecto.`);
  } catch (err) {
    log(`Error cargando carpetas: ${err.message}`);
  } finally {
    els.btnLoadFolders.disabled = false;
  }
}

function renderFolders(folders) {
  if (!folders.length) {
    els.folderList.innerHTML = `<div style="color:#5b6877; padding:8px;">No se encontraron subcarpetas; se procesará la raíz del proyecto.</div>`;
    return;
  }

  els.folderList.innerHTML = folders
    .map(
      (f) => `
      <label class="folder-item">
        <input type="checkbox" class="folder-cb" value="${f.id}" checked />
        <span><strong>${escapeHtml(f.path)}</strong></span>
      </label>`
    )
    .join("");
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

function getSelectedFolderIds() {
  return Array.from(document.querySelectorAll(".folder-cb:checked")).map((i) => i.value);
}

async function startJob(federate) {
  const extensions = getSelectedExtensions();
  const folderIds = getSelectedFolderIds();

  if (extensions.length === 0) {
    log("Selecciona al menos una extensión de archivo (.ifc, .rvt, .dwg, etc.).");
    return;
  }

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
        folderIds,
        extensions,
        outputDirectory: els.outputDir.value.trim(),
        outputFileName: els.outputName.value.trim(),
        outputFormat: els.outputFormat.value,
        navisworksRunnerPath: els.navisVersion.value,
        federate,
        openAfter: els.openAfter.checked,
        preferLightweight: els.preferLightweight.checked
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

els.btnSelectAll.addEventListener("click", () => {
  document.querySelectorAll(".folder-cb").forEach((cb) => { cb.checked = true; });
});
els.btnSelectNone.addEventListener("click", () => {
  document.querySelectorAll(".folder-cb").forEach((cb) => { cb.checked = false; });
});
els.btnRetryAgent.addEventListener("click", checkAgent);
els.btnOpenLocal.addEventListener("click", openLocalConsole);
els.btnLoadFolders.addEventListener("click", loadFolders);
els.btnFederate.addEventListener("click", () => startJob(true));
els.btnDownloadOnly.addEventListener("click", () => startJob(false));
els.btnCancel.addEventListener("click", cancelActiveJob);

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
