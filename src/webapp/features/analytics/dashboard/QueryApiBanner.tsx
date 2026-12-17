import { Application } from "@features/apps";
import { useAppApiUsage } from "@features/apps/query-api";
import { useLocalStorage } from "@hooks/use-localstorage";
import { IconPlugConnected, IconX } from "@tabler/icons-react";
import { Link } from "react-router-dom";

type Props = {
  app: Application;
};

// Tells people that their data can be read from outside the dashboard. Dismissing it
// applies to every app in this browser.
export function QueryApiBanner({ app }: Props) {
  const [dismissed, setDismissed] = useLocalStorage("query_api_banner_dismissed", false);

  // null when the query API is off, on the server or for this account. Nothing is shown
  // while loading either, so that it never flashes up for an account that cannot use it.
  const { data: usage } = useAppApiUsage(app.id, !dismissed);
  if (dismissed || !usage) return null;

  const settings = `/${app.id}/settings?tab=api-access`;
  const linkClass = "font-medium text-foreground underline underline-offset-4 rounded focus-ring";

  return (
    <div
      role="region"
      aria-label="API access"
      className="flex items-center gap-2 rounded-md border bg-muted/50 py-1.5 pl-3 pr-1.5 text-sm text-muted-foreground"
    >
      <IconPlugConnected className="h-4 w-4 shrink-0 text-primary" aria-hidden="true" />
      <p className="flex-1">
        New:{" "}
        <Link to={`${settings}&section=agents`} className={linkClass}>
          ask Claude or ChatGPT about your data with MCP
        </Link>
        {/* The credentials a dashboard needs are created by the app owner only */}
        {app.hasOwnership && (
          <>
            , or{" "}
            <Link to={`${settings}&section=scripts`} className={linkClass}>
              build your own dashboard with the API
            </Link>
          </>
        )}
        .
      </p>
      <button
        type="button"
        aria-label="Dismiss"
        onClick={() => setDismissed(true)}
        className="shrink-0 rounded p-1 hover:bg-accent hover:text-foreground focus-ring"
      >
        <IconX className="h-4 w-4" aria-hidden="true" />
      </button>
    </div>
  );
}
