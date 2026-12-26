import { api } from "@fns/api";
import { trackEvent } from "@aptabase/web";

export type UserAccount = {
  id: string;
  name: string;
  email: string;
  avatarUrl: string;
};

export type OAuthProviders = {
  github: boolean;
  google: boolean;
};

export async function getOAuthProviders(): Promise<OAuthProviders> {
  return await api.get<OAuthProviders>("/_auth/providers");
}

export type SignInLinkResult = "success" | "notfound" | "ratelimited";

export async function requestSignInLink(email: string): Promise<SignInLinkResult> {
  const [status, response] = await api.fetch("POST", "/_auth/signin", {
    email,
  });

  if (status === 404) return "notfound";
  if (status === 429) return "ratelimited";
  if (status === 200) return "success";

  await api.handleError(status, response);
  return "notfound";
}

export async function requestRegisterLink(name: string, email: string): Promise<void> {
  await api.post("/_auth/register", { name, email });
  trackEvent("register");
}

export async function me(): Promise<UserAccount | null> {
  const [status, account] = await api.fetch("GET", "/_auth/me");

  if (status === 401) return null;

  return account.json() as Promise<UserAccount | null>;
}

export async function signOut(): Promise<void> {
  await api.fetch("POST", "/_auth/signout");
  location.href = "/auth";
}
