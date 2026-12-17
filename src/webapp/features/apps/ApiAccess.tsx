import { Button } from "@components/Button";
import { TabsContent } from "@components/Tabs";
import { ToggleGroup, ToggleGroupList, ToggleGroupTrigger } from "@components/ToggleGroup";
import { IconCopy } from "@tabler/icons-react";
import { Link } from "react-router-dom";
import { toast } from "sonner";
import { AppApiUsage } from "./AppApiUsage";
import { Application } from "./apps";
import { ServiceClients } from "./ServiceClients";

type Props = {
  app: Application;
  // Credentials for scripts are created by the app owner only
  canManageCredentials: boolean;
  // Which section to open first, from the address of the page. Usage when it is not a known one.
  section?: string | null;
};

// Everything about reading this app's data from outside the dashboard: an AI agent that a
// person signs in to, a script that holds its own credentials, and what both have used.
export function ApiAccess(props: Props) {
  return (
    <ToggleGroup defaultValue={props.section === "agents" || props.section === "scripts" ? props.section : "usage"}>
      <ToggleGroupList aria-label="API access sections">
        <ToggleGroupTrigger value="usage">Usage</ToggleGroupTrigger>
        <ToggleGroupTrigger value="agents">AI agents</ToggleGroupTrigger>
        {props.canManageCredentials && <ToggleGroupTrigger value="scripts">Scripts &amp; services</ToggleGroupTrigger>}
      </ToggleGroupList>
      <TabsContent value="agents" className="mt-6">
        <AgentSetup />
      </TabsContent>
      {props.canManageCredentials && (
        <TabsContent value="scripts" className="mt-6">
          <ServiceClients app={props.app} />
        </TabsContent>
      )}
      <TabsContent value="usage" className="mt-6">
        <AppApiUsage app={props.app} />
      </TabsContent>
    </ToggleGroup>
  );
}

// How to connect an agent. The same for every app and every person, so it is shown both in
// an app's settings and on the account's API access page.
export function AgentSetup() {
  const mcpUrl = `${window.location.origin}/mcp`;
  const cursorConfig = JSON.stringify(
    { mcpServers: { aptabase: { url: mcpUrl, auth: { CLIENT_ID: "cursor" } } } },
    null,
    2,
  );

  return (
    <div className="space-y-8 max-w-[40rem]">
      <p className="text-sm text-muted-foreground">
        Let Claude, ChatGPT, Cursor or another MCP client answer questions about your analytics. There is no key to copy:
        the agent opens your browser, you sign in to Aptabase and choose which apps it may read.
      </p>

      <Snippet label="MCP server URL" value={mcpUrl} />

      <div className="space-y-4">
        <h3 className="text-lg font-medium">Add it to your agent</h3>
        <Snippet label="Claude Code: run in a terminal" value={`claude mcp add --transport http aptabase ${mcpUrl}`} />
        <Snippet label="Cursor: add to mcp.json" value={cursorConfig} />
        <div>
          <p className="text-xs text-muted-foreground">Claude desktop and web apps</p>
          <p className="text-sm">Settings, Connectors, Add custom connector, then paste the MCP server URL.</p>
        </div>
        <div>
          <p className="text-xs text-muted-foreground">ChatGPT on the web</p>
          <p className="text-sm">
            Plugins, the plus button, Add custom MCP server, then paste the MCP server URL and choose OAuth.
          </p>
        </div>
      </div>

      <div className="space-y-2">
        <h3 className="text-lg font-medium">What the agent can read</h3>
        <ul className="list-disc pl-5 text-sm space-y-1">
          <li>Metrics, charts and breakdowns for the apps you pick when you approve it.</li>
          <li>Individual sessions and events, only if you allow that as well.</li>
        </ul>
        <p className="text-sm text-muted-foreground">
          Its requests count towards the app owner's monthly API allowance. You can review or revoke an agent at any
          time under{" "}
          <Link to="/connected-apps" className="underline">
            API access
          </Link>{" "}
          in your account menu.
        </p>
      </div>
    </div>
  );
}

export function Snippet(props: { label: string; value: string }) {
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(props.value);
      toast(`Copied.`);
    } catch {
      toast.error("Could not copy. Select the text and copy it manually.");
    }
  };

  return (
    <div>
      <p className="text-xs text-muted-foreground">{props.label}</p>
      <div className="flex items-start gap-2">
        <pre className="flex-1 min-w-0 overflow-x-auto font-mono text-sm bg-muted border rounded px-2 py-1">
          {props.value}
        </pre>
        <Button type="button" variant="outline" size="sm" onClick={copy} aria-label={`Copy: ${props.label}`}>
          <IconCopy className="w-4 h-4 mr-1" />
          Copy
        </Button>
      </div>
    </div>
  );
}
