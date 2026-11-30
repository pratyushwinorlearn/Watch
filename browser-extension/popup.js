const status = document.getElementById("status");
const sites = document.getElementById("sites");
const connect = document.getElementById("connect");
let last = "";

async function refresh(type = "state") {
  const state = await chrome.runtime.sendMessage({ type });
  if (!state) return;
  status.textContent = state.connected
    ? (state.sites.length ? "Allow access to the sites you selected in WATCH." : "Connected. Choose browser tabs in WATCH.")
    : "Open WATCH and choose Settings → Connect Browser.";
  const signature = JSON.stringify(state.sites.map(site => site.pattern));
  if (last === signature) return;
  last = signature;
  sites.replaceChildren(...state.sites.map(site => {
    const row = document.createElement("div");
    const host = document.createElement("span");
    const allow = document.createElement("button");
    host.textContent = site.label;
    allow.textContent = "Allow";
    allow.setAttribute("aria-label", "Allow WATCH on " + site.label);
    allow.addEventListener("click", async () => {
      allow.disabled = true;
      try {
        const accepted = await chrome.permissions.request({ origins: [site.pattern] });
        if (accepted) {
          allow.textContent = "Allowed";
          status.textContent = "Allowed. WATCH will check this site shortly.";
        } else allow.disabled = false;
      } catch { allow.disabled = false; }
    });
    row.append(host, allow);
    return row;
  }));
}

connect.addEventListener("click", () => void refresh("connect"));
void refresh();
setInterval(() => void refresh(), 1500);
