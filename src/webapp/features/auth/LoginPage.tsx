import { SignInLinkResult, requestSignInLink, useOAuthProviders } from "@features/auth";
import { Page } from "@components/Page";
import { useState } from "react";
import { Link, useSearchParams } from "react-router-dom";
import { DataResidency } from "./DataResidency";
import { LegalNotice } from "./LegalNotice";
import { RegionSwitch } from "./RegionSwitch";
import { SignInWithGitHub } from "./SignInWithGitHub";
import { SignInWithGoogle } from "./SignInWithGoogle";
import { SignInWithPasskey } from "./SignInWithPasskey";
import { isPasskeySupported } from "./passkeys";
import { Logo } from "./Logo";
import { Button } from "@components/Button";
import { TextInput } from "@components/TextInput";

type FormStatus = "idle" | "loading" | SignInLinkResult;

type StatusMessageProps = {
  status: FormStatus;
};

const SignUpMessage = () => (
  <span className="block">
    Don't have an account?{" "}
    <Link className="font-semibold text-foreground" to="/auth/register">
      Sign up
    </Link>{" "}
    for free.
  </span>
);

const StatusMessage = (props: StatusMessageProps) => {
  if (props.status === "success") {
    return <span className="text-success">Woo-hoo! Email sent, go check your inbox!</span>;
  }

  if (props.status === "notfound") {
    return (
      <>
        <span className="text-destructive">Could not find an account with that email.</span>
        <SignUpMessage />
      </>
    );
  }

  if (props.status === "ratelimited") {
    return <span className="text-destructive">Too many login attempts. Please try again later.</span>;
  }

  return <SignUpMessage />;
};

const RedirectErrorMessage = () => {
  const [params] = useSearchParams();

  const error = params.get("error");
  if (!error) {
    return null;
  }
  const message =
    error === "expired"
      ? "This link has expired."
      : error === "used"
        ? "This link has already been used."
        : "This link is invalid.";

  return (
    <p className="mx-auto text-center mb-10 text-destructive text-sm">
      {message} Please request a new one.
    </p>
  );
};

Component.displayName = "LoginPage";
export function Component() {
  const [email, setEmail] = useState("");
  const [status, setStatus] = useState<FormStatus>("idle");
  const [params] = useSearchParams();
  const isConsent = params.get("consent") === "1";

  const providers = useOAuthProviders();
  const showPasskey = isPasskeySupported();
  const showAlternatives = showPasskey || providers.github || providers.google;

  const handleSubmit = async (event: React.FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    setStatus("loading");

    setStatus(await requestSignInLink(email));
  };

  return (
    <Page title="Login">
      <div className="mx-auto text-center mb-10">
        <RedirectErrorMessage />
      </div>

      <div className="sm:mx-auto sm:w-full sm:max-w-md text-center">
        <Logo className="mx-auto h-12 w-auto text-primary" />
        <h2 className="text-center text-3xl text-foreground font-bold">Sign in to your account</h2>
        <DataResidency />
      </div>
      <div className="mt-8 sm:mx-auto sm:w-full sm:max-w-md">
        <div className="py-8 px-4 sm:rounded-lg sm:px-10">
          {isConsent && (
            <p className="mb-4 text-center text-sm text-muted-foreground">
              Sign in to continue connecting an application. If you use the email link, open it in this browser.
            </p>
          )}
          {showAlternatives && (
            <>
              <div className="space-y-2">
                {providers.github && <SignInWithGitHub />}
                {providers.google && <SignInWithGoogle />}
                {showPasskey && <SignInWithPasskey />}
              </div>

              <div className="relative my-4">
                <div className="absolute inset-0 flex items-center" aria-hidden="true">
                  <div className="w-full border-t" />
                </div>
                <div className="relative flex justify-center text-sm">
                  <span className="px-2 bg-muted">OR</span>
                </div>
              </div>
            </>
          )}

          <form onSubmit={handleSubmit} className="flex flex-col space-y-4">
            <TextInput
              label="Enter your email address"
              name="email"
              type="email"
              placeholder="peter.parker@corp.com"
              autoComplete="email"
              value={email}
              required={true}
              onChange={(e) => setEmail(e.target.value)}
            />
            <Button loading={status === "loading"}>Send magic link</Button>
            <p className="text-center text-sm h-10 text-muted-foreground">
              <StatusMessage status={status} />
            </p>
          </form>
        </div>
        <LegalNotice operation="signin" />
        <RegionSwitch />
      </div>
    </Page>
  );
}
