import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

let usage: unknown;

vi.mock("@features/apps/query-api", () => ({ useAppApiUsage: () => ({ data: usage }) }));

import { QueryApiBanner } from "./QueryApiBanner";

const show = (hasOwnership = true) =>
  render(
    <MemoryRouter>
      <QueryApiBanner app={{ id: "a1", name: "App", appKey: "A-1", iconPath: "", hasEvents: true, hasOwnership }} />
    </MemoryRouter>
  );

// Recent Node versions have a localStorage of their own that hides the one of jsdom
// and does not work without a file to write to
beforeEach(() => {
  const items = new Map<string, string>();
  vi.stubGlobal("localStorage", {
    getItem: (key: string) => items.get(key) ?? null,
    setItem: (key: string, value: string) => items.set(key, value),
  });
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

describe("QueryApiBanner", () => {
  it("links each option to its instructions", () => {
    usage = {};
    show();

    const hrefs = screen.getAllByRole("link").map((l) => l.getAttribute("href"));
    expect(hrefs).toEqual([
      "/a1/settings?tab=api-access&section=agents",
      "/a1/settings?tab=api-access&section=scripts",
    ]);
  });

  it("offers only MCP on an app shared with me", () => {
    usage = {};
    show(false);

    expect(screen.getAllByRole("link")).toHaveLength(1);
  });

  it("stays dismissed", () => {
    usage = {};
    show();
    fireEvent.click(screen.getByRole("button", { name: "Dismiss" }));
    expect(screen.queryByRole("region")).toBeNull();

    cleanup();
    show();
    expect(screen.queryByRole("region")).toBeNull();
  });

  it.each([null, undefined])("is hidden when the query API is off or still loading (%s)", (data) => {
    usage = data;
    show();

    expect(screen.queryByRole("region")).toBeNull();
  });
});
