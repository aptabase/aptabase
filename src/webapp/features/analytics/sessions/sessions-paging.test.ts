import { describe, expect, it } from "vitest";
import { LiveRecentSession } from "../query";
import { SessionFilters, firstPage, isPreviousPage, nextPage, previousPage, toggleSort } from "./sessions-paging";

const session = {
  id: "session-1",
  startedAt: "2026-12-12T10:00:00Z",
  duration: 0,
  eventsCount: 7,
} as LiveRecentSession;

const durationDesc: SessionFilters = { sortBy: "duration", sortDirection: "desc" };
const eventsAsc: SessionFilters = { sortBy: "events", sortDirection: "asc" };

describe("toggleSort", () => {
  it("cycles through descending, ascending and the default order", () => {
    const first = toggleSort({}, "duration");
    const second = toggleSort(first, "duration");

    expect(first).toEqual({ sortBy: "duration", sortDirection: "desc" });
    expect(second).toEqual({ sortBy: "duration", sortDirection: "asc" });
    expect(toggleSort(second, "duration")).toEqual({});
  });

  it("starts descending when switching to another column", () => {
    expect(toggleSort(eventsAsc, "duration")).toEqual(durationDesc);
  });

  it("goes back to the first page", () => {
    expect(toggleSort(nextPage(durationDesc, session), "duration")).toEqual({
      sortBy: "duration",
      sortDirection: "asc",
    });
    expect(toggleSort(nextPage({}, session), "events")).toEqual({ sortBy: "events", sortDirection: "desc" });
  });
});

describe("paging", () => {
  it("uses the start time as the cursor in the default order", () => {
    expect(nextPage({}, session)).toEqual({ endDate: session.startedAt, sessionId: "session-1" });
    expect(previousPage({}, session)).toEqual({ startDate: session.startedAt, sessionId: "session-1" });
  });

  it("uses the sorted value as the cursor when sorting, including zero", () => {
    expect(nextPage(durationDesc, session)).toEqual({ ...durationDesc, sortValueTo: 0, sessionId: "session-1" });
    expect(previousPage(durationDesc, session)).toEqual({ ...durationDesc, sortValueFrom: 0, sessionId: "session-1" });
    expect(nextPage(eventsAsc, session)).toEqual({ ...eventsAsc, sortValueFrom: 7, sessionId: "session-1" });
    expect(previousPage(eventsAsc, session)).toEqual({ ...eventsAsc, sortValueTo: 7, sessionId: "session-1" });
  });

  it("replaces the previous cursor", () => {
    expect(previousPage(nextPage(durationDesc, session), session)).toEqual(previousPage(durationDesc, session));
  });

  it("keeps the sort on the first page", () => {
    expect(firstPage(nextPage(eventsAsc, session))).toEqual(eventsAsc);
    expect(firstPage(nextPage({}, session))).toEqual({});
  });

  it.each([{}, durationDesc, eventsAsc])("only flags previous pages as reversed (%o)", (filters) => {
    expect(isPreviousPage(filters)).toBe(false);
    expect(isPreviousPage(nextPage(filters, session))).toBe(false);
    expect(isPreviousPage(previousPage(filters, session))).toBe(true);
  });
});
