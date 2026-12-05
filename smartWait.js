// Smart feature (Final Project): wait estimates learned from the clinic's history,
// plus a "shorter wait" suggestion. Used by joinQueue.html; the helpers are exported for Jest.
// Backend: GET /api/wait-time/smart?service=Dr. Nate&position=3

// "/api/wait-time/smart?service=Dr.%20Nate&position=3" (no position = "if I join now")
function smartWaitUrl(service, position) {
  const params = new URLSearchParams({ service: String(service || "") });
  if (position !== null && position !== undefined && position !== "") params.set("position", String(position));
  return "/api/wait-time/smart?" + params.toString();
}

// 0 -> "no wait", 45 -> "about 45 min", 96 -> "about 1 hr 36 min"
function formatWait(minutes) {
  const total = Math.max(0, Math.round(Number(minutes) || 0));
  if (total === 0) return "no wait - you're next";
  if (total < 60) return `about ${total} min`;
  const h = Math.floor(total / 60);
  const m = total % 60;
  return m === 0 ? `about ${h} hr` : `about ${h} hr ${m} min`;
}

// why we trust the number: learned history vs. the service's expected visit length
function describeBasis(estimate) {
  if (!estimate) return "";
  if (estimate.basis === "history") {
    const visits = estimate.sampleSize === 1 ? "visit" : "visits";
    let text = `Based on ${estimate.sampleSize} recent ${visits}: ${estimate.service} is averaging ` +
      `${estimate.minutesPerPatient} min per patient`;
    if (estimate.minutesPerPatient !== estimate.defaultMinutes)
      text += ` (scheduled for ${estimate.defaultMinutes})`;
    return text + ".";
  }
  return `Based on the typical ${estimate.defaultMinutes}-minute visit for ${estimate.service}.`;
}

// what to show before joining: "If you join Dr. Nate now: about 1 hr 36 min (2 people ahead of you)."
function describeJoinNow(estimate) {
  if (!estimate) return "";
  const ahead = estimate.position - 1;
  const people = ahead === 0 ? "nobody ahead of you" : ahead === 1 ? "1 person ahead of you" : `${ahead} people ahead of you`;
  return `If you join ${estimate.service} now: ${formatWait(estimate.estimatedMinutes)} (${people}).`;
}

// "Dr. Cole has a shorter wait: about 30 min (saves about 1 hr 6 min)." or "" when there's nothing better
function suggestionText(estimate) {
  const s = estimate && estimate.suggestion;
  if (!s) return "";
  const wait = s.estimatedMinutes <= 0 ? "nobody is waiting" : formatWait(s.estimatedMinutes);
  return `${s.service} has a shorter wait: ${wait} (saves ${formatWait(s.savesMinutes)}).`;
}

// fetches the estimate; returns null if the server can't give one (page keeps the basic estimate)
async function fetchSmartWait(service, position, fetchFn) {
  const f = fetchFn || (typeof fetch !== "undefined" ? fetch : null);
  if (!f || !service) return null;
  try {
    const res = await f(smartWaitUrl(service, position));
    if (!res.ok) return null;
    return await res.json();
  } catch (e) {
    return null;
  }
}

// ---------- export for Jest (ignored in the browser) ----------
if (typeof module !== "undefined" && module.exports) {
  module.exports = { smartWaitUrl, formatWait, describeBasis, describeJoinNow, suggestionText, fetchSmartWait };
}
