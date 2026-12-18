// Dashboard script: calls the API, then fills in the page.
// Refreshes every 60 seconds so it can stay open on a wall screen.

const REFRESH_SECONDS = 60;

async function getJson(url) {
  const response = await fetch(url);
  if (!response.ok) throw new Error(`${url} returned ${response.status}`);
  return response.json();
}

// Escape text before putting it into HTML, so a server name can't inject markup.
function esc(value) {
  return String(value ?? "")
    .replaceAll("&", "&amp;").replaceAll("<", "&lt;").replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;").replaceAll("'", "&#39;");
}

function pct(value) {
  return value == null ? "–" : `${value.toFixed(1)}%`;
}

function timeAgo(isoDate) {
  const minutes = Math.round((Date.now() - new Date(isoDate)) / 60000);
  if (minutes < 1) return "just now";
  if (minutes < 120) return `${minutes} min ago`;
  const hours = Math.round(minutes / 60);
  return hours < 48 ? `${hours} hours ago` : `${Math.round(hours / 24)} days ago`;
}

function statusPill(status) {
  const labels = { Ok: "OK", Warning: "Warning", Critical: "Critical", Stale: "Not reporting" };
  return `<span class="pill ${status.toLowerCase()}">${labels[status] ?? esc(status)}</span>`;
}

// Colors a number red/amber when it crosses the same limits the API uses by default.
function levelClass(value, warning = 80, critical = 90) {
  if (value == null) return "";
  if (value >= critical) return "level-critical";
  if (value >= warning) return "level-warning";
  return "";
}

function renderServers(servers) {
  const order = { Critical: 0, Stale: 1, Warning: 2, Ok: 3 };
  servers.sort((a, b) => order[a.status] - order[b.status] || a.serverName.localeCompare(b.serverName));

  document.getElementById("servers-body").innerHTML = servers.map(s => `
    <tr>
      <td class="name">${esc(s.serverName)}</td>
      <td>${statusPill(s.status)}</td>
      <td class="${levelClass(s.cpuPercent, 85, 95)}">${pct(s.cpuPercent)}</td>
      <td class="${levelClass(s.memoryPercent, 85, 95)}">${pct(s.memoryPercent)}</td>
      <td class="${levelClass(s.worstDiskPercent)}">${pct(s.worstDiskPercent)}</td>
      <td>${timeAgo(s.lastSeenUtc)}</td>
    </tr>`).join("") || `<tr><td colspan="6" class="empty">No servers have reported yet.</td></tr>`;

  const count = status => servers.filter(s => s.status === status).length;
  document.getElementById("count-total").textContent = servers.length;
  document.getElementById("count-ok").textContent = count("Ok");
  document.getElementById("count-warning").textContent = count("Warning");
  document.getElementById("count-critical").textContent = count("Critical");
  document.getElementById("count-stale").textContent = count("Stale");
}

function renderAlerts(alerts) {
  document.getElementById("alerts-list").innerHTML = alerts.map(a => `
    <li class="alert ${a.severity.toLowerCase()}">
      <span class="pill ${a.severity.toLowerCase()}">${esc(a.severity)}</span>
      <strong>${esc(a.serverName)}</strong>
      <span class="category">${esc(a.category)}</span>
      <span class="message">${esc(a.message)}</span>
    </li>`).join("") || `<li class="empty">No open alerts. Everything looks healthy.</li>`;
}

function renderCapacity(forecasts) {
  document.getElementById("capacity-body").innerHTML = forecasts.map(f => {
    const urgent = f.daysUntilFull != null && f.daysUntilFull < 14;
    return `
    <tr>
      <td class="name">${esc(f.serverName)}</td>
      <td>${esc(f.drive)}</td>
      <td class="${levelClass(f.currentUsedPercent)}">${pct(f.currentUsedPercent)}</td>
      <td>${f.growthGbPerDay.toFixed(2)} GB</td>
      <td class="${urgent ? "level-critical" : ""}">${f.daysUntilFull == null ? "–" : `${Math.round(f.daysUntilFull)} days`}</td>
      <td>${esc(f.outlook)}</td>
    </tr>`;
  }).join("") || `<tr><td colspan="6" class="empty">Not enough history yet (needs 3+ readings).</td></tr>`;
}

async function refresh() {
  const updated = document.getElementById("updated");
  try {
    const [servers, alerts, capacity] = await Promise.all([
      getJson("/api/servers"),
      getJson("/api/alerts"),
      getJson("/api/capacity/disks?days=30"),
    ]);
    renderServers(servers);
    renderAlerts(alerts);
    renderCapacity(capacity);
    updated.textContent = `Updated ${new Date().toLocaleTimeString()}`;
    updated.classList.remove("error");
  } catch (err) {
    updated.textContent = `Can't reach the API (${err.message}). Retrying…`;
    updated.classList.add("error");
  }
}

refresh();
setInterval(refresh, REFRESH_SECONDS * 1000);
