import { Button } from "@components/Button";
import { errorMessage } from "@fns/query-api";
import { IconFingerprint } from "@tabler/icons-react";
import { useState } from "react";
import { isCancelled, signInWithPasskey } from "./passkeys";

export function SignInWithPasskey() {
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState("");

  const signIn = async () => {
    setLoading(true);
    setError("");
    try {
      window.location.assign(await signInWithPasskey());
    } catch (e) {
      if (!isCancelled(e)) setError(errorMessage(e));
      setLoading(false);
    }
  };

  return (
    <>
      <Button type="button" variant="outline" className="flex space-x-2 w-full" disabled={loading} onClick={signIn}>
        <IconFingerprint className="h-5 w-5" aria-hidden="true" />
        <span>Continue with a passkey</span>
      </Button>
      {error && (
        <p role="alert" className="text-center text-sm text-destructive">
          {error}
        </p>
      )}
    </>
  );
}
