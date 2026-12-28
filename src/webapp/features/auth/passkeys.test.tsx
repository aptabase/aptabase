import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

vi.mock("@components/Page", () => ({
  Page: ({ children }: { children: unknown }) => <>{children}</>,
  PageHeading: () => null,
}));
vi.mock("@components/LoadingState", () => ({ LoadingState: () => null }));

import { Component as LoginPage } from "./LoginPage";
import { Component as PasskeysPage } from "./PasskeysPage";
import { fromBase64Url, toBase64Url } from "./passkeys";

const bytes = (...values: number[]) => new Uint8Array(values).buffer;
const json = (status: number, body: unknown) => ({ status, json: async () => body }) as unknown as Response;

const passkey = { id: "p1", name: "MacBook", createdAt: "2026-12-01T10:00:00Z", lastUsedAt: null };

let posted: Record<string, any>;
let removed: string[];
let signInResponse: Response;
const create = vi.fn();
const get = vi.fn();
const assign = vi.fn();

beforeEach(() => {
  posted = {};
  removed = [];
  signInResponse = json(200, { redirectUrl: "https://stats.example.com/" });
  vi.stubGlobal("PublicKeyCredential", class {});
  vi.stubGlobal("location", { ...window.location, assign });
  Object.defineProperty(navigator, "credentials", { value: { create, get }, configurable: true });
  vi.stubGlobal(
    "fetch",
    vi.fn(async (url: string, init?: RequestInit) => {
      if (init?.method === "DELETE") {
        removed.push(url);
        return json(200, {});
      }
      if (init?.body) posted[url] = JSON.parse(init.body as string);

      switch (url) {
        case "/api/_auth/providers":
          return json(200, { github: false, google: false });
        case "/api/_auth/passkeys":
          return json(200, [passkey]);
        case "/api/_auth/passkeys/signin/options":
          return json(200, { challenge: "-_8", rpId: "stats.example.com", userVerification: "required" });
        case "/api/_auth/passkeys/signin":
          return signInResponse;
        case "/api/_auth/passkeys/register/options":
          return json(200, {
            challenge: "AQI",
            user: { id: "dTE", name: "jo@example.com", displayName: "Jo" },
            excludeCredentials: [{ id: "CQ", type: "public-key" }],
          });
        case "/api/_auth/passkeys/register":
          return json(200, {});
        default:
          return json(404, {});
      }
    })
  );
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.clearAllMocks();
});

function renderPage(page: JSX.Element) {
  return render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter>{page}</MemoryRouter>
    </QueryClientProvider>
  );
}

describe("base64url", () => {
  it("round-trips every byte without padding or characters that are special in URLs", () => {
    const all = Uint8Array.from({ length: 256 }, (_, i) => i);
    const encoded = toBase64Url(all.buffer);
    expect(encoded).toMatch(/^[A-Za-z0-9_-]+$/);
    expect(Array.from(fromBase64Url(encoded))).toEqual(Array.from(all));
  });
});

describe("signing in with a passkey", () => {
  const assertion = {
    id: "CQ",
    rawId: bytes(9),
    type: "public-key",
    response: {
      clientDataJSON: bytes(1),
      authenticatorData: bytes(2),
      signature: bytes(3),
      userHandle: bytes(117, 49),
    },
  };

  it("sends the answer of the authenticator and opens the page the server names", async () => {
    get.mockResolvedValue(assertion);
    renderPage(<LoginPage />);
    fireEvent.click(screen.getByText("Continue with a passkey"));

    await waitFor(() => expect(assign).toHaveBeenCalledWith("https://stats.example.com/"));
    expect(Array.from(get.mock.calls[0][0].publicKey.challenge)).toEqual([0xfb, 0xff]);
    expect(posted["/api/_auth/passkeys/signin"].credential).toEqual({
      id: "CQ",
      rawId: "CQ",
      type: "public-key",
      clientExtensionResults: {},
      response: { clientDataJSON: "AQ", authenticatorData: "Ag", signature: "Aw", userHandle: "dTE" },
    });
  });

  it("shows why the server refused", async () => {
    get.mockResolvedValue(assertion);
    signInResponse = json(400, { error: "passkey_rejected", message: "That passkey was not accepted." });
    renderPage(<LoginPage />);
    fireEvent.click(screen.getByText("Continue with a passkey"));

    expect((await screen.findByRole("alert")).textContent).toBe("That passkey was not accepted.");
    expect(assign).not.toHaveBeenCalled();
  });

  it("says nothing when the prompt is closed", async () => {
    get.mockRejectedValue(new DOMException("closed", "NotAllowedError"));
    renderPage(<LoginPage />);
    const button = screen.getByText("Continue with a passkey").closest("button")!;
    fireEvent.click(button);

    await waitFor(() => expect(get).toHaveBeenCalled());
    await waitFor(() => expect(button.disabled).toBe(false));
    expect(screen.queryByRole("alert")).toBeNull();
  });

  it("is not offered by a browser without support", () => {
    vi.stubGlobal("PublicKeyCredential", undefined);
    renderPage(<LoginPage />);
    expect(screen.queryByText("Continue with a passkey")).toBeNull();
    expect(screen.getByText("Send magic link")).toBeTruthy();
  });
});

describe("PasskeysPage", () => {
  it("adds a passkey", async () => {
    create.mockResolvedValue({
      id: "BQ",
      rawId: bytes(5),
      type: "public-key",
      response: { clientDataJSON: bytes(1), attestationObject: bytes(2), getTransports: () => ["internal"] },
    });
    renderPage(<PasskeysPage />);
    fireEvent.change(screen.getByLabelText("Name"), { target: { value: " iPhone " } });
    fireEvent.click(screen.getByText("Add passkey"));

    await waitFor(() => expect(posted["/api/_auth/passkeys/register"]).toBeTruthy());
    const { publicKey } = create.mock.calls[0][0];
    expect(Array.from(publicKey.user.id)).toEqual([117, 49]);
    expect(Array.from(publicKey.excludeCredentials[0].id)).toEqual([9]);
    expect(posted["/api/_auth/passkeys/register"]).toEqual({
      name: "iPhone",
      credential: {
        id: "BQ",
        rawId: "BQ",
        type: "public-key",
        clientExtensionResults: {},
        response: { clientDataJSON: "AQ", attestationObject: "Ag", transports: ["internal"] },
      },
    });
  });

  it("removes a passkey only after confirmation", async () => {
    const confirm = vi.fn().mockReturnValueOnce(false).mockReturnValueOnce(true);
    vi.stubGlobal("confirm", confirm);
    renderPage(<PasskeysPage />);

    fireEvent.click(await screen.findByText("Remove"));
    expect(removed).toEqual([]);

    fireEvent.click(screen.getByText("Remove"));
    await waitFor(() => expect(removed).toEqual(["/api/_auth/passkeys/p1"]));
  });
});
