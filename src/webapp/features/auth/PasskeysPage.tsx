import { Button } from "@components/Button";
import { ErrorState } from "@components/ErrorState";
import { LoadingState } from "@components/LoadingState";
import { Page, PageHeading } from "@components/Page";
import { TextInput } from "@components/TextInput";
import { formatDate } from "@fns/format-date";
import { errorMessage } from "@fns/query-api";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { toast } from "sonner";
import { Passkey, deletePasskey, isCancelled, isPasskeySupported, listPasskeys, registerPasskey } from "./passkeys";

Component.displayName = "PasskeysPage";
export function Component() {
  const { isLoading, isError, data: passkeys, refetch } = useQuery({ queryKey: ["passkeys"], queryFn: listPasskeys });

  return (
    <Page title="Passkeys">
      <PageHeading
        title="Passkeys"
        subtitle="Sign in with your fingerprint, face, screen lock or security key instead of an email link"
      />

      <div className="mt-8 flex flex-col gap-10 max-w-3xl">
        <section className="space-y-4">
          <h3 className="text-lg font-medium">Your passkeys</h3>
          {isLoading && <LoadingState />}
          {isError && <ErrorState refetch={refetch} />}
          {passkeys && passkeys.length === 0 && (
            <p className="text-sm text-muted-foreground">You have not added any passkeys yet.</p>
          )}
          {passkeys && passkeys.length > 0 && (
            <ul className="space-y-4">
              {passkeys.map((passkey) => (
                <PasskeyItem key={passkey.id} passkey={passkey} onRemoved={refetch} />
              ))}
            </ul>
          )}
        </section>

        <section className="space-y-4">
          <h3 className="text-lg font-medium">Add a passkey</h3>
          {isPasskeySupported() ? (
            <AddPasskey onAdded={refetch} />
          ) : (
            <p className="text-sm text-muted-foreground">
              This browser cannot use passkeys here. They need a recent browser and a server that is reached over HTTPS.
            </p>
          )}
        </section>
      </div>
    </Page>
  );
}

function AddPasskey(props: { onAdded: () => unknown }) {
  const [name, setName] = useState("");
  const [loading, setLoading] = useState(false);

  const add = async (event: React.FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    setLoading(true);
    try {
      await registerPasskey(name.trim());
      setName("");
      toast("Your passkey was added.");
      await props.onAdded();
    } catch (e) {
      if (e instanceof DOMException && e.name === "InvalidStateError") {
        toast.error("This device already has a passkey for your account.");
      } else if (!isCancelled(e)) {
        toast.error(errorMessage(e));
      }
    } finally {
      setLoading(false);
    }
  };

  return (
    <form onSubmit={add} className="flex flex-col gap-4 max-w-md">
      <TextInput
        id="passkey-name"
        label="Name"
        placeholder="MacBook, iPhone, YubiKey…"
        description="Helps you tell your passkeys apart"
        maxLength={40}
        required={true}
        value={name}
        onChange={(e) => setName(e.target.value)}
      />
      <div>
        <Button disabled={loading || !name.trim()}>Add passkey</Button>
      </div>
    </form>
  );
}

function PasskeyItem(props: { passkey: Passkey; onRemoved: () => unknown }) {
  const { passkey } = props;
  const [removing, setRemoving] = useState(false);

  const remove = async () => {
    if (!window.confirm(`Remove the passkey '${passkey.name}'? You will no longer be able to sign in with it.`)) return;

    setRemoving(true);
    try {
      await deletePasskey(passkey.id);
      toast(`The passkey ${passkey.name} was removed.`);
      await props.onRemoved();
    } catch (e) {
      toast.error(errorMessage(e));
    } finally {
      setRemoving(false);
    }
  };

  return (
    <li className="border rounded-md p-4 bg-card flex items-center justify-between gap-4">
      <div className="min-w-0">
        <p className="font-medium break-words">{passkey.name}</p>
        <p className="text-xs text-muted-foreground">
          Added {formatDate(passkey.createdAt)} ·{" "}
          {passkey.lastUsedAt ? `Last used ${formatDate(passkey.lastUsedAt)}` : "Never used"}
        </p>
      </div>
      <Button variant="destructive" size="sm" className="shrink-0" disabled={removing} onClick={remove}>
        Remove
      </Button>
    </li>
  );
}
