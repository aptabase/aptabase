import { request } from "@fns/query-api";

export type Passkey = {
  id: string;
  name: string;
  createdAt: string;
  lastUsedAt: string | null;
};

type CredentialDescriptorJSON = { id: string; type: "public-key"; transports?: AuthenticatorTransport[] };

type CreationOptionsJSON = Omit<PublicKeyCredentialCreationOptions, "challenge" | "user" | "excludeCredentials"> & {
  challenge: string;
  user: { id: string; name: string; displayName: string };
  excludeCredentials?: CredentialDescriptorJSON[];
};

type RequestOptionsJSON = Omit<PublicKeyCredentialRequestOptions, "challenge" | "allowCredentials"> & {
  challenge: string;
  allowCredentials?: CredentialDescriptorJSON[];
};

// Undefined in browsers without WebAuthn and on pages that are not served over HTTPS
export function isPasskeySupported(): boolean {
  return typeof window.PublicKeyCredential === "function";
}

// The person closed the prompt, or let it time out. Browsers do not say which.
export function isCancelled(e: unknown): boolean {
  return e instanceof DOMException && (e.name === "NotAllowedError" || e.name === "AbortError");
}

export function listPasskeys(): Promise<Passkey[]> {
  return request<Passkey[]>("GET", "/_auth/passkeys");
}

export async function deletePasskey(id: string): Promise<void> {
  await request("DELETE", `/_auth/passkeys/${encodeURIComponent(id)}`);
}

export async function registerPasskey(name: string): Promise<void> {
  const options = await request<CreationOptionsJSON>("POST", "/_auth/passkeys/register/options");
  const credential = (await navigator.credentials.create({
    publicKey: {
      ...options,
      challenge: fromBase64Url(options.challenge),
      user: { ...options.user, id: fromBase64Url(options.user.id) },
      excludeCredentials: options.excludeCredentials?.map(toDescriptor),
    },
  })) as PublicKeyCredential;

  const response = credential.response as AuthenticatorAttestationResponse;
  await request("POST", "/_auth/passkeys/register", {
    name,
    credential: toJSON(credential, {
      clientDataJSON: toBase64Url(response.clientDataJSON),
      attestationObject: toBase64Url(response.attestationObject),
      transports: response.getTransports?.() ?? [],
    }),
  });
}

// Resolves to the page to open next
export async function signInWithPasskey(): Promise<string> {
  const options = await request<RequestOptionsJSON>("POST", "/_auth/passkeys/signin/options");
  const credential = (await navigator.credentials.get({
    publicKey: {
      ...options,
      challenge: fromBase64Url(options.challenge),
      allowCredentials: options.allowCredentials?.map(toDescriptor),
    },
  })) as PublicKeyCredential;

  const response = credential.response as AuthenticatorAssertionResponse;
  const { redirectUrl } = await request<{ redirectUrl: string }>("POST", "/_auth/passkeys/signin", {
    credential: toJSON(credential, {
      clientDataJSON: toBase64Url(response.clientDataJSON),
      authenticatorData: toBase64Url(response.authenticatorData),
      signature: toBase64Url(response.signature),
      userHandle: response.userHandle ? toBase64Url(response.userHandle) : null,
    }),
  });
  return redirectUrl;
}

// Written out instead of PublicKeyCredential.toJSON and parse*OptionsFromJSON, which older
// browsers lack and some password manager extensions break.
function toJSON(credential: PublicKeyCredential, response: Record<string, unknown>) {
  return {
    id: credential.id,
    rawId: toBase64Url(credential.rawId),
    type: credential.type,
    clientExtensionResults: {},
    response,
  };
}

function toDescriptor(descriptor: CredentialDescriptorJSON): PublicKeyCredentialDescriptor {
  return { ...descriptor, id: fromBase64Url(descriptor.id) };
}

export function toBase64Url(buffer: ArrayBuffer): string {
  const binary = Array.from(new Uint8Array(buffer), (byte) => String.fromCharCode(byte)).join("");
  return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

export function fromBase64Url(value: string): Uint8Array {
  const binary = atob(value.replace(/-/g, "+").replace(/_/g, "/"));
  return Uint8Array.from(binary, (char) => char.charCodeAt(0));
}
