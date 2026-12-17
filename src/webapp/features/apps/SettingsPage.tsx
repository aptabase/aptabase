import { LoadingState } from "@components/LoadingState";
import { Page, PageHeading } from "@components/Page";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@components/Tabs";
import { useCurrentApp } from "@features/apps";
import { Navigate, useSearchParams } from "react-router-dom";
import { ApiAccess } from "./ApiAccess";
import { AppSharing } from "./AppSharing";
import { DangerZone } from "./DangerZone";
import { GeneralSettings } from "./GeneralSettings";
import { OwnershipTransfer } from "./OwnershipTransfer";
import { useAppApiUsage, useServiceClients } from "./query-api";

Component.displayName = "SettingsPage";
export function Component() {
  const app = useCurrentApp();
  const isOwner = !!app?.hasOwnership;

  // ?tab=api-access&section=agents links straight to a section of the API access tab
  const [params] = useSearchParams();
  const openApiAccess = params.get("tab") === "api-access";
  const section = params.get("section");

  // Both resolve to null when the query API is switched off on the server
  const usage = useAppApiUsage(app?.id);
  const clients = useServiceClients(app?.id, isOwner);

  if (!app) return <Navigate to="/" />;

  // API access is the only section a shared user can see. Without it there is
  // nothing to show, so the page behaves as it always did for non-owners.
  if (!isOwner) {
    if (usage.isLoading) return <LoadingState />;
    if (!usage.data) return <Navigate to="/" />;

    return (
      <Page title={`${app.name} - Settings`}>
        <PageHeading title="Settings" subtitle="Other settings are available only to the application owner" />

        <Tabs defaultValue="api-access" className="mt-8">
          <TabsList>
            <TabsTrigger value="api-access">API access</TabsTrigger>
          </TabsList>
          <TabsContent value="api-access">
            <ApiAccess app={app} canManageCredentials={false} section={section} />
          </TabsContent>
        </Tabs>
      </Page>
    );
  }

  // The linked section exists only once both have answered
  if (openApiAccess && (usage.isLoading || clients.isLoading)) return <LoadingState />;

  return (
    <Page title={`${app.name} - Settings`}>
      <PageHeading title="Settings" subtitle="Manage your app settings" />

      <Tabs defaultValue={openApiAccess && usage.data ? "api-access" : "general"} className="mt-8">
        <TabsList>
          <TabsTrigger value="general">General</TabsTrigger>
          <TabsTrigger value="sharing">Sharing</TabsTrigger>
          {usage.data && <TabsTrigger value="api-access">API access</TabsTrigger>}
          <TabsTrigger value="ownership">Ownership Transfer</TabsTrigger>
          <TabsTrigger value="danger">Danger Zone</TabsTrigger>
        </TabsList>
        <TabsContent value="general">
          <GeneralSettings app={app} />
        </TabsContent>
        <TabsContent value="sharing">
          <AppSharing app={app} />
        </TabsContent>
        {usage.data && (
          <TabsContent value="api-access">
            <ApiAccess app={app} canManageCredentials={!!clients.data} section={section} />
          </TabsContent>
        )}
        <TabsContent value="ownership">
          <OwnershipTransfer app={app} />
        </TabsContent>
        <TabsContent value="danger">
          <DangerZone app={app} />
        </TabsContent>
      </Tabs>
    </Page>
  );
}
