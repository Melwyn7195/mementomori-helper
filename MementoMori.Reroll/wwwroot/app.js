const $ = (id) => document.getElementById(id);

let metadataLoaded = false;
let latestStatus = null;
let bannerFromStatus = false;

function showError(msg, fromStatus = false) {
  bannerFromStatus = Boolean(msg) && fromStatus;
  const el = $("errorBanner");
  if (!msg) {
    el.classList.add("hidden");
    el.textContent = "";
  } else {
    el.classList.remove("hidden");
    el.textContent = msg;
  }
}

function formatDuration(seconds) {
  const s = Math.max(0, Math.floor(seconds));
  const m = Math.floor(s / 60);
  const rem = s % 60;
  return `${String(m).padStart(2, "0")}:${String(rem).padStart(2, "0")}`;
}

function escapeHtml(str) {
  return String(str ?? "")
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;");
}

async function fetchMetadata() {
  if (metadataLoaded) return;
  try {
    const res = await fetch("/api/metadata");
    const data = await res.json();
    if (
      !data.ready ||
      !Array.isArray(data.characters) ||
      data.characters.length === 0 ||
      !Array.isArray(data.timeServers) ||
      data.timeServers.length === 0
    ) {
      return;
    }

    const picker = $("charPicker");
    picker.innerHTML = '<option value="">+ Insert character...</option>';
    for (const c of data.characters) {
      const opt = document.createElement("option");
      opt.value = c.value || c.name;
      opt.textContent = `${c.name} (${c.rarity})`;
      picker.appendChild(opt);
    }

    if (data.timeServers && data.timeServers.length > 0) {
      const hint = data.timeServers
        .map((ts) => `${ts.name}: ${ts.id}001+`)
        .join(" | ");
      $("worldHint").textContent = hint;
    }

    metadataLoaded = true;
  } catch {
    // Retry on next poll
  }
}

function renderStatus(data) {
  latestStatus = data;

  const masterBadge = $("masterBadge");
  if (data.masterReady) {
    masterBadge.className = "badge badge-ok";
    masterBadge.textContent = "Master Data: Ready";
  } else if (data.masterSyncing) {
    masterBadge.className = "badge badge-warn";
    masterBadge.textContent = "Master Data: Syncing...";
  } else {
    masterBadge.className = "badge badge-err";
    masterBadge.textContent = "Master Data: Error";
  }

  const runBadge = $("runBadge");
  if (data.isRunning) {
    runBadge.className = "badge badge-run";
    runBadge.textContent = "Running";
  } else if (data.lastExitCode === 2) {
    runBadge.className = "badge badge-err";
    runBadge.textContent = "Circuit Breaker Tripped";
  } else if (data.lastExitCode === 0 && data.finishedAtUtc) {
    runBadge.className = "badge badge-ok";
    runBadge.textContent = "Completed";
  } else {
    runBadge.className = "badge badge-idle";
    runBadge.textContent = "Idle";
  }

  const retryMasterBtn = $("retryMasterBtn");
  if (!data.masterReady && !data.masterSyncing && !data.isRunning) {
    retryMasterBtn.classList.remove("hidden");
  } else {
    retryMasterBtn.classList.add("hidden");
  }

  $("startBtn").disabled = !data.masterReady || data.isRunning;
  $("stopBtn").disabled = !data.isRunning;

  if (data.lastError) {
    showError(data.lastError, true);
  } else if (data.masterError) {
    showError(`Master data sync failed: ${data.masterError}`, true);
  } else if (bannerFromStatus) {
    showError("", false);
  }

  const s = data.stats || {};
  $("statAttempts").textContent = s.totalAttempts ?? 0;
  $("statHits").textContent = s.targetHits ?? 0;
  $("statNearMiss").textContent = s.nearMissHits ?? 0;
  $("statErrors").textContent = s.errorAttempts ?? 0;
  $("statAvg").textContent = `${s.averageElapsedSeconds ?? 0}s`;

  if (data.startedAtUtc) {
    const startMs = Date.parse(data.startedAtUtc);
    const endMs = data.finishedAtUtc ? Date.parse(data.finishedAtUtc) : Date.now();
    $("statElapsed").textContent = formatDuration((endMs - startMs) / 1000);
  } else {
    $("statElapsed").textContent = "00:00";
  }

  const accounts = data.matchedAccounts || [];
  $("matchedCount").textContent = accounts.length;
  const accountsBody = $("accountsBody");
  if (accounts.length === 0) {
    accountsBody.innerHTML = '<tr><td colspan="8" class="empty">No linked accounts yet.</td></tr>';
  } else {
    accountsBody.innerHTML = accounts
      .map((acc, idx) => {
        const typeColor = acc.matchType === "Target" ? "accent-green" : acc.matchType === "NearMiss" ? "accent-yellow" : "";
        return `<tr>
          <td class="${typeColor}"><strong>${escapeHtml(acc.matchType)}</strong></td>
          <td class="mono">#${acc.attemptNumber}</td>
          <td class="mono">${acc.worldId}</td>
          <td class="mono">${acc.userId}</td>
          <td class="mono">${escapeHtml(acc.linkPassword)}</td>
          <td>${acc.linkVerified ? "Yes" : "No"}</td>
          <td class="wrap">${escapeHtml((acc.pulledSrs || []).join(", "))}</td>
          <td><button class="btn btn-secondary btn-sm" onclick="copyAccount(${idx}, this)">Copy</button></td>
        </tr>`;
      })
      .join("");
  }

  const attempts = data.recentAttempts || [];
  const attemptsBody = $("attemptsBody");
  if (attempts.length === 0) {
    attemptsBody.innerHTML = '<tr><td colspan="6" class="empty">No attempts yet.</td></tr>';
  } else {
    attemptsBody.innerHTML = attempts
      .map((a) => {
        const status = a.success ? '<span class="accent-green">OK</span>' : '<span class="accent-red">ERR</span>';
        const detail = a.error ? `<span class="accent-red">${escapeHtml(a.error)}</span>` : escapeHtml((a.pulledSrs || []).join(", "));
        return `<tr>
          <td class="mono">#${a.attemptNumber}</td>
          <td>${status}</td>
          <td>${escapeHtml(a.matchType)}</td>
          <td class="mono">${a.platinumGachaPulls}</td>
          <td class="mono">${a.elapsedSeconds}s</td>
          <td class="wrap">${detail}</td>
        </tr>`;
      })
      .join("");
  }

  const logsBox = $("logsBox");
  const wasAtBottom = logsBox.scrollHeight - logsBox.scrollTop - logsBox.clientHeight < 30;
  const logs = data.logs || [];
  logsBox.textContent = logs.length === 0
    ? "Waiting for logs..."
    : logs.map((l) => `[${l.timestamp.slice(11, 19)}] [${l.level}] ${l.message}`).join("\n");
  if (wasAtBottom) {
    logsBox.scrollTop = logsBox.scrollHeight;
  }
}

