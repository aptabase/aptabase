import { UsageBar } from "@components/UsageBar";
import { formatUtcDate } from "@features/oauth/scopes";
import { getOptional } from "@fns/query-api";
import { useQuery } from "@tanstack/react-query";

export type BillingApiUsage = {
  tier: string;
  allowance: number | null;
  used: number;
  remaining: number | null;
  resetsAt: string;
  maxWindowDays: number | null;
  apps: { appId: string; appName: string; requests: number; rejected: number }[];
};

// Resolves to null when the query API is switched off on the server
export function useBillingApiUsage() {
  return useQuery({
    queryKey: ["billing-api-usage"],
    queryFn: () => getOptional<BillingApiUsage>("/_billing/api-usage"),
    retry: false,
    refetchOnMount: true,
  });
}

// Sits next to the events card, so it has the same shape: what is counted, the period, the bar
export function ApiUsageCard(props: { usage: BillingApiUsage }) {
  const { usage } = props;

  return (
    <div className="flex flex-col h-full justify-between gap-2">
      <div className="flex items-center justify-between">
        <span>API requests</span>
        <span className="text-sm text-muted-foreground">Resets on {formatUtcDate(usage.resetsAt)} (UTC)</span>
      </div>
      {usage.allowance !== null ? (
        <UsageBar used={usage.used} allowance={usage.allowance} unit="API requests" />
      ) : (
        <div className="text-sm">{usage.used.toLocaleString()} API requests this month, no limit</div>
      )}
    </div>
  );
}

export function ApiUsageByApp(props: { usage: BillingApiUsage }) {
  const { usage } = props;
  return (
    <div>
      <p>API requests by app</p>
      <p className="text-sm text-muted-foreground">
        This month, across the apps you own.
        {usage.maxWindowDays !== null && ` Queries can span up to ${usage.maxWindowDays} days.`}
      </p>

      <div className="mt-4 overflow-x-auto border rounded-md">
        <table className="min-w-full text-sm">
          <thead>
            <tr className="border-b text-left">
              <th scope="col" className="px-3 py-2 font-semibold">
                App
              </th>
              <th scope="col" className="px-3 py-2 font-semibold text-right">
                Requests
              </th>
              <th scope="col" className="px-3 py-2 font-semibold text-right">
                Refused
              </th>
            </tr>
          </thead>
          <tbody>
            {usage.apps.map((app) => (
              <tr key={app.appId} className="border-b last:border-b-0">
                <td className="px-3 py-2">{app.appName}</td>
                <td className="px-3 py-2 text-right tabular-nums">{app.requests.toLocaleString()}</td>
                <td className="px-3 py-2 text-right tabular-nums">{app.rejected.toLocaleString()}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
}
