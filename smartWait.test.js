const smart = require("./smartWait");

function estimate(changes) {
  return Object.assign({
    service: "Dr. Nate",
    position: 3,
    estimatedMinutes: 96,
    minutesPerPatient: 48,
    defaultMinutes: 60,
    basis: "history",
    sampleSize: 12,
    waitingNow: 2,
    suggestion: null
  }, changes);
}

describe("smart wait: API url", () => {
  test("includes the position when known", () => {
    expect(smart.smartWaitUrl("Dr. Nate", 3)).toBe("/api/wait-time/smart?service=Dr.+Nate&position=3");
  });

  test("leaves position out for 'if I join now'", () => {
    expect(smart.smartWaitUrl("Dr. Cole")).toBe("/api/wait-time/smart?service=Dr.+Cole");
    expect(smart.smartWaitUrl("Dr. Cole", null)).toBe("/api/wait-time/smart?service=Dr.+Cole");
  });
});

describe("smart wait: wording", () => {
  test.each([
    [0, "no wait - you're next"],
    [-5, "no wait - you're next"],
    [45, "about 45 min"],
    [120, "about 2 hr"],
    [96, "about 1 hr 36 min"]
  ])("formatWait(%p) -> %p", (minutes, expected) => {
    expect(smart.formatWait(minutes)).toBe(expected);
  });

  test("history basis explains the learned pace", () => {
    expect(smart.describeBasis(estimate()))
      .toBe("Based on 12 recent visits: Dr. Nate is averaging 48 min per patient (scheduled for 60).");
  });

  test("history basis matching the schedule doesn't repeat it", () => {
    expect(smart.describeBasis(estimate({ minutesPerPatient: 60, sampleSize: 1 })))
      .toBe("Based on 1 recent visit: Dr. Nate is averaging 60 min per patient.");
  });

  test("default basis uses the expected visit length", () => {
    expect(smart.describeBasis(estimate({ basis: "default", minutesPerPatient: 60 })))
      .toBe("Based on the typical 60-minute visit for Dr. Nate.");
    expect(smart.describeBasis(null)).toBe("");
  });

  test("join-now text counts the people ahead", () => {
    expect(smart.describeJoinNow(estimate())).toBe("If you join Dr. Nate now: about 1 hr 36 min (2 people ahead of you).");
    expect(smart.describeJoinNow(estimate({ position: 2, estimatedMinutes: 48 }))).toMatch(/1 person ahead/);
    expect(smart.describeJoinNow(estimate({ position: 1, estimatedMinutes: 0 }))).toMatch(/nobody ahead/);
    expect(smart.describeJoinNow(null)).toBe("");
  });

  test("suggestion text only when there is a better option", () => {
    expect(smart.suggestionText(estimate())).toBe("");
    expect(smart.suggestionText(estimate({ suggestion: { service: "Dr. Cole", estimatedMinutes: 30, savesMinutes: 66 } })))
      .toBe("Dr. Cole has a shorter wait: about 30 min (saves about 1 hr 6 min).");
    expect(smart.suggestionText(estimate({ suggestion: { service: "Dr. Kim", estimatedMinutes: 0, savesMinutes: 96 } })))
      .toBe("Dr. Kim has a shorter wait: nobody is waiting (saves about 1 hr 36 min).");
  });
});

describe("smart wait: loading", () => {
  test("returns the estimate from the server", async () => {
    const calls = [];
    const fakeFetch = async url => { calls.push(url); return { ok: true, json: async () => estimate() }; };

    const result = await smart.fetchSmartWait("Dr. Nate", 3, fakeFetch);

    expect(result.estimatedMinutes).toBe(96);
    expect(calls).toEqual(["/api/wait-time/smart?service=Dr.+Nate&position=3"]);
  });

  test("returns null when the server says no (e.g. no database)", async () => {
    const fakeFetch = async () => ({ ok: false, json: async () => ({ error: "needs the database" }) });
    expect(await smart.fetchSmartWait("Dr. Nate", 3, fakeFetch)).toBeNull();
  });

  test("returns null when the server is down or no service is picked", async () => {
    const broken = async () => { throw new Error("Failed to fetch"); };
    expect(await smart.fetchSmartWait("Dr. Nate", 3, broken)).toBeNull();
    expect(await smart.fetchSmartWait("", 3, broken)).toBeNull();
  });
});