window.copyAccount = async (idx, btn) => {
  const acc = latestStatus?.matchedAccounts?.[idx];
  if (!acc) return;
  const text = `World: ${acc.worldId} | UserId: ${acc.userId} | Password: ${acc.linkPassword} | ClientKey: ${acc.clientKey}`;
  try {
    await navigator.clipboard.writeText(text);
  } catch {
    const ta = document.createElement("textarea");
    ta.value = text;
    ta.style.position = "fixed";
    ta.style.opacity = "0";
    document.body.appendChild(ta);
    ta.select();
    document.execCommand("copy");
    document.body.removeChild(ta);
  }
  if (btn) {
    const orig = btn.textContent;
    btn.textContent = "Copied!";
    setTimeout(() => { btn.textContent = orig; }, 1500);
  }
};

async function poll() {
  try {
    const res = await fetch("/api/status");
    const data = await res.json();
    renderStatus(data);
    if (data.masterReady && !metadataLoaded) {
      await fetchMetadata();
    }
  } catch {
    // Ignore transient poll errors
  }
}

$("charPicker").addEventListener("change", (e) => {
  const name = e.target.value;
  if (!name) return;
  const input = $("targetSpec");
  const current = input.value.trim();
  input.value = current ? `${current},${name}:1` : `${name}:1`;
  e.target.value = "";
});

$("startBtn").addEventListener("click", async () => {
  showError("");
  const payload = {
    worldId: Number($("worldId").value) || 5012,
    targetSpec: $("targetSpec").value.trim(),
    nearMissSpec: $("nearMissSpec").value.trim() || null,
    concurrency: Number($("concurrency").value) || 1,
    maxAttempts: Number($("maxAttempts").value) || 0,
    delayMs: Number($("delayMs").value) || 0,
    jitterMs: Number($("jitterMs").value) || 0,
    maxConsecutive403: Number($("max403").value) ?? 5,
    maxConsecutiveErrors: Number($("maxErrors").value) ?? 10,
    testLink: $("testLink").checked,
    outputPath: $("outputPath").value.trim() || null
  };

  const res = await fetch("/api/start", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(payload)
  });
  const body = await res.json();
  if (!res.ok) {
    showError(body.error || "Failed to start reroll.");
    return;
  }
  await poll();
});

$("stopBtn").addEventListener("click", async () => {
  await fetch("/api/stop", { method: "POST" });
  await poll();
});

$("clearAccountsBtn").addEventListener("click", async () => {
  await fetch("/api/accounts/clear", { method: "POST" });
  await poll();
});

$("retryMasterBtn").addEventListener("click", async () => {
  const btn = $("retryMasterBtn");
  btn.disabled = true;
  if (bannerFromStatus) {
    showError("", false);
  }
  try {
    const res = await fetch("/api/master/retry", { method: "POST" });
    if (!res.ok) {
      const body = await res.json().catch(() => ({}));
      showError(body.error || "Failed to retry Master sync.");
    }
    await poll();
  } catch {
    showError("Failed to retry Master sync.");
  } finally {
    btn.disabled = false;
  }
});

document.querySelectorAll(".tab").forEach((btn) => {
  btn.addEventListener("click", () => {
    document.querySelectorAll(".tab").forEach((b) => b.classList.remove("active"));
    document.querySelectorAll(".tab-panel").forEach((p) => p.classList.remove("active"));
    btn.classList.add("active");
    $(`tab-${btn.dataset.tab}`).classList.add("active");
  });
});

poll();
setInterval(poll, 1000);
