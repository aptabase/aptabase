import { Button } from "@components/Button";
import { ErrorState } from "@components/ErrorState";
import { LoadingState } from "@components/LoadingState";
import { Page, PageHeading } from "@components/Page";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@components/Tabs";
import { UsageBar } from "@components/UsageBar";
import { useApps } from "@features/apps";
import { AgentSetup } from "@features/apps/ApiAccess";
import { ServiceClients } from "@features/apps/ServiceClients";
import { ApiUsageByApp, useBillingApiUsage } from "@features/billing/ApiUsageCard";
import { formatDate } from "@fns/format-date";
import { errorMessage, request } from "@fns/query-api";
import { useState } from "react";
import { toast } from "sonner";
import { twMerge } from "tailwind-merge";
import { Grant, useGrants } from "./grants";
import { VerifiedBadge, formatLastUsed, formatUtcDate, scopeLabel } from "./scopes";

function revokedText(reason: string | null): string {
  switch (reason) {
    case "user":
      return "Revoked by you";
    case "token_reuse":
      return "Revoked automatically: a refresh token was used twice, which can mean it was copied";
    case "access_failures":
      return "Revoked automatically: too many requests for apps it could not access";
    default:
      return "Revoked";
  }
}

// The account's home for everything that reads data from outside the dashboard: agents the
// person approved, credentials for scripts on the apps they own, and the API allowance.
Component.displayName = "ConnectedAppsPage";
export function Component() {
  const { isLoading, isError, data: grants, refetch } = useGrants();
  const { data: usage, isLoading: isLoadingUsage } = useBillingApiUsage();

  if (grants === null) {
    return (
      <Page title="API access">
        <PageHeading title="API access" subtitle="Read your analytics from AI agents and scripts" />
        <p className="mt-8 text-sm text-muted-foreground">API access is not available on this server.</p>
      </Page>
    );
  }

  return (
    <Page title="API access">
      <PageHeading title="API access" subtitle="Read your analytics from AI agents and scripts" />

      {/* The first tab depends on whether there is usage to show, so wait for that answer */}
      {isLoadingUsage ? (
        <LoadingState />
      ) : (
        <Tabs defaultValue={usage ? "usage" : "agents"} className="mt-8">
          <TabsList>
            {usage && <TabsTrigger value="usage">Usage</TabsTrigger>}
            <TabsTrigger value="agents">AI agents</TabsTrigger>
            <TabsTrigger value="scripts">Scripts &amp; services</TabsTrigger>
          </TabsList>

          <TabsContent value="agents">
            <div className="flex flex-col gap-10 max-w-3xl">
              <section className="space-y-4">
                <h3 className="text-lg font-medium">Connected agents</h3>
                {isLoading && <LoadingState />}
                {isError && <ErrorState refetch={refetch} />}
                {grants && grants.length === 0 && (
                  <p className="text-sm text-muted-foreground">
                    No agents are connected to your account yet. Follow the steps below to connect one.
                  </p>
                )}
                {grants && grants.length > 0 && (
                  <ul className="space-y-4">
                    {grants.map((grant) => (
                      <GrantItem key={grant.id} grant={grant} onRevoked={refetch} />
                    ))}
                  </ul>
                )}
              </section>

              <section className="space-y-4">
                <h3 className="text-lg font-medium">Connect an agent</h3>
                <AgentSetup />
              </section>
            </div>
          </TabsContent>

          <TabsContent value="scripts">
            <ScriptCredentials />
          </TabsContent>

          {usage && (
            <TabsContent value="usage">
              <div className="flex flex-col gap-8 max-w-3xl">
                <div className="space-y-1">
                  {usage.allowance !== null ? (
                    <UsageBar used={usage.used} allowance={usage.allowance} unit="API requests" />
                  ) : (
                    <p className="text-sm">{usage.used.toLocaleString()} API requests this month, no limit</p>
                  )}
                  <p className="text-sm text-muted-foreground">
                    Shared by all the apps you own. Resets on {formatUtcDate(usage.resetsAt)} (UTC).
                  </p>
                </div>
                <ApiUsageByApp usage={usage} />
                <p className="text-sm text-muted-foreground">
                  Requests for an app that is shared with you count towards its owner's allowance. You can see them
                  under API access in that app's settings.
                </p>
              </div>
            </TabsContent>
          )}
        </Tabs>
      )}
    </Page>
  );
}

// Credentials belong to one app and are managed by its owner, so the person picks an app first
function ScriptCredentials() {
  const { apps } = useApps();
  const owned = apps.filter((app) => app.hasOwnership);
  const [appId, setAppId] = useState(owned[0]?.id);
  const app = owned.find((a) => a.id === appId) ?? owned[0];

  if (!app) {
    return (
      <p className="text-sm text-muted-foreground max-w-[40rem]">
        Credentials for scripts belong to one app and are created by its owner. You do not own any apps yet.
      </p>
    );
  }

  return (
    <div className="space-y-6">
      <div>
        <label htmlFor="credentials-app" className="block text-sm font-medium mb-1">
          App
        </label>
        <select id="credentials-app" className="form-select" value={app.id} onChange={(e) => setAppId(e.target.value)}>
          {owned.map((a) => (
            <option key={a.id} value={a.id}>
              {a.name}
            </option>
          ))}
        </select>
      </div>
      <ServiceClients key={app.id} app={app} />
    </div>
  );
}

function GrantItem(props: { grant: Grant; onRevoked: () => unknown }) {
  const { grant } = props;
  const [revoking, setRevoking] = useState(false);
  const revoked = !!grant.revokedAt;

  const revoke = async () => {
    if (!window.confirm(`Revoke access for '${grant.clientName}'? It will no longer be able to read your data.`))
      return;

    setRevoking(true);
    try {
      await request("DELETE", `/_oauth/grants/${encodeURIComponent(grant.id)}`);
      toast(`Access for ${grant.clientName} was revoked.`);
      await props.onRevoked();
    } catch (e) {
      toast.error(errorMessage(e));
    } finally {
      setRevoking(false);
    }
  };

  return (
    <li className={twMerge("border rounded-md p-4 bg-card", revoked && "bg-muted text-muted-foreground")}>
      <div className="flex items-start justify-between gap-4">
        <div className="min-w-0">
          <div className="flex items-center gap-2 flex-wrap">
            <span className="font-medium break-words">{grant.clientName}</span>
            <VerifiedBadge verified={grant.verified} />
          </div>
          <p className="text-sm text-muted-foreground break-all">{grant.clientUrl}</p>
        </div>
        {!revoked && (
          <Button variant="destructive" size="sm" className="shrink-0" disabled={revoking} onClick={revoke}>
            Revoke
          </Button>
        )}
      </div>

      <dl className="mt-3 text-sm space-y-1">
        <div className="flex gap-2">
          <dt className="text-muted-foreground shrink-0 w-24">Permissions</dt>
          <dd>{grant.scopes.map(scopeLabel).join(", ")}</dd>
        </div>
        <div className="flex gap-2">
          <dt className="text-muted-foreground shrink-0 w-24">Apps</dt>
          <dd>{grant.allApps ? "All apps" : grant.apps.map((a) => a.name).join(", ") || "None you can access"}</dd>
        </div>
      </dl>

      <p className="mt-3 text-xs text-muted-foreground">
        Connected {formatDate(grant.consentedAt)} · {formatLastUsed(grant.lastUsedAt)}
      </p>
      {revoked && <p className="mt-2 text-sm">{revokedText(grant.revokedReason)}</p>}
    </li>
  );
}
